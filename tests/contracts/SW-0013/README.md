# SW-0013 Agent lifecycle and control plane

This slice adds a typed control-plane aggregate, an EF Core PostgreSQL adapter and
a deterministic synthetic fixture for one local owner and one or more isolated
Agents. It persists provider/model/secret-key references, explicit grants and hard
budget allocations, and supports create, model configuration, pause, resume and
revoke. Model work is exposed only through a read-only eligibility check; paused
and revoked Agents fail closed before the SW-0009 policy is built, and an eligible
result is never permission to start provider work.

No model call, network listener, background scheduler, cognition loop, external
tool execution, UI or live provider is part of this slice.

## What is enforced

- Every Agent carries `owner_user_id` and `agent_id`; both are part of every
  primary key, foreign key and query. A cross-owner read, command, export or audit
  lookup is reported as `AgentNotFound`, so existence is not disclosed.
- A new Agent starts `Paused`, at version 1 and policy version 1. Create requires
  at least one grant and at least one hard budget partition, so an Agent never
  exists in an implicitly open configuration.
- `provider`, `model` and `secret_key_name` are bounded opaque selectors. The
  secret key name is an environment-style host key (`SEREINWHILE_OPENAI_API_KEY`),
  never a credential value. A shared, prefix-based credential-shape guard rejects
  known key, token and JWT forms in all three selectors before any row is written;
  ordinary model identifiers are still accepted.
- Grant expiry must be in the future at creation. Grant identifiers are unique per
  Agent; budget categories are unique per Agent and limits are non-negative.
- Every mutating command carries an idempotency key and, except create, an
  expected version. The command receipt, Agent row update and audit row commit in
  one PostgreSQL transaction.
- An identical retry replays the durable receipt and returns the current
  aggregate with `WasIdempotent`. A changed payload under the same key is
  `IdempotencyConflict`. A stale expected version is `VersionConflict` and changes
  nothing.
- `Pause` blocks model-work eligibility; `Resume` restores `Available`; `Revoke` is
  terminal, marks the persisted grants revoked and blocks resume, configuration and
  eligibility. Pausing a paused Agent and revoking a revoked Agent are no-op
  successes that still record a receipt.
- Model-work eligibility first checks the lifecycle state, then builds a fresh
  SW-0009 `CapabilityBudgetPolicy` from the persisted grants and budget
  allocations and evaluates the request read-only. A missing persisted budget
  partition for the requested category is denied (`BudgetPartitionNotFound`).
- Eligibility issues no policy ticket, creates no reservation, spends no budget
  and performs no provider or network work. The typed result carries a grant id
  and a budget snapshot only. The later SW-0031 execution path must retain one
  policy session through authorization, budget reservation, `BeginExecution`,
  provider work and settlement so consumed usage is charged against that session.
- Audit records contain identifiers, action, outcome, policy version and integer
  amount only. They exclude the host key name, purposes, resource paths and
  request bodies. Export contains the host key name reference but no credential.
- Typed failures, cancellation and an unavailable store never produce a partial
  Agent, grant, budget, receipt or audit row.

## Persistence

The EF Core migration creates `sereinwhile.agent_instance`,
`agent_grant`, `agent_budget_allocation`, `agent_command_receipt` and
`agent_audit_event`. Composite owner/Agent keys scope every table; the Agent
`version` column is the optimistic guard. The adapter uses one transaction per
command and conditional `UPDATE ... WHERE version = expected`.

The adapter owns these control-plane tables. The SW-0008 `agent_state` fixture table
and transactional outbox are not used by this slice; no event consumer or
scheduler is authorized yet. This is recorded as a known limit, not implemented
behavior.

## Key types

- `AgentControlService` — application boundary for commands, reads, export, audit
  and read-only model-work eligibility.
- `AgentMutationCoordinator` — transactional create and lifecycle commands with
  the optimistic version guard, receipt and audit in one transaction.
- `AgentReceiptReplay` — durable idempotency replay for command receipts.
- `AgentModelEligibilityEvaluator` — read-only policy bridge that returns a typed
  eligibility decision and budget snapshot with no ticket or reservation.
