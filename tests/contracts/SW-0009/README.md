# SW-0009 capability and budget policy

This slice adds a production-oriented .NET 10 policy library at [Sereinwhile.Policy](../../../src/Sereinwhile.Policy/Sereinwhile.Policy.csproj) and a deterministic contract fixture here. It implements capability authorization and hard budget reservation/settlement only. It does not execute an external operation, call a model, open a network connection, read a workspace, or provide a UI.

## What is enforced

- Deny by default. A grant is usable only for the exact owner, agent, capability, resource scope, operation, purpose, approval mode and policy version; the grant must also be unrevoked and unexpired.
- Per-operation approval is fail-closed. The host injects a trusted, synchronous `IPolicyApprovalVerifier`. The policy presents the approval reference, request ID, grant ID, owner, agent, capability, operation, purpose, scope, approval mode, budget category, policy version and current time. Only an explicit verified result allows the request. A missing verifier, an unknown or expired approval, any field mismatch or a verifier exception is denied as `ApprovalNotVerified`; an approval reference string alone is never proof of approval. A request ID addresses at most one issued ticket for its owner and agent: an identical `Authorize` retry returns the same ticket, while a changed request, a consumed ticket or an expired ticket is denied. The bound grant and approval are re-evaluated on an identical replay.
- Resource scopes use explicit `global`, whole-scope, exact-resource and segment-aware prefix forms. Traversal, absolute paths, backslashes, empty segments and prefix-boundary escapes are rejected before matching. Matching is case-sensitive.
- Budgets are partitioned by owner, agent and category (`UserInteraction`, `Background`, `Maintenance`, `AuthorizedTask`). Amounts are nonnegative integer `long` units; no floating-point accounting is used.
- Reservations, revocation, settlement, release and the one-time begin-execution step share one in-process linearization gate. A revoke either wins before a reservation/begin or observes an already-started operation.
- Once `BeginExecution` returns an execution permit, the operation is in flight. Revocation cannot recall it or release its reservation. An expired in-flight reservation stays held and can still be settled; an expired not-started reservation is recovered.
- Settlement requires a successfully issued execution permit. `Settle` before `BeginExecution` returns `ExecutionNotStarted` and leaves the reservation and budget unchanged. Settlement is idempotent for the same actual cost and conflicted for a different cost. Release is idempotent. Settling above the reserved amount is charged only from remaining partition capacity; otherwise it is denied without changing the ledger.
- Audit, ticket, reservation and permit identifiers are generated before the mutation they address. A malformed or duplicate generated ticket, reservation or permit identifier is a typed denial before any budget or execution-state change and before a ticket is inserted. A ticket must already exist and match its issued request and grant before `Reserve` consults idempotency state, so a forged or unissued ticket cannot probe or read an existing reservation. An expired ticket can only replay its already-consumed reservation; it cannot create a new one. A generator exception propagates without partially changing grants, tickets, budgets, execution state, settlement, release, recovery or revocation.
- `DateTimeOffset` overflow while computing a ticket or reservation expiry is a typed `TimeOverflow` denial that creates no ticket, reservation or budget change.
- Audit records contain identifiers, action, outcome, policy version and integer amount only. Purposes, resource paths, approval references, idempotency keys and request bodies are excluded.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Policy/Sereinwhile.Policy.csproj -c Release
dotnet format src/Sereinwhile.Policy/Sereinwhile.Policy.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0009/PolicyChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0009/PolicyChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0009/PolicyChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture uses a fixed UTC start, an injected manual clock and deterministic ticket/reservation/permit identifiers. It prints six `PASS` groups followed by `SW-0009 policy contract checks passed (6 groups).`

## Known limits

- State is in-memory and is not durable. No PostgreSQL, EF Core, Marten, outbox or restart recovery adapter is wired. A future persistence adapter must preserve the same single-transaction linearization boundary.
- The approval verifier is a trusted in-process component supplied by the host. This slice does not implement an approval store, cryptographic signature verification, an approval decision UI or an external approval service. The host must bind the verifier to real user approval; a missing verifier denies. The policy performs no I/O while holding its gate and does not log approval references or verifier exception details.
- The policy version is fixed for the lifetime of an instance. There is no policy-version advancement command.
- Audit events are returned on typed results; this slice does not persist them or provide a sink. They contain the minimal fields described above.
- Coordination is limited to one process and one policy instance. Multi-process or multi-node budgets are not implemented.
- Settling an in-flight operation above its reservation and above remaining capacity is rejected. The reservation remains active for operator reconciliation; the policy never records an over-limit charge.
- Scope matching is lexical over opaque references. It is not an OS filesystem ACL, symlink or volume permission check.
- An idempotency key stays bound to its original reservation, including after expiry, release or settlement. A reservation replay requires the issued ticket to remain in the policy; an expired ticket evicted by a later authorization is denied, while the key remains bound and a different attempt conflicts. Use a new key for a new attempt.
- The request-to-ticket binding and the sets of issued ticket and permit identifiers are in-memory and grow for the lifetime of the instance. They are not a durable idempotency store. The policy binds one ticket per owner/agent/request ID but does not consume approval references across different request IDs; the trusted verifier must reject approval replay where approvals are single-use.
- Budget versions increment as `long` values with checked arithmetic. Exhaustion at `long.MaxValue` is not practically reachable in this in-memory slice and is not separately exercised.
- Aggregate released-unit counters in recovery/revocation saturate at `long.MaxValue`; individual partitions remain bounded by their configured limit.
- The injected identifier source is trusted infrastructure. The policy does not retry a generator exception; callers must recover. Generated identifiers that are malformed or collide within their identifier type are rejected as typed denials. Audit identifiers use the same injected source but are resolved before mutation, so an audit identifier failure cannot change business or budget state.
- No soak, benchmark, database, UI, model or external-side-effect test is claimed.
