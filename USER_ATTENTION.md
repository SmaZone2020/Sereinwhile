# User attention and pending decisions

Last updated: 2026-12-13 09:45 Beijing (UTC+8)
Operator: autonomous OpenCode session
Branch: `feature/SW-0037-p0-atomicity` (experimental Option A, not merged)

This file is the human handoff for the unattended shift. It lists what has been
decided automatically under the instruction "all approvals follow your
recommendation", what still needs your attention, and what must not be treated
as released or production-ready.

## Current integration state

- Integration branch: `feature/SW-0034-integration`
- Base: `feature/SW-0032-docker-composition` at `9ec4f47`
- Included:
  - SW-0032 Docker composition and Host changes: `0954b77`
  - SW-0004 font/avatar licensing decision: `3dfa0e3`
  - SW-0005 MAUI native-window probe: `d20d500`
  - SW-0035 chat turn serialization/idempotency/ledger retention: `64d42d7`
  - SW-0036 host-side Agent admin CLI: `b36f2ee`
  - SW-0036 read-only recovery report: `613d385`; populated fixture `95e3c76`
  - Compose shutdown/restart hardening: `f5a8636`
  - SW-0030 service status screen: `cff0183` on its own archived branch
- Not merged:
  - SW-0029 one-button Docker preview
  - SW-0030 service status screen
  - `main` (local `main` is still `cc838e9`; nothing is pushed)
- Canonical local run path is the SW-0032 Compose stack at
  `http://127.0.0.1:5217/`, not the old `8080` preview.

## Verification passed on the integration branch

- SW-0032 full isolated Docker runtime smoke: startup, real Web page, roster,
  streamed text/source/usage, persisted conversation, settled budget, Host
  restart resume, paused/revoked fail-closed, version-1 demo status repair with
  an operator-pause preservation control, and request-field rejection. Rerun
  after all review fixes and passed again.
- SW-0017 browser matrix: 40 cases plus interaction, request-boundary and
  Host-restart resume checks.
- SW-0017 PostgreSQL runner: all seed and restart groups, including the
  previous-migration upgrade with duplicate pending turns and Active/Settled
  retention, same-key lock race, post-lock history race, store guards,
  payload-matched pending/cancelled retry reporting with the held reservation,
  exactly-once current input and anchor history, a missing-turn reservation
  guard, row-lock interleavers for the conditional completion and failure
  guards, the empty completion's own Settled ledger state, and
  turn-serialization/idempotency checks.
- SW-0013 control-plane runner: all seed and restart groups.
- SW-0031 provider/ledger runner: all seed and restart groups, including
  receipt-backed recovery and receiptless retention.
- SW-0008 PostgreSQL state/outbox spike: rollback, restart, logical restore,
  dedupe, tenant scope, optimistic concurrency and event uniqueness.
- SW-0036 admin CLI: disposable PostgreSQL lifecycle, idempotent replay,
  stale-version rejection, empty and populated recovery reports, and
  second-owner/missing-assistant-message recovery controls.
- SW-0007 prompt probe: 107 passed, 0 failed.
- Local quality gate: Host/Admin builds plus format verification for the backend
  projects and the existing probes.
- Compose hardening: Host `on-failure:5`, Host/PostgreSQL stop grace 30s,
  provider 10s; full Docker smoke passed afterward.

## Decisions taken automatically

1. **Agent setup surface: host-side admin CLI (option A).** No unauthenticated
   HTTP admin endpoints. This keeps the current loopback single-owner boundary.
2. **SW-0029 and SW-0030 are archived, not merged.** They describe an older
   preview/status path and conflict with the real Host. The old paths remain on
   their branches for history.
3. **No push, no merge into `main`, no tags, no release.** Only local atomic
   commits are being made.
4. **No live provider or paid call.** All model-path evidence remains synthetic
   and local.
5. **Docker runtime smoke passed** on the integration branch after Docker
   Desktop started: isolated Compose startup, Web page, roster, streamed
   text/source/usage, persisted conversation, settled budget, Host restart
   resume, paused/revoked fail-closed behavior and request-field rejection. No
   live provider was used.
6. **The read-only review findings were fixed in place** for the migration
   upgrade, turn lock ordering, post-lock history, empty-completion retention,
   stale-write guards, recovery scoping and demo status repair. The remaining
   P0 settlement/chat atomicity gap was not half-fixed; it still needs the
   reviewed draft/recovery or shared-transaction design.
