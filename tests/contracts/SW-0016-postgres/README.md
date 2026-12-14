# SW-0016 PostgreSQL memory adapter

This adds a durable PostgreSQL implementation of `IMemoryStore` at
[Sereinwhile.Memory.Postgres](../../../src/Sereinwhile.Memory.Postgres/Sereinwhile.Memory.Postgres.csproj)
and a disposable-cluster fixture here. The schema is applied by the runner and
the Host startup path (`MemorySchema.ApplyAsync`).

## What is enforced

- **Durable facts.** Owner/Agent/memory id identity, subject, predicate, value,
  validity interval, source fields, status, exclusion time, version and
  timestamps are stored in `sereinwhile.memory_fact`.
- **Provenance and derived links.** `memory_derived_from` records each source
  memory id with a composite foreign key.
- **Transactional conflict checks.** Remember acquires a transaction-scoped
  advisory lock for the owner/Agent/subject/predicate, rejects duplicate ids and
  overlapping active facts with a different value. Non-overlapping history is
  allowed.
- **Recall and lifecycle.** Recall uses the half-open interval and exclusion
  time; exclude/supersede/read update one row with an optimistic version bump;
  delete uses a recursive CTE over `memory_derived_from`.
- **Restart persistence.** The fixture disposes the store, opens a new store
  against the same database and verifies recall and conflict detection.

## Reproduce from the repository root

Set `PG_BIN` to the PostgreSQL tool directory, then:

```powershell
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0016-postgres/runner.mjs
```

The runner builds the fixture, creates a disposable PostgreSQL cluster, applies
`src/Sereinwhile.Memory.Postgres/Sql/0001-memory.sql`, runs the five groups and
removes the cluster. Output ends with
`SW-0016 PostgreSQL memory checks passed (5 groups).`

## Known limits

- The schema is applied by the runner and the Host startup path, not an EF
  migration.
- Writes serialize conflict checks with an advisory lock, but there is no
  retry/serializable-transaction policy for high-contention deployments.
- Retrieval is lexical only; no embedding/vector ranker, chat-context injection,
  background Dreaming loop or browser UI is included.
- The SQL schema is not yet documented in `docs/architecture/DATABASE_SCHEMA.md`.
