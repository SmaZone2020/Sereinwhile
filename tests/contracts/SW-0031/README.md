# SW-0031 configured model provider adapter

This slice adds one typed OpenAI-compatible streaming adapter, a trusted
host-configuration resolver, an explicit model price, and a durable hard-budget
ledger. One retained policy session covers authorization, reservation,
`BeginExecution`, provider streaming, durable provider-validated usage receipt
persistence and settlement. The provider is called only after the reservation and
execution marker commit, and every settlement reads the stored receipt rather than
a caller-constructed usage value.

No live provider, paid call, chat UI, Host composition, Docker file, scheduler,
tool execution or cognition loop is part of this slice.

## What is enforced

- **One configured provider/model.** The Service resolves a trusted
  `ModelProviderRoute` from host configuration. The route must match the
  persisted Agent provider, model and host-side secret-key name exactly; chat
  input cannot select or change the endpoint, model, price or credential. A
  missing route or invalid price is a typed `PricingUnavailable` failure before
  any reservation or provider call. No production price is hard-coded.
- **Typed streaming adapter.** `OpenAiCompatibleModelProvider` uses the BCL
  `HttpClient` with an injectable `HttpMessageHandler`, reads server-sent events
  and yields text deltas, a validated usage object and a completion event. It
  does not use a model SDK.
- **Deadline and cancellation.** The execution service applies a bounded
  deadline through a linked `CancellationTokenSource`. A deadline is a typed
  `DeadlineExceeded` failure; caller cancellation is a typed `Cancelled`
  failure. A cancellation or deadline before the provider call releases the
  reservation; after the provider call has started, the reservation stays
  in flight because the provider may have generated billable output.
- **Typed provider failures.** Authentication, permission, rate limit, request
  rejection, upstream failure, ambiguous connection, interrupted stream,
  malformed response and malformed usage are distinct codes. Failure messages
  never contain the credential, prompt body, endpoint secret or raw provider
  body.
- **Validated usage only.** Settlement requires `prompt_tokens`,
  `completion_tokens` and a consistent `total_tokens`, all non-negative. A
  missing or malformed usage payload never settles: the reservation remains
  held and the run fails with `UsageMissing`, `UsageInvalid`, or a typed
  malformed-usage provider failure. After a complete validated stream, the
  service writes one durable `budget_usage_receipt` row in its own transaction.
  Settlement then reads that receipt back and charges only its validated actual
  cost. Usage above the reservation upper bound is retained for reconciliation
  instead of silently over-charging.
- **Receipt-only recovery.** `SettleRecoveredAsync` accepts no caller usage. It
  reads only the durable receipt for the recovered reservation, recomputes the
  cost from the reservation's original integer price snapshot, and rejects a
  receipt that does not reproduce its stored actual units. If no receipt exists,
  the call returns a typed `UsageReceiptMissing` result and preserves the
  in-flight reservation. Repeating the same receipt is idempotent; a different
  receipt for the same reservation is a typed settlement conflict.
- **Credential boundary.** The credential value is resolved from an
  environment-style host key at call time and placed only in the `Authorization`
  header. It is never part of `ModelChatRequest`, the JSON body, the ledger, the
  Agent export, the audit or a typed failure message. A prompt containing the
  resolved credential is rejected before the reservation. `ProviderCredential`
  redacts its `ToString`.
- **One policy session.** `ModelExecutionService` keeps one
  `CapabilityBudgetPolicy` instance through `Authorize`, `Reserve`,
  `BeginExecution`, provider work, receipt persistence and `Settle`. The fixture
  asserts the audit order `AuthorizationEvaluated`, `BudgetReserved`,
  `ExecutionStarted`, `BudgetSettled` for the same reservation and request.
- **Durable hard budget.** The new `budget_partition`, `budget_reservation` and
  `budget_usage_receipt` tables are the authoritative ledger. Reservation and
  settlement lock the partition row and commit the counters, reservation and
  receipt in PostgreSQL transactions, so concurrent requests cannot over-reserve.
  A restart reloads the persisted counters; it never reconstructs a fresh full
  budget. Settlement is idempotent for the same actual cost and a typed conflict
  for a different one. Recovery of an in-flight reservation settles only from its
  stored receipt; a reservation whose usage was missing, ambiguous or never
  receipted stays held.
- **Secret-safe persistence.** The ledger stores authorization identifiers and
  scope metadata needed for recovery, but no prompt body, credential or approval
  reference. The fixture scans every control-plane and ledger table for the
  credential sentinel.

