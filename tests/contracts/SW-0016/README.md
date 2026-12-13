# SW-0016 memory and dreaming

This slice adds a deterministic memory library at
[Sereinwhile.Memory](../../../src/Sereinwhile.Memory/Sereinwhile.Memory.csproj)
and a console contract fixture here. It covers source provenance, validity
intervals, conflict detection, temporary exclusion, supersession and recursive
deletion of derived facts. It is in-memory and is not yet wired to the Host,
context engine, model provider or Dreaming worker.

## What is enforced

- **Source and time.** Every fact carries a bounded source id/kind/reference,
  observation time and confidence. Recall uses half-open validity intervals:
  `ValidFrom <= at < ValidUntil`; an excluded fact is hidden until its exclusion
  time.
- **Owner/Agent isolation.** Recall, read, exclusion, deletion and supersession
  are scoped by `(owner_user_id, agent_id)`.
- **Conflict detection.** Two active facts with the same subject/predicate,
  overlapping validity and different values return `Conflict`; the new fact is
  not written. Non-overlapping values are allowed, so temporal history works.
- **Temporary exclusion.** `ExcludedUntil` hides a fact from recall until the
  specified future time; it remains readable and can return later.
- **Permanent deletion with propagation.** Deleting a fact marks it `Deleted` and
  recursively marks facts whose `DerivedFrom` contains a deleted id. Superseded
  facts keep their history but are not recalled.
- **Bounded validation.** Empty ids, bad validity intervals, invalid confidence
  and overlong text fail closed. Duplicate memory ids are idempotent conflicts.
- **No model or external activity.** The library never calls a model, network,
  tool or database.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Memory/Sereinwhile.Memory.csproj -c Release
dotnet format src/Sereinwhile.Memory/Sereinwhile.Memory.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0016/MemoryChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0016/MemoryChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0016/MemoryChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0016 memory checks passed (5 groups).`

## Known limits

- State is in-memory, single-process and not durable. There is no PostgreSQL
  memory schema, index, retrieval/embedding ranker or restart recovery yet.
- Conflict handling returns `Conflict`; it does not automatically merge or
  create an approval workflow. The caller must decide whether to supersede.
- Deletion propagation follows explicit `DerivedFrom` links only. There is no
  cache/projection invalidation or external deletion propagation.
- Dreaming is not implemented as a separate worker in this slice; the memory
  lifecycle primitives are ready for a later Dreaming/consolidation slice.
- No Host/API/UI, model, tool, network or multi-user authorization is claimed.
