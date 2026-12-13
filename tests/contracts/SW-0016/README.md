# SW-0016 memory and dreaming

This slice adds a deterministic memory library at
[Sereinwhile.Memory](../../../src/Sereinwhile.Memory/Sereinwhile.Memory.csproj)
and a console contract fixture here. It covers source provenance, validity
intervals, conflict detection, temporary exclusion, supersession and recursive
deletion of derived facts, plus deterministic Dreaming consolidation, lexical
retrieval and a one-pass Dreaming scheduler worker. The default store is
in-memory; a PostgreSQL adapter has its own fixture and backs the loopback-only
Host memory API. The Host uses it as bounded system context for chat turns.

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
- **Dreaming consolidation.** `DreamingEngine` groups all non-deleted facts by
  subject/predicate, writes one derived summary per group with the source ids in
  `DerivedFrom`, is idempotent for the same input set and skips excluded facts.
- **Lexical retrieval.** `MemoryRetriever` calls the store's half-open recall,
  then scores subject (3), predicate (2) and value (1) term matches, a phrase
  bonus, source confidence and a 30-day recency decay. It supports subject/
  predicate filters, deterministic ordering, `MaxResults` and a character budget.
  It makes no model or vector call.
- **One-pass Dreaming worker.** `DreamingWorker` leases one durable scheduler
  task, accepts only `dreaming`/`dreaming:*` keys, runs consolidation and
  completes with a bounded JSON checkpoint. A mismatched owner/Agent or task key
  is released, never executed. It does not run a background polling loop; the
  host must call it and lease expiry remains the crash-recovery path.
- **No model or external activity.** The library never calls a model, network,
  tool or database; the PostgreSQL adapter is opt-in. The Host applies the
  embedded memory schema at startup and serves loopback-only recall, remember,
  exclude, delete and supersede endpoints scoped by the configured owner and an
  existing Agent.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Memory/Sereinwhile.Memory.csproj -c Release
dotnet format src/Sereinwhile.Memory/Sereinwhile.Memory.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0016/MemoryChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0016/MemoryChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0016/MemoryChecks.csproj --verify-no-changes --no-restore
# Optional durable adapter:
node tests/contracts/SW-0016-postgres/runner.mjs
git diff --check
```

The in-memory fixture prints eight `PASS` groups followed by
`SW-0016 memory checks passed (8 groups).` The PostgreSQL runner prints five
groups and `SW-0016 PostgreSQL memory checks passed.`

## Known limits

- The default store is in-memory; the PostgreSQL adapter backs the loopback-only
  Host memory API at startup, not an EF/Host migration. Retrieval is lexical
  only: there is no embedding/vector index, hybrid ranker or context-engine
  packing yet.
- The Host injects bounded lexical memory into the chat prompt and has an opt-in
  Dreaming loop (`SEREINWHILE_DREAMING_INTERVAL_SECONDS`, default off) that calls
  the one-pass worker; the default stack does not run it.
- Conflict handling returns `Conflict`; it does not automatically merge or
  create an approval workflow. The caller must decide whether to supersede.
- Deletion propagation follows explicit `DerivedFrom` links only. There is no
  cache/projection invalidation or external deletion propagation.
- Dreaming is deterministic library-level consolidation, not a model-driven
  background worker; the one-pass worker is tested with a fake scheduler, while
  the real PostgreSQL memory and scheduler stores have separate fixtures. There
  is no Host polling loop or combined restart runner yet.
- No browser UI, model, tool, network or multi-user authorization is claimed.
