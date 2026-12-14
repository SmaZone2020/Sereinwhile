# P0 atomicity: budget settlement and chat completion

Status: Option A selected by the owner on 2026-12-14 and merged through
`feature/SW-0037-p0-atomicity` into `feature/SW-0034-integration`. Settlement
and chat completion are still not one transaction; the residual windows below
remain accepted and tracked.

## Problem

A completed model run settles its hard-budget reservation before the assistant
message and turn completion are written. If the process stops or the chat store
write fails after settlement commits, the user can be charged without a saved
assistant reply. The read-only Admin `recovery` report can detect orphaned
settled reservations and unfinalized turns, but it does not repair them. SW-0056
adds the Admin `reconcile` command for owner-scoped reporting and narrowly
approved safe repairs without mutating the budget ledger (see below).

## Selected Option A: durable completion draft

- Migration `20261213013211_AddCompletionDrafts` creates
  `sereinwhile.chat_completion_draft` (one row per turn, cascading from
  `chat_turn`).
- After a complete validated provider stream settles, `ChatService` stages the
  assistant message, usage and sources in the draft before calling
  `CompleteTurnAsync`.
- The draft requires a Pending owner/Agent/conversation-matching turn; a recorded
  reservation must be `Settled` or `Released`; recovery revalidates sources.
- If finalization fails after a draft was staged, the turn remains Pending with
  the draft intact. `FailStaleTurnsAsync` skips drafted turns so they are not
  overwritten as Interrupted.
- On Host startup, before the stale-turn sweep, recovery completes Pending drafts
  at most once, removes drafts for matching Completed turns, and marks
  terminal/mismatched/corrupt drafts as conflicts for review without overwriting
  terminal state.
- `Sereinwhile.Admin recovery` lists owner-scoped drafts, including
  conflict-marked rows, and tolerates a database migrated before the draft table
  existed.
- SW-0056 `Sereinwhile.Admin reconcile` (dry-run default, `--apply`) reports the
  same Option A residuals plus draft conflict reasons. `--apply` only removes
  redundant drafts for matching Completed turns and marks stale Pending turns
  (default older than 15 minutes, `--stale-minutes`) with Settled reservations
  and no draft as `Failed`/`Interrupted` with `reservation_retained=false`. It
  never modifies budget ledger rows, never completes drafts (Host startup recovery
  owns that), and keeps terminal/mismatched/corrupt/reservation-unresolved drafts
  report-only. Settled ledger orphans without a completed turn remain report-only
  because the ledger must not be rewritten.

## Residual windows

1. **Settlement-to-draft crash window**: a process stop after the settlement
   commit but before the draft write leaves a settled orphan with no draft. The
   recovery report can detect it; operator reconciliation is required.
2. **Draft-save failure handling (resolved)**: `ChatService` records a typed
   `StoreFailure` or `Unexpected` draft error and still attempts direct
   completion. If direct completion succeeds, the reply is saved and no draft is
   needed; if it also fails, the `failed` event reports that no recovery draft
   was staged, the turn is marked Failed, and the settled charge requires
   operator review. The SW-0017 failure-injection test covers both outcomes.
3. **Startup-only recovery**: recovery runs before the Host starts serving
   requests. A long-running Host does not retry a transient recovery failure
   until restart.
4. **Conflict-draft retention**: terminal, mismatched or corrupt drafts are
   retained and marked for operator review; they are not overwritten or
   auto-resolved.
5. **Not full atomicity**: settlement and chat completion remain separate
   transactions. Closing the remaining window requires the deferred Option B/C
   design (for example, settlement and chat completion in one PostgreSQL
   transaction).

## Verification

Deterministic coverage:

- `node tests/contracts/SW-0017/runner.mjs` (with `PG_BIN`): migration upgrade,
  draft staging, finalize-failure recovery, draft-save failure injection (direct
  completion succeeds / both writes fail), stale-sweep preservation, completed
  and terminal draft handling, owner-scoped recovery, ledger reservation checks
  and restart persistence.
- `node tests/contracts/SW-0036/runner.mjs` (with `PG_BIN`): Admin `recovery`
  draft group, owner isolation and previous-schema behavior.
- `node tests/contracts/SW-0056/runner.mjs` (with `PG_BIN`): tracked migration
  adoption/checksum/order checks, bounded retention/FK checks and
  `reconcile` dry-run/apply/idempotence/owner-isolation/schema-tolerance checks,
  including unchanged budget ledger rows.
- `node tests/contracts/SW-0032/runner.mjs` (with Docker): Host-container
  startup recovery before the stale sweep and the normal Compose smoke.
- `node scripts/quality.mjs`: builds, formatting, Web and MobileWeb checks.

Not Run in this change: a real process kill between settlement commit and draft
write; a long-running Host recovery trigger; native platforms.
