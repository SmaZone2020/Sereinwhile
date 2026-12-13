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
- **Supersession and deletion.** Superseding ends validity at a time after the
  claim's start and increments the version; a future-dated claim cannot be
  superseded before it starts. A derived claim must reference an existing,
  non-deleted parent in the same scope; duplicate links are rejected. Deletion
  marks the root and recursively marks derived claims, including descendants
  under an already-deleted intermediary.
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

- The core is in-memory and single-process. The optional
  [PostgreSQL adapter](../SW-0020-postgres/README.md) provides a
  durable projection with restart recovery; there is no event log, ranking or
  graph projection.
- No file watcher or content reader is included; file events are injected and
  the caller owns path/hash evidence.
- Conflict resolution is a typed result; there is no automatic truth
  arbitration or UI.
- No model call, exploration, task execution, Host/API or UI is claimed.
