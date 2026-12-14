# SW-0021 Profile and plugin lifecycle

This slice adds an in-memory profile and plugin lifecycle boundary at
[Sereinwhile.Profile](../../../src/Sereinwhile.Profile/Sereinwhile.Profile.csproj)
and a console contract fixture here. It proves that persona replacement is
style-only, that profile facts are versioned and scoped, and that a plugin must
pass review, protocol, content-hash and capability gates before it can use a
declared capability. No plugin code is loaded or executed.

## What is enforced

- **Persona without permissions.** `Persona` carries only presentation fields
  and a requested-permission list. `ReplacePersona` requires an owner approval
  identity and rejects any requested permission outside the owner's current
  permissions; the runtime has no persona-to-permission grant path.
- **Profile facts.** Facts are `(owner, Agent)`-scoped, source-tagged and
  versioned; an update increments the version. Invalid keys/values and a default
  clock are rejected.
- **Reviewed plugin protocol.** Installation requires `Reviewed=true`, a
  non-empty review reference, an allowlisted protocol version and a 64-hex
  content hash.
- **Explicit capabilities.** The manifest lists its capabilities; every one must
  already be approved by the owner. `AuthorizePlugin` succeeds only for an
  enabled plugin and a capability in that manifest — there is no wildcard or
  ambient permission.
- **Lifecycle.** Install → enable/disable → revoke. A revoked plugin cannot be
  re-enabled; revocation is idempotent; state changes bump the revision.
- **No execution.** The library stores manifests/states only; it does not load,
  sandbox or call plugin code.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Profile/Sereinwhile.Profile.csproj -c Release
dotnet format src/Sereinwhile.Profile/Sereinwhile.Profile.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0021/ProfileChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0021/ProfileChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0021/ProfileChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints four `PASS` groups followed by
`SW-0021 profile checks passed (4 groups).`

## Known limits

- State is in-memory and single-process; no PostgreSQL profile/plugin tables or
  restart recovery.
- No actual plugin loader, sandbox, protocol handshake, signature verification
  service or marketplace is included.
- The owner-approval identity is an in-process parameter; Host authentication and
  approval UI are not part of this slice.
- Persona prompt text is stored as data; no model call or prompt rendering is
  performed.