- `IAgentControlStore` / `IAgentControlSession` — owner-scoped transactional
  persistence contract.
- `AgentControlStore` — EF Core PostgreSQL adapter and migration entry point.
- `AgentPolicyLoader` — loads every persisted grant and budget partition into a
  fresh SW-0009 policy or fails closed.
- `AgentExportSerializer` — deterministic secret-free export JSON.

## Reproduce from the repository root

Build, format and static analysis:

```powershell
dotnet build src/Sereinwhile.ControlPlane/Sereinwhile.ControlPlane.csproj -c Release
dotnet build src/Sereinwhile.Persistence/Sereinwhile.Persistence.csproj -c Release
dotnet build tests/contracts/SW-0013/AgentControlChecks.csproj -c Release
dotnet format src/Sereinwhile.ControlPlane/Sereinwhile.ControlPlane.csproj --verify-no-changes --no-restore
dotnet format src/Sereinwhile.Persistence/Sereinwhile.Persistence.csproj --verify-no-changes --no-restore
dotnet format tests/contracts/SW-0013/AgentControlChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The EF migration is checked in and applied through `MigrateAsync`, so building and
running the slice does not need the `dotnet-ef` tool. If you regenerate a
migration, use the repository-local manifest pinned to EF Core 10.0.16 instead of
the globally installed tool:

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Sereinwhile.Persistence
```

Integration fixture. `PG_BIN` must point at a PostgreSQL 18 tool directory
containing `initdb`, `pg_ctl` and `psql`:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0013/runner.mjs
```

The runner creates a brand-new cluster in a random temp directory, listens on a
random loopback port, applies the EF migration, runs the seed checks, restarts the
real cluster, runs the restart verification against the same database, then stops
the cluster and removes only the directory it created. The ephemeral superuser
password is passed to client tools through `PGPASSWORD` only and is never printed.
It does not connect to an existing database or service.

## Check groups

1. create and owner isolation
2. idempotent commands
3. optimistic concurrency with one winner and stale rejection
4. pause, resume and revoke with fail-closed eligibility
5. persisted grant/budget policy loading and read-only eligibility with no ticket
   or reservation
6. secret safety across create/configure input, export, audit and every table
7. invalid and cancelled commands, typed store failure
8. ordered minimal audit and export inspection
9. real PostgreSQL restart recovery for available and revoked Agents

The fixture prints one `PASS` line per group, then `SW-0013 agent control-plane
checks passed.` after verified cluster shutdown and removal.

## Known limits and open decisions

- No host authentication or identity provider is implemented. The application
  boundary accepts an owner identifier from a trusted host and enforces
  per-resource ownership. The identity decision is recorded in the backlog and
  must be resolved before exposing this service to any network boundary.
- No outbox event is emitted and no consumer, scheduler or projection exists in
  this slice. Control-plane state, receipts and audit are durable in one
  transaction; event delivery is future work.
- Model-work eligibility is read-only. It returns a grant id and the loaded budget
  snapshot but issues no ticket, creates no reservation and settles nothing.
  Reservation, `BeginExecution`, provider work and settlement belong to one
  retained policy session in the later provider-adapter slice (SW-0031).
- This slice performs no provider call, network request or budget spend. Durable
  budget ledger persistence is not implemented; SW-0031 must keep hard budget
  usage bounded across concurrent requests and process restart and settle the
  ledger from validated provider usage.
- No UI, HTTP listener, background work, provider client, paid call or external
  side effect is implemented or claimed.
- Grants and budget allocations are written with the Agent and are not mutated in
  this slice; Agent revoke marks all grants revoked. Adding or editing grants and
  budgets is later work.
- The Agent policy version is fixed at 1. There is no policy-version advancement
  command in this slice.
- The control-plane tables are independent of the SW-0008 fixture schema; no
  tenant-to-owner integration or row-level security is implemented.
- Audit retention and deletion policy are not implemented.
- Cancellation is checked before any store work, so a pre-cancelled command
  writes nothing. Mid-flight cancellation and an ambiguous commit result are not
  separately exercised; a retry uses the same idempotency key.
- No multi-process budget coordination is claimed; command idempotency and
  optimistic versions are enforced by PostgreSQL constraints.
