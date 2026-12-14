# SW-0018 Device Runtime and workspace

This slice adds a deterministic workspace authorization library at
[Sereinwhile.Workspace](../../../src/Sereinwhile.Workspace/Sereinwhile.Workspace.csproj)
and a console contract fixture here. It enforces the owner/Agent scope, local
ACL, scoped grant permissions/prefixes, expiry, revocation, workspace lock and
offline state, and lexical containment. It performs no file I/O.

## What is enforced

- **Owner and Agent scope.** A grant is usable only by the matching
  `(owner_user_id, agent_id)` and the configured workspace id.
- **Local ACL + scoped grant.** The workspace scope lists allowed relative
  prefixes and operations. A grant can only narrow those prefixes/operations;
  a path must be under both the grant prefix and the local ACL prefix.
- **Directory containment.** Paths are normalized with `/`; rooted paths,
  drive/UNC paths, empty segments, `.`/`..` segments, trailing dots/spaces and
  invalid Windows file-name characters are rejected with a typed denial. A path
  outside the granted prefix is `DeniedEscape`.
- **Lock and offline.** `Lock()` and `GoOffline()` deny all grants until
  `Unlock()`/`GoOnline()`; the denials are typed `DeniedState`.
- **Expiry and revocation.** An expired grant is `DeniedExpired`; revocation is
  idempotent, records the time and increments the grant version, after which
  access is `DeniedRevoked`.
- **No execution.** This library does not read, write or execute files; a later
  Device Runtime adapter must resolve symlinks/reparse points and re-check the
  resolved path before opening it.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Workspace/Sereinwhile.Workspace.csproj -c Release
dotnet format src/Sereinwhile.Workspace/Sereinwhile.Workspace.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0018/WorkspaceChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0018/WorkspaceChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0018/WorkspaceChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints four `PASS` groups followed by
`SW-0018 workspace checks passed (4 groups).`

## Known limits

- No OS adapter, file watcher, local HTTP endpoint, native window or workspace
  UI is included.
- Lexical containment does not resolve symlinks/junctions/hard links; the
  adapter must do that and must not trust a pre-resolution decision.
- The local ACL is in-memory configuration, not a persisted Device Runtime
  database. There is no multi-device sync, offline cache or grant issuance UI.
- No file content is read or written, so no actual workspace operation is
  claimed.
