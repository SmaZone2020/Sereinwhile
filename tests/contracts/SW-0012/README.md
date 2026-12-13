# SW-0012 durable scheduler and checkpoint

This slice adds a PostgreSQL-backed scheduler at
[Sereinwhile.Scheduler](../../../src/Sereinwhile.Scheduler/Sereinwhile.Scheduler.csproj)
and a two-phase contract fixture here. It owns due wake rows, leases, a
scheduler-local hard budget and completed-work checkpoints. It does not execute a
model, tool or external side effect.

## What is enforced

- **Durable schema.** `scheduler_agent`, `scheduler_wake` and
  `scheduler_checkpoint` are created by the idempotent SQL in
  [Sql/0001-scheduler.sql](../../../src/Sereinwhile.Scheduler/Sql/0001-scheduler.sql).
  The wake key is unique per owner and Agent; the task id is stable for retries.
- **Idempotent wake.** Replaying the same key and payload returns the existing
  wake with `Duplicate=true`. The same key with a different due time, reason or
  cost is `DuplicateWakeConflict`.
- **Leases.** A worker leases one due wake with `FOR UPDATE SKIP LOCKED`, receives
  an owner/until/version/attempt record, and must return that exact version. A
  second worker sees `NoWork`; a stale or foreign completion is
  `LeaseConflict`; a lease past its deadline is `LeaseExpired`.
- **Expired lease takeover.** A restarted scheduler can lease a row whose lease
  has expired. The existing budget reservation is reused, never doubled.
- **Pause.** A scheduler-local `available=false` row refuses leases with
  `AgentPaused`; completed work remains readable.
- **Hard scheduler budget.** The agent budget row is locked before capacity is
  reserved. Concurrent leases cannot exceed `limit_units`; a denied lease returns
  `BudgetExhausted`. Completion moves reserved units to used; release returns
  them.
- **Checkpoint.** Completion writes the opaque payload and wake version in the
  same transaction. The checkpoint survives a real PostgreSQL restart.
- **No external work.** The checkpoint payload is caller-owned; this slice never
  runs a model, tool or network operation and never claims an external effect.

## Reproduce from the repository root

With PostgreSQL 18 tools in `PG_BIN`:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
dotnet build src/Sereinwhile.Scheduler/Sereinwhile.Scheduler.csproj -c Release
dotnet format src/Sereinwhile.Scheduler/Sereinwhile.Scheduler.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0012/SchedulerChecks.csproj -c Release
node tests/contracts/SW-0012/runner.mjs
dotnet format tests/contracts/SW-0012/SchedulerChecks.csproj --verify-no-changes --no-restore
git diff --check
```

`runner.mjs` creates a disposable cluster, applies the schema, runs the seed
phase, restarts the real PostgreSQL cluster, runs the restart phase, and removes
only its own cluster directory. The fixture prints one seed `PASS` line, one
restart `PASS` line and `SW-0012 scheduler checks passed.`

## Check groups

1. Duplicate wake replay and changed-payload conflict.
2. Lease acquisition, duplicate worker `NoWork`, pause/resume and hard budget
   denial.
3. Completion checkpoint, concurrent second-task leasing, and a pending
   short lease for restart.
4. After a real PostgreSQL restart: completed task/checkpoint persistence,
   expired lease takeover with reused reservation, and final completion.

## Known limits

- The scheduler-local agent row is not yet synchronized from the SW-0013 control
  plane. Pause and budget limits must be wired to the authoritative Agent state
  before production use; this slice proves the scheduler boundary.
- The scheduler-local budget is separate from the SW-0031 model ledger. It bounds
  scheduled cycles, not model tokens.
- The checkpoint payload is opaque and unencrypted; callers must not store
  credentials or private reasoning traces in it. There is no checkpoint payload
  schema/version migration yet.
- There is no max-attempt terminal failure, retry backoff policy, outbox event,
  multi-node wake notification or cancellation command. Release returns the wake
  to Pending after the caller-supplied delay.
- No Host, API, UI, model, tool, network or external side effect is implemented.
- The fixture uses the shared SW-0017 disposable-cluster helper and real
  PostgreSQL 18; no soak, benchmark or multi-node test is claimed.
