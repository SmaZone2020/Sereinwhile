# SW-0020 PostgreSQL temporal world model

This fixture proves the durable temporal world store at
[Sereinwhile.WorldModel.Postgres](../../../src/Sereinwhile.WorldModel.Postgres/Sereinwhile.WorldModel.Postgres.csproj).
It runs against a disposable local PostgreSQL cluster and never touches a shared
database.

## What is enforced

- **Temporal and scoped claims.** Owner/Agent/project scope, half-open validity
  intervals, and deterministic ordering survive a store restart.
- **Conflict and duplicate detection.** Overlapping different values conflict;
  overlapping identical values and reused claim ids are duplicates; disjoint
  intervals may carry another value. Remember, supersede and delete are
  serialized per project scope with a transaction-scoped advisory lock.
- **Provenance.** Source kind/reference/hash/observed time are durable; file
  events become `file.event` claims with path-escape and hash validation.
- **Supersession and deletion.** Supersession closes the interval only after
  the claim's start and increments the version; deletion propagates recursively
  through `world_derived_from` and survives a restart, while unrelated claims
  remain. A derived claim must reference an existing, non-deleted parent in the
  same scope; duplicate links are rejected.
- **Validation.** Empty subjects, reversed intervals, default clocks, unknown
  claims, future-date supersession and invalid file events fail typed.
- **Schema resource.** The embedded forward-only `0001-world.sql` is idempotent
  and independent of EF-managed tables.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.WorldModel.Postgres/Sereinwhile.WorldModel.Postgres.csproj -c Release
dotnet format src/Sereinwhile.WorldModel.Postgres/Sereinwhile.WorldModel.Postgres.csproj --verify-no-changes --no-restore
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0020-postgres/runner.mjs
```

The runner prints six `PASS` groups and
`SW-0020 PostgreSQL world checks passed (6 groups).` The cluster is removed even
when a check fails.

## Known limits

- The caller supplies the clock; the Host must be the trusted time source.
- There is no file watcher or content parser; file events are caller-supplied.
- No ranking, graph projection, retention/archival job, Living Project UI or
  Host HTTP surface is claimed.
