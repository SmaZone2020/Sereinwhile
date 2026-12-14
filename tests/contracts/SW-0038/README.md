# SW-0038 durable outbox consumer

This slice adds a transactional outbox consumer at
[Sereinwhile.Outbox](../../../src/Sereinwhile.Outbox/Sereinwhile.Outbox.csproj).
It uses the SW-0008 PostgreSQL outbox/receipt/effect schema and a deterministic
contract fixture. It does not publish an HTTP endpoint or execute a model/tool.

## What is enforced

- **Durable claim.** One batch selects unprocessed outbox rows with
  `FOR UPDATE SKIP LOCKED`; a concurrent consumer either receives a different
  row or zero rows.
- **Receipt before re-effect.** An existing `(tenant, event, consumer)` receipt
  causes the event to be acknowledged and counted as skipped without invoking the
  handler or writing another effect.
- **Effect idempotency.** Each returned effect key is inserted with
  `ON CONFLICT DO NOTHING` under `(tenant, event, consumer, effect_key)`.
- **Receipt/effect/ack transaction.** The receipt, effects and
  `outbox.processed/processed_at` update commit together. A handler exception or
  a malformed/duplicate effect key rolls back the batch and leaves the outbox row
  pending for a later retry.
- **Typed outcomes.** `None`, `InvalidRequest`, `HandlerFailed` and
  `StoreFailure` are distinct. The handler receives the opaque JSON payload text
  and no secrets are logged.
- **Idempotent producer.** `PostgresOutboxWriter` validates the tenant/event ids,
  event type and bounded JSON payload, inserts with `ON CONFLICT (event_id) DO
  NOTHING`, returns the existing envelope for a repeated id and never marks an
  event processed. The embedded schema is the same forward-only script used by
  the runner.
- **At-least-once boundary.** A handler can run again after a crash before
  commit; the receipt/effect tables keep local effects idempotent. Handlers that
  call an external system must carry their own idempotency key.

## Reproduce from the repository root

With PostgreSQL 18 tools in `PG_BIN`:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
dotnet build src/Sereinwhile.Outbox/Sereinwhile.Outbox.csproj -c Release
dotnet format src/Sereinwhile.Outbox/Sereinwhile.Outbox.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0038/OutboxChecks.csproj -c Release
node tests/contracts/SW-0038/runner.mjs
dotnet format tests/contracts/SW-0038/OutboxChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The runner creates a disposable cluster, applies
`src/Sereinwhile.Persistence/Sql/0001-state-and-outbox.sql`, runs the fixture and
removes its own cluster. The fixture prints two `PASS` lines and
`SW-0038 outbox checks passed (2 groups).`

## Check groups

1. Claim, process, receipt/effect/ack and empty second batch.
2. Redelivery with an existing receipt is skipped without a new handler call or
   effect.
3. Handler failure rolls back the batch; the same event succeeds on retry.
4. Two consumers with the same consumer id process one concurrent event exactly
   once.
5. An invalid effect key fails the batch and leaves the event pending.
6. The producer writes a pending event, returns the existing envelope for a
   repeated id, rejects invalid JSON/empty ids and does not mark the event
   processed.

## Known limits

- The schema remains the SW-0008 SQL embedded into `Sereinwhile.Outbox`, not an
  EF Core migration. Since SW-0056 the Host/Admin tracked ordered catalog applies
  it at startup/init and records it in `sereinwhile.schema_migration`. A
  same-transaction state/outbox writer is still required; the producer currently
  commits the outbox insert in its own transaction.
- The handler runs inside the outbox transaction. This is appropriate for local
  projection effects, not for slow external calls; an external handler must use
  its own idempotency and timeouts.
- There is no retry scheduling/backoff, dead-letter queue, batch timeout,
  telemetry sink or multi-node wake mechanism.
- The payload is opaque JSON text. This slice does not validate a domain schema
  or provide a projection registry.
- No HTTP, UI, model, tool, network or external side effect is claimed.
