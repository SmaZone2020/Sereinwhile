# SW-0010 cognitive kernel vertical slice

This slice adds a deterministic .NET 10 cognitive kernel at
[Sereinwhile.Cognition](../../../src/Sereinwhile.Cognition/Sereinwhile.Cognition.csproj)
and a contract fixture here. It implements the four logical worker boundaries,
an optimistic blackboard, event idempotency and the proposal-to-commit/Rest
cycle. It does not call a model, open a network connection, execute a tool or
persist to PostgreSQL.

## What is enforced

- **Four worker boundaries.** Subconscious can only wake or sleep. Consciousness
  can only submit bounded proposals including Rest. Dreaming can only propose
  `Reflect` or `Propose`. Execution can only validate an explicit grant and
  delegate to an injected authorized handler. None of them receives the
  blackboard writer.
- **One authoritative commit.** The kernel validates the source role, action,
  expected version, identifiers, evidence references, cost, residual risk and
  the mandatory Rest candidate for consciousness. At most one non-Rest action is
  committed.
- **Optimistic versioning.** An event or proposal batch with a stale
  `ExpectedVersion` is a typed `VersionConflict`; the stored state is unchanged.
  The caller must reread and repropose. No blind overwrite is performed.
- **Event idempotency.** An event id is recorded once per owner and Agent. A
  duplicate is acknowledged without a wake, proposal call or version change.
- **Rest is real.** An empty candidate set, a Rest-only set or a quiet heartbeat
  returns Rest without a committed action or version change. Rest never produces
  external activity.
- **Evidence and bounded fields.** Non-Rest proposals require at least one
  evidence reference. Proposal ids, scopes, outcomes, event summaries and wake
  reasons are bounded. Invalid candidates are filtered and reported.
- **Dreaming is offline.** Dreaming proposals are limited to reflection or
  proposal actions and do not mutate user data. The deterministic workers do not
  fabricate memory consolidation.
- **Execution is explicit.** Only the latest committed `ExecuteAuthorized`
  action may enter the execution boundary. A missing, expired, wrong-action or
  wrong-scope grant is refused. With no authorized handler the result is
  `ExecutionUnavailable`; the slice never claims an external effect.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Cognition/Sereinwhile.Cognition.csproj -c Release
dotnet format src/Sereinwhile.Cognition/Sereinwhile.Cognition.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0010/CognitiveChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0010/CognitiveChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0010/CognitiveChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture uses a fixed UTC clock and deterministic rule-based workers. It
prints six `PASS` groups followed by
`SW-0010 cognitive kernel checks passed (6 groups).`

## Known limits

- State is in-memory and is not durable. There is no PostgreSQL adapter, lease,
  scheduler, checkpoint or restart recovery yet; SW-0012 owns those boundaries.
- The included workers are deterministic rules, not an LLM or a motivation
  engine. SW-0011 replaces the fixed action ranking with the motivation score.
- The kernel does not call a model, tools, plugins or any external service.
  Execution without an injected handler is explicitly unavailable.
- No outbox event is emitted. The commit record is the only action record in
  this slice.
- The fixture uses one owner and one Agent at a time; cross-owner isolation and
  multi-node concurrency are not claimed.
- Cancellation is propagated to workers; a cancelled call is not converted into
  a successful commit.