## Design adjustment to SW-0009

The SW-0009 policy was in-memory only. This slice adds the smallest restore
surface needed for a durable session:

- `BudgetLedgerState` / `BudgetLedgerReservation` are explicit checkpoint
  records without approval references.
- `CapabilityBudgetPolicy` accepts an optional restored ledger and validates
  allocation limits, reservation ownership, active-reservation totals and
  execution/permit consistency before it can authorize anything.
- `TryExportBudgetLedger` exports one partition for the durable checkpoint.

The existing in-memory constructor and behavior are unchanged. The SW-0009
regression fixture still passes all six groups.

## Persistence and transaction boundaries

Two additive migrations own the ledger:

- `20261212114001_AddExecutionLedger` adds
  `sereinwhile.budget_partition` with check constraints for non-negative
  counters, `settled + reserved <= limit`, no repeated owner/agent/category,
  and a foreign key to `agent_budget_allocation`; and
  `sereinwhile.budget_reservation` with a unique
  owner/agent/category/idempotency key, state and execution check constraints,
  the original integer input/output price snapshot, and a foreign key to
  `budget_partition`. Recovery settlement uses the reservation price snapshot,
  not the current route price, so a later model configuration change cannot
  re-price an already-in-flight operation.
- `AddProviderUsageReceipt` adds `sereinwhile.budget_usage_receipt`, keyed by
  reservation and referencing `budget_reservation`, with non-negative token and
  actual-unit checks. A receipt is written only after a complete validated
  provider stream and before settlement.

The adapter locks `agent_instance` with `FOR UPDATE` before a new reservation,
then locks the partition with `FOR UPDATE`. Receipt persistence locks the
reservation row. Settlement locks the partition and the reservation in that order.
The provider call happens outside a database transaction. The receipt commits in
its own transaction so it survives a later settlement failure; settlement then
reads the receipt back and writes the partition, reservation and validated actual
cost in one transaction. This is the ADR-0006 single-store, single-owner
transaction boundary.

## Reproduce from the repository root

Build and static analysis:

```powershell
dotnet build src/Sereinwhile.Policy/Sereinwhile.Policy.csproj -c Release
dotnet build src/Sereinwhile.ControlPlane/Sereinwhile.ControlPlane.csproj -c Release
dotnet build src/Sereinwhile.ModelProvider/Sereinwhile.ModelProvider.csproj -c Release
dotnet build src/Sereinwhile.Persistence/Sereinwhile.Persistence.csproj -c Release
dotnet build tests/contracts/SW-0031/ModelProviderChecks.csproj -c Release
dotnet format src/Sereinwhile.Policy/Sereinwhile.Policy.csproj --verify-no-changes --no-restore
dotnet format src/Sereinwhile.ControlPlane/Sereinwhile.ControlPlane.csproj --verify-no-changes --no-restore
dotnet format src/Sereinwhile.ModelProvider/Sereinwhile.ModelProvider.csproj --verify-no-changes --no-restore
dotnet format src/Sereinwhile.Persistence/Sereinwhile.Persistence.csproj --verify-no-changes --no-restore
dotnet format tests/contracts/SW-0031/ModelProviderChecks.csproj --verify-no-changes --no-restore
git diff --check
```

