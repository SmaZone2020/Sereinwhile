# SW-0014 PostgreSQL Radar discoveries

This fixture proves the durable Radar projection at
[Sereinwhile.Exploration.Postgres](../../../src/Sereinwhile.Exploration.Postgres/Sereinwhile.Exploration.Postgres.csproj).
It runs against a disposable local PostgreSQL cluster and never touches a shared
database.

## What is enforced

- **Durable discoveries.** A run's discoveries are inserted in one transaction;
  the full evidence (URL, title, hash, published/observed times, confidence and
  source class) survives a store restart.
- **Deterministic ordering.** Listing orders by publication time then discovery
  id.
- **Dedupe and replay.** A replayed discovery id or a second id for the same URL
  is skipped; the stored count does not grow.
- **Scope isolation.** Owner, Agent and topic are part of the key; another scope
  lists nothing.
- **Validation.** Non-HTTPS URLs, URLs with credentials, future-dated evidence,
  invalid hashes, empty owners and other invalid discoveries are rejected before
  any insert.
- **Engine round trip.** A real `RadarEngine` run is stored, listed and passed
  back as known evidence; the next run stops with `NoNewEvidence` instead of
  re-emitting the same discoveries.
- **Schema resource.** The embedded forward-only `0001-radar.sql` is idempotent
  and independent of EF-managed tables. The Host does not apply it yet; the
  runner does.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Exploration.Postgres/Sereinwhile.Exploration.Postgres.csproj -c Release
dotnet format src/Sereinwhile.Exploration.Postgres/Sereinwhile.Exploration.Postgres.csproj --verify-no-changes --no-restore
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0014-postgres/runner.mjs
```

The runner prints four `PASS` groups and
`SW-0014 PostgreSQL Radar checks passed (4 groups).` The cluster is removed even
when a check fails.

## Known limits

- This is a discovery projection, not a network adapter. The caller supplies the
  run and its evidence; there is no HTTP fetch, source allowlist enforcement,
  scheduler or retry loop here.
- The schema is forward-only with `CREATE TABLE IF NOT EXISTS` and no migration
  ledger; a future schema change needs an explicit ordered upgrade script.
- No retention/archival, ranking beyond listing order, Host HTTP surface or UI is
  claimed.
