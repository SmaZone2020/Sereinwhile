# SW-0023 PostgreSQL evolution proposals and experiments

This fixture proves the durable evolution store at
[Sereinwhile.Evolution.Postgres](../../../src/Sereinwhile.Evolution.Postgres/Sereinwhile.Evolution.Postgres.csproj).
It runs against a disposable local PostgreSQL cluster and never touches a shared
database.

## What is enforced

- **Proposal workflow.** A draft is created once, reviewed once and revoked
  idempotently; the state, reviewer, source hash and version survive a restart.
- **Experiment gating.** An experiment starts only from an approved proposal;
  duplicate experiment ids are rejected; completion records metrics; a completed
  experiment cannot be aborted, and an aborted experiment stays aborted.
- **Row locking.** Proposal decisions and experiment transitions lock their row;
  a held proposal lock blocks an experiment start until release, so a review
  cannot race the start.
- **Scope isolation.** Owner and Agent are part of every key and query.
- **Validation.** Invalid hashes, empty titles, unknown proposals/experiments
  and invalid transitions fail typed.
- **Schema resource.** The embedded forward-only `0001-evolution.sql` is
  idempotent and independent of EF-managed tables. The Host does not apply it
  yet; the runner does.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Evolution.Postgres/Sereinwhile.Evolution.Postgres.csproj -c Release
dotnet format src/Sereinwhile.Evolution.Postgres/Sereinwhile.Evolution.Postgres.csproj --verify-no-changes --no-restore
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0023-postgres/runner.mjs
```

The runner prints four `PASS` groups and
`SW-0023 PostgreSQL evolution checks passed (4 groups).` The cluster is removed
even when a check fails.

## Known limits

- Completing an experiment never installs, applies or activates anything; there
  is no evaluator, sandbox or automatic rule change.
- There is no proposal listing/search, retention/archival, Host HTTP surface or
  UI in this slice.
- The schema is forward-only with `CREATE TABLE IF NOT EXISTS` and no migration
  ledger; a future schema change needs an explicit ordered upgrade script.