Disposable PostgreSQL and synthetic HTTP fixture. `PG_BIN` must point at a
PostgreSQL 18 tool directory containing `initdb`, `pg_ctl` and `psql`:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0031/runner.mjs
```

The runner creates a brand-new cluster in a random temp directory, listens on a
random loopback port, builds the fixture, runs the synthetic HTTP and ledger
checks, restarts the real cluster, runs restart verification as a new process
against the same database, then stops the cluster and removes only the directory
it created. The ephemeral superuser password reaches client tools only through
`PGPASSWORD` and is never printed. No external provider or network service is
contacted.

## Check groups

1. Policy restore validation: a mismatched reserved total, mismatched limit or
   foreign reservation fails closed.
2. Synthetic HTTP adapter: streaming text and usage, reasoning-only and
   interleaved `reasoning_content` (never surfaced as visible answer text),
   HTTP 500, HTTP 401, malformed/negative usage, caller cancellation,
   credential header only.
3. Settlement: one policy-session audit order, validated actual cost, released
   remainder, durable partition counters, idempotent repeat, receipt idempotency
   and a conflicting receipt for the same reservation.
4. Missing usage: typed failure, no receipt, reservation retained, no settlement.
5. Malformed usage over synthetic HTTP: typed provider failure, reservation
   retained.
6. Provider error over synthetic HTTP: typed upstream failure, reservation
   retained.
7. Deadline over synthetic HTTP: typed `DeadlineExceeded`, reservation retained.
8. Caller cancellation: typed `Cancelled`, reservation retained.
9. Concurrent requests against a 500-unit limit: exactly two reservations reach
   the provider, four are denied, and the settled total stays within the limit.
10. Missing trusted route: typed `PricingUnavailable`, no provider call and no
    partition.
11. Credential in prompt: typed rejection before reservation and provider work.
12. Configuration export and every control-plane/ledger table contain no
    credential value.
13. Restart: the settled cost, one receipt-backed in-flight reservation and one
    receiptless in-flight reservation survive a real PostgreSQL restart; the
    original price snapshot survives; a new oversized request is denied; the
    receipt-backed reservation settles idempotently from the stored receipt even
    after the route price changes; the receiptless reservation is refused with
    `UsageReceiptMissing` and stays held.

The fixture prints one `PASS` line per group, then
`SW-0031 model provider checks passed.` after verified cluster shutdown and
removal.

## Migration and rollback

The migrations are additive and own only the three ledger tables. To roll back the
slice, stop model execution, confirm there are no active in-flight reservations
that must be reconciled, then revert `AddProviderUsageReceipt` and
`AddExecutionLedger` (or drop `budget_usage_receipt`, `budget_reservation` and
`budget_partition`). The control-plane tables remain unchanged. Do not drop a
ledger table while an in-flight reservation is still held; that would free budget
whose provider outcome is unknown.

## Known limits and open decisions

- No live provider capability probe, pricing lookup or paid call is performed.
  The endpoint, model, secret-key name and integer price are trusted host
  configuration; the exact production values remain a user/host decision.
- The adapter covers a minimal OpenAI-compatible SSE subset: one choice, string
  `delta.content`, optional finish reason, and the final usage object. Tool
  calls, vision, structured output and provider-specific fields are not mapped.
  Reasoning deltas (`reasoning_content`) are deliberately ignored as visible
  output, including a reasoning-only stream that exhausts the output cap; the
  standard prompt/completion token counts are still validated for settlement.
  A provider that does not implement the compatible usage contract must be
  adapted before settlement. A stream that ends without a completion event is
  treated as interrupted and does not settle.
- A zero-price route is rejected because the SW-0009 policy requires a positive
  reservation. A genuinely free local model needs an explicit non-zero accounting
  price or a separately reviewed policy change.
- The reservation uses UTF-8 bytes of the role and content plus a fixed
  per-message overhead as a conservative input-token upper bound, plus the full
  configured output limit. Actual usage above that bound is retained for
  reconciliation, not charged. This is conservative for byte-level tokenizers
  but is not a universal tokenizer guarantee.
- A provider HTTP error after `BeginExecution` retains the reservation even when
  the provider probably did not bill, because a failed request can still have
  been accepted or partially processed. Operator reconciliation is required.
- Reservation idempotency across a process restart is not replayed through a
  new ticket. A new attempt should use a new idempotency key; settlement by
  reservation ID is idempotent.
- Recovery settlement reads only the durable provider-validated receipt written by
  the execution service. A crash before the receipt commits leaves no receipt, so
  recovery refuses to settle and preserves the reservation even if the provider
  may have reported usage just before the crash. A receipt is a record that a
  complete validated stream was observed by this process; it does not re-verify a
  provider response that was never received. The receipt stores only validated
  token counts and actual units, never a prompt, response body or credential.
- The durable ledger uses PostgreSQL row locks. Multi-node coordination beyond
  the single database is not claimed, and no outbox event or scheduler is
  emitted.
- No Host composition, HTTP listener, Web UI, Docker file, background job,
  approval UI, budget inspection UI or external tool execution is implemented.
  The host must configure a bounded `HttpClient.Timeout` (or disable it) so the
  execution deadline is the effective bound.
- No rate-limit retry, circuit breaker, streaming backpressure policy or provider
  capability routing is implemented.
- The adapter and service emit no provider request/response or credential logs.
  The host must not enable HTTP body logging for the provider `HttpClient`; a
  header-only diagnostic policy is a host responsibility.
- Audit events are returned in the typed execution events; they are not written
  to a separate durable sink in this slice. The existing control-plane audit is
  unchanged. Preflight failures return a typed failure and are not written to the
  control-plane audit here; a host may record them separately.
