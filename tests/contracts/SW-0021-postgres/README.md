# SW-0021 PostgreSQL profile and plugin store

This fixture proves the durable profile store at
[Sereinwhile.Profile.Postgres](../../../src/Sereinwhile.Profile.Postgres/Sereinwhile.Profile.Postgres.csproj).
It runs against a disposable local PostgreSQL cluster and never touches a shared
database.

## What is enforced

- **Persona boundary.** A style-only persona is stored with its instructions and
  requested permissions; a permission the owner did not grant is denied and does
  not replace the active persona. The persona, tone and activation time survive a
  store restart.
- **Versioned facts.** Profile facts are scope-bound, update with a monotonic
  version, and survive a restart. Empty keys and default clocks fail typed.
- **Plugin review gates.** Unreviewed manifests, disallowed protocols,
  unapproved capabilities and invalid content hashes are denied or rejected
  before insertion; a duplicate installation is typed.
- **Plugin lifecycle.** Install, enable, disable and revoke transitions are
  one-way where required; an installed plugin has no capability until enabled,
  capability checks are exact and scope-bound, and revocation survives a restart.
- **Schema resource.** The embedded forward-only `0001-profile.sql` is
  idempotent and independent of EF-managed tables.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Profile.Postgres/Sereinwhile.Profile.Postgres.csproj -c Release
dotnet format src/Sereinwhile.Profile.Postgres/Sereinwhile.Profile.Postgres.csproj --verify-no-changes --no-restore
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0021-postgres/runner.mjs
```

The runner prints four `PASS` groups and
`SW-0021 PostgreSQL profile checks passed (4 groups).` The cluster is removed
even when a check fails.

## Known limits

- The caller supplies owner permissions, approved capabilities, allowed
  protocols and the clock; the Host must be the trusted approval boundary.
- Persona replacement is last-write-wins at version 1, matching the in-memory
  runtime; there is no persona history.
- No signed plugin manifest, plugin loader/sandbox, persona UI, Host HTTP surface
  or model call is claimed.