7. **P0 default B applied at 03:00 on the integration branch.** After the user
   extended the shift by five hours, Option A was implemented on this separate
   unmerged branch for review. The integration branch still uses B; merging this
   branch is a separate decision.

## Things you need to do or decide

1. **Docker Desktop**: keep it running if you want to rerun the SW-0032 smoke or
   use the local chat at `127.0.0.1:5217`. The full isolated smoke already passed
   after Docker started; no action is needed for the recorded evidence.
2. **Later, explicitly authorize or reject** pushing branches or merging into
   `main`. This has not been done.
3. **Decide the P0 settlement/chat atomicity fix** before treating the chat MVP
   as complete. The recommended path is Option A in `P0-ATOMICITY.md` with a
   failure-injection and restart test.
4. **Real provider**: if you want a live model call, provide the host-side
   endpoint, model, secret-key name and integer price through a safe host
   configuration channel. Do not paste credentials into the browser, a prompt,
   a database row or a chat message.
5. **Font/avatar release gates**: Source Han Serif is conditionally usable under
   OFL 1.1; vivo Sans package-level redistribution terms and the Lvy Ma avatar
   rights remain unresolved. Do not publish those assets yet.
6. **Native coverage**: Android WebView, iOS WKWebView, real OS IME/keyboard,
   rotation, device safe areas, screen reader, high-contrast and 200% zoom are
   Not Run. SW-0006 is a Web shell, not native validation.
7. **Network exposure**: the Host has no authentication, TLS, CSRF/Origin
   protection, rate limiting or multi-user authorization. Keep it loopback-only.

## Backend risks found by review

These are the highest-priority correctness issues, not UI polish:

1. **P0 reduced on this branch, residual windows open.** This branch adds a
   durable completion draft and startup recovery, so a finalize failure after
   settlement can be completed on the next start. The stale sweep preserves
   drafted turns, draft save is Pending/owner-scoped, recovery validates the
   recorded reservation and sources, and terminal conflicts are never
   overwritten. Residual windows remain: a crash between the settlement commit
   and the draft write leaves a settled orphan with no draft; a draft-save
   failure is silent; and recovery only runs at startup, so a long-running Host
   cannot self-heal until restarted. Review this branch before merging; the
   integration branch remains on decision B.
2. **Resolved in `64d42d7`: stale-turn retention is now ledger-backed.** Host
   startup reads the durable reservation state instead of inferring retention
   from a non-null id.
3. **Resolved in `64d42d7` and the review fixes:** per-conversation turn
   serialization takes the advisory lock before the idempotency lookup, and the
   partial unique index remains the durable defense. The migration pre-cleans
   duplicate pending turns, so an upgrade cannot fail at startup.
4. **Resolved in `64d42d7` and the review fixes:** idempotency is payload-bound;
   history is rebuilt after the turn lock so a just-completed reply is in the
   model context; a settled empty completion is not reported as retained; and
   stale reservation/completion writes fail closed.
5. **Available: host-side Agent control** in `Sereinwhile.Admin` (SW-0036):
   list/create/show/export/audit/configure/pause/resume/revoke with explicit
   grants and hard budgets, plus a read-only `recovery` report for held
   reservations and unfinalized turns. There is still no browser-side Agent
   management UI or HTTP admin endpoint.
6. **Open, design-only: outbox, scheduler, cognitive workers, memory,
   exploration and tools.** No autonomous cognitive loop is implemented.

## Telegram bridge

- Bot: `@opencode_smazone_bot`
- `/start` has been received; `/status` and `/help` are available.
- The bridge daemon polls Telegram, handles inline buttons and text replies,
  and writes state outside the repository.
- The bridge support directory on this machine:
  `C:\Users\SmaZo\AppData\Local\Temp\opencode\sereinwhile-autopilot`
- If the daemon stops, a 5-minute watchdog automation restarts it.
- If no answer arrives for a question, the agent uses the stated conservative
  default after the timeout and continues.

## Safety notes

- No bot token is stored in the repository.
- No private data, credential, or secret is written into product tables, logs,
  exports or Telegram messages.
- The SW-0032 demo database password and provider key are declared local,
  non-secret demo values. Do not reuse them for a real deployment.
