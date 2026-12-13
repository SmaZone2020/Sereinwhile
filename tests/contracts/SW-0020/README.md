# SW-0020 World Model and Living Projects

This slice adds an in-memory temporal world model at
[Sereinwhile.WorldModel](../../../src/Sereinwhile.WorldModel/Sereinwhile.WorldModel.csproj)
and a console contract fixture here. It proves temporal validity, scoped
retrieval, conflict detection, file-event provenance, supersession and
deletion propagation.

## What is enforced

- **Scope.** Claims are scoped by `(owner_user_id, agent_id, project_id)`;
  retrieval never crosses a scope.
- **Temporal claims.** Recall uses the half-open interval
  `ValidFrom <= at < ValidUntil`; a claim before its start or after its end is
  not recalled. Non-overlapping intervals may carry different values.
- **Conflict/duplicate.** Overlapping active claims with the same
  subject/predicate and a different value return `Conflict`; the same value
  returns `Duplicate`. The new claim is not stored.
- **Provenance.** Every claim carries a source kind/reference, content hash,
  observation time and creation time. `IngestFileEvent` turns a read-only file
  observation into a `file.event` claim and rejects path escapes, invalid
  hashes and out-of-order validity.
- **Supersession and deletion.** Superseding ends validity at the current time
  and increments the version; deletion marks the root and recursively marks
  claims whose `DerivedFrom` contains a deleted id.
- **No file I/O.** The library reads no file content; the adapter supplies the
  evidence hash.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.WorldModel/Sereinwhile.WorldModel.csproj -c Release
dotnet format src/Sereinwhile.WorldModel/Sereinwhile.WorldModel.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0020/WorldChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0020/WorldChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0020/WorldChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0020 world checks passed (5 groups).`

## Known limits

- State is in-memory and single-process; there is no PostgreSQL world schema,
  event log, restart recovery or projection/index.
- No file watcher or content reader is included; file events are injected and
  the caller owns path/hash evidence.
- Conflict resolution is a typed result; there is no automatic truth
  arbitration or UI.
- No model call, exploration, task execution, Host/API or UI is claimed.
