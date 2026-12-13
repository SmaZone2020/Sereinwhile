# SW-0019 PostgreSQL tasks and approvals

This fixture proves the durable task aggregate at
[Sereinwhile.Tasks.Postgres](../../../src/Sereinwhile.Tasks.Postgres/Sereinwhile.Tasks.Postgres.csproj).
It runs against a disposable local PostgreSQL cluster and never touches a shared
database.

## What is enforced

- **Durable aggregate.** A task plan, state, next step index, ordered
  checkpoints and all approval cards are written in one transaction. The task
  row carries a monotonic version; child rows are replaced with the aggregate.
- **Per-task serialization.** Each transaction takes a PostgreSQL advisory lock
  derived from the task id. Concurrent checkpoints from two data sources are
  ordered: exactly one wins and the other is rejected by the runtime step guard.
- **Restart recovery.** A new data source reads the committed state, continues
  the plan and completes it; checkpoints and outputs survive.
- **Aggregate validation.** A stored aggregate with an impossible step index,
  checkpoint sequence or approval binding is rejected on load instead of being
  treated as progress.
- **Approval durability.** A pending card survives a restart, is decided once by
  the task owner, and authorizes only the exact tool/resource/class scope. A
  rejected or expired card cannot authorize execution.
- **Schema resource.** The embedded forward-only `0001-tasks.sql` is idempotent
  and independent of EF-managed tables.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Tasks.Postgres/Sereinwhile.Tasks.Postgres.csproj -c Release
dotnet format src/Sereinwhile.Tasks.Postgres/Sereinwhile.Tasks.Postgres.csproj --verify-no-changes --no-restore
node tests/contracts/SW-0019-postgres/runner.mjs
```

The runner prints five `PASS` groups and
`SW-0019 PostgreSQL task checks passed (5 groups).` The cluster is removed even
when a check fails.

## Known limits

- The store serializes within PostgreSQL, but it has no retry loop for a
  deceased client. A connection loss rolls the whole transaction back.
- The caller supplies the clock and the tool grant. The Host must be the
  trusted clock and grant issuer; this library does not persist or issue grants.
- There is no task listing/search index, retention policy, or archiving of
  terminal tasks. Approval cards are kept as audit records.
- No Host HTTP surface, scheduler/worker execution, tool invocation or approval
  UI is claimed.
