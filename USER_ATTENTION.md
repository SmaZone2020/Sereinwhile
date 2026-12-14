# User attention and pending decisions

Last updated: 2026-12-14 19:35 Beijing (UTC+8)
Operator: autonomous OpenCode session

The extended shift targeted 2026-12-13 18:00 Beijing; the host restarted and
this final wrap-up was completed on 2026-12-14. No production code changed after
the gates recorded below, and no gate was left running.

This file is the human handoff for the unattended shift. It lists what has been
decided automatically under the instruction "all approvals follow your
recommendation", what still needs your attention, and what must not be treated
as released or production-ready.

## Current integration state

- Integration branch: `feature/SW-0034-integration` at HEAD `4e57c96`
  (tracked worktree clean; untracked local test logs remain). Nothing is pushed,
  merged into `main`, tagged or released. Local `main` is still `cc838e9`.
- Base: `feature/SW-0032-docker-composition` at `9ec4f47`
- Included:
  - SW-0032 Docker composition and Host changes: `0954b77`
  - SW-0004 font/avatar licensing decision: `3dfa0e3`
  - SW-0005 MAUI native-window probe: `d20d500`
  - SW-0035 chat turn serialization/idempotency/ledger retention: `64d42d7`
  - SW-0036 host-side Agent admin CLI: `b36f2ee`
  - SW-0036 read-only recovery report: `613d385`; populated fixture `95e3c76`
  - Compose shutdown/restart hardening: `f5a8636`
  - Decision-B single-owner token/TLS Host profile: `94ba6da`
  - ChatGPT/Claude-style Web chat redesign: `23fbe49`
  - Removal of browser debug captures: `4e57c96`
  - SW-0030 service status screen: `cff0183` on its own archived branch
- Not merged:
  - SW-0029 one-button Docker preview
  - SW-0030 service status screen
  - SW-0037 P0 Option A atomicity branch (see below)
  - `main` (local `main` is still `cc838e9`; nothing is pushed)
- Canonical local run path is the SW-0032 Compose stack at
  `http://127.0.0.1:5217/` (currently plain HTTP test mode; see below), not the
  old `8080` preview.
- Executable contracts: [HTTP/SSE](docs/architecture/API_CONTRACT.md),
  [database schema](docs/architecture/DATABASE_SCHEMA.md), and
  [Web client/UI baseline](docs/architecture/WEB_CLIENT.md).

## Experimental P0 branch (not merged)

The five-hour shift extension was used to implement P0 Option A on the separate
local branch `feature/SW-0037-p0-atomicity` (worktree
`C:\Users\SmaZo\.codex\worktrees\sw-0037-p0-atomicity\Sereinwhile`, HEAD
`756e958`; docs-only after implementation `227db5a` and hardening `923139f`).
It adds a durable completion draft, startup recovery before the stale-turn
sweep, and an Admin draft report. A review then hardened the stale sweep,
transient retry, owner/Pending scoping, previous-schema Admin behavior and
reservation/source validation. The branch passed quality, SW-0017 (runner and
browser), SW-0013, SW-0031, SW-0032 Docker and SW-0036. Residual windows (the
settlement-to-draft write, silent draft-save failure, startup-only recovery and
conflict-draft retention) are documented. Settlement and chat completion are
still not one transaction. The integration branch remains on decision B;
merging the experimental branch is a separate review decision.

## Product access (HTTP test mode; decision B saved)

- At the user's request for testing, the running product was switched to plain
  HTTP with no authentication and published on `0.0.0.0:5217`. The decision-B
  environment was saved in git-ignored `certs/remote-profile.env` for one-command
  restoration. Plain HTTP/no-auth is for the trusted local LAN only; restore the
  decision-B profile before any broader exposure.
- Local URL: `http://127.0.0.1:5217/`; LAN URL: `http://10.17.227.179:5217/`
  (no password in test mode). Before the host restart the final stack was
  healthy (`up=0`, health 200) and the HTTP UI chat passed.
- After the host restart Docker Desktop is not running, so the live stack is
  currently stopped and those URLs are not reachable. Start Docker Desktop and
  run `docker compose up -d --wait` in the integration worktree to restore it.
- Decision B profile when restored from `certs/remote-profile.env`: local URL
  `https://127.0.0.1:5217/`, LAN URL `https://10.17.227.179:5217/`, username
  `owner`, password read from git-ignored `certs/access-token.txt` (never stored
  in the repository, logs or chat). The certificate is self-signed; accept the
  browser warning once. For another device, allow inbound TCP 5217 in Windows
  Firewall if the LAN page does not load. If the IP changes, regenerate the
  certificate with the new IP in its SAN.
- The stack runs from `compose.yaml` with a local `.env`; it preserves the
  existing `sereinwhile-postgres-data` volume. `/api/health` stays open for the
  container probe; with decision B every other route requires the token. The
  default loopback stack and all test runners explicitly disable this profile.

## Backend completion (12:00-18:00 shift)

The remaining backend vertical slices are implemented as deterministic,
injected-boundary libraries, with durable PostgreSQL adapters where noted. They
are committed locally; none is a UI page, a release, or a production claim.

- Cognitive kernel (`Sereinwhile.Cognition`): four worker boundaries, optimistic
  blackboard, idempotent events, proposal validation and an execution-grant
  boundary.
- Motivation (`Sereinwhile.Motivation`): seven bounded drives, virtual-clock
  decay, verified satisfaction, deterministic scoring and Rest.
- Durable scheduler (`Sereinwhile.Scheduler`): PostgreSQL lease/checkpoint
  engine with idempotent wake keys, pause/budget gates and expired-lease
  takeover; a Host-side Dreaming loop uses it.
- Durable outbox (`Sereinwhile.Outbox`): idempotent producer and transactional
  consumer with receipts/effects/acks.
- Memory (`Sereinwhile.Memory`, `.Postgres`, `.Worker`): facts, retrieval,
  Dreaming consolidation, a one-pass worker and a loopback Host memory API;
  chat turns can receive bounded recalled context.
- Radar/Inbox, workspace authorization, bounded tasks and tool approvals, MCP
  stdio plus reviewed skills, temporal world model, profile/plugin lifecycle,
  mind/journal/prompt studio and evolution/lab. Radar has a durable discovery
  projection; Inbox, mind and evolution remain in-memory.
- Durable task, world, profile, Radar and evolution adapters: `Tasks.Postgres`
  (version-guarded aggregate, owner-bound approvals), `WorldModel.Postgres`
  (scoped advisory lock, derived-parent checks, recursive derived deletion),
  `Profile.Postgres` (atomic fact versioning, row-locked plugin transitions,
  approved hash/protocol), `Exploration.Postgres` (scoped URL/id dedupe and
  ordered listing) and `Evolution.Postgres` (row-locked proposal/experiment
  transitions). Each has a disposable-PostgreSQL fixture with restart coverage.
- Verification: `node scripts/quality.mjs` passes; the full deterministic
  fixture matrix passes, including six disposable-PostgreSQL adapter runners
  (memory, tasks, world, profile, Radar, evolution); the SW-0017 runner and the
  40-case browser matrix pass at HEAD; the SW-0032 Docker composition passed
  300s, 1,800s and 7,200s soaks with the Dreaming loop, and five live chat turns
  during the 7,200s soak passed with validated usage.
- Final UI verification on the final tree: ChatGPT/Claude-style desktop and
  mobile shells (sidebar agent status dots and chats, centered conversation,
  user bubbles, assistant rows with inline citations, borderless composer,
  removed technical inspector/footer/provider/model/usage/activity/setup copy).
  `node scripts/quality.mjs` passed (`quality=0`, `quality-ui.log`); the Web
  strict build/`verify` passed (44 pinned files); `node tests/contracts/SW-0017/browser.mjs`
  passed all 40 matrix cases plus interaction, IME, Shift+Enter, keyboard,
  touch, safe-area, request-boundary and Host-restart resume checks
  (`matrix-browser-ui2.log`); Docker Compose rebuilt with healthy services,
  `/api/health` returned 200 and the real HTTP UI chat passed at `127.0.0.1:5217`
  (`product-ui-final.log`; screenshot in the autopilot support directory).

Not implemented: OIDC/roles/multi-user authorization and broader per-route
authorization beyond the decision-B single-owner token/TLS profile (implemented
in `94ba6da`; currently disabled by the HTTP test-mode `.env`), browser-side
task/profile/world/admin pages, native device validation, signed plugin
manifests, a network Radar adapter and a file watcher. No broader identity
provider decision has been made.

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
- Local quality gate on the final tree (`4e57c96`): `node scripts/quality.mjs`
  passed (`quality=0`) after the UI redesign, including Host/Admin and new
  backend builds, format verification, probes, Web/MobileWeb strict builds and
  mobile Web verification.
- Final UI browser matrix: 40 cases plus interaction, request-boundary and
  Host-restart resume checks passed after the redesign; screenshots regenerated
  in `tests/contracts/SW-0017/screenshots` (debug captures removed).
- Final Docker/Web smoke: rebuild healthy, health 200, real UI chat over HTTP
  test mode passed; ran after the final code commits and before the host restart.
- Not Run at wrap-up: Docker/live-stack checks after the host restart (Docker
  Desktop is not running; no fresh gate started to avoid duplicate work); a live
  paid provider call after the UI redesign (the Docker UI chat used the
  deterministic synthetic provider; the earlier opt-in `deepseek-flash` smoke
  was backend-only); native Windows/Android/iOS matrix, real OS IME/keyboard,
  rotation/safe-area hardware, screen reader, high-contrast/200% zoom, device
  crash/soak and release packaging; push/merge/tag/release.
- Compose hardening: Host `on-failure:5`, Host/PostgreSQL stop grace 30s,
  provider 10s; full Docker smoke passed afterward.
- Live provider smoke against `https://vite.sma.zone/v1/chat/completions` with
  `deepseek-flash`: roster, conversation, SSE completion (`LIVE_OK`), usage
  38/57 and 38/41 across two runs, 2 settled units, persisted messages/turn and
  budget all verified. The reusable opt-in runner is
  `tests/contracts/SW-0017/live.mjs`; it is not part of CI. The key was passed
  only through the process environment and is not stored in the repository or
  logs; rotate it if it is not disposable.

## Decisions taken automatically

1. **Agent setup surface: host-side admin CLI (option A).** No unauthenticated
   HTTP admin endpoints. This keeps the current loopback single-owner boundary.
2. **SW-0029 and SW-0030 are archived, not merged.** They describe an older
   preview/status path and conflict with the real Host. The old paths remain on
   their branches for history.
3. **No push, no merge into `main`, no tags, no release.** Only local atomic
   commits are being made.
4. **Live provider use was explicitly authorized for one smoke.** The default
   test matrix and Docker smoke remain deterministic and synthetic; a real
   `deepseek-flash` call was made only through the opt-in SW-0017 live runner.
   The credential is not stored in the repository, database or logs.
5. **Docker runtime smoke passed** on the integration branch after Docker
   Desktop started: isolated Compose startup, Web page, roster, streamed
   text/source/usage, persisted conversation, settled budget, Host restart
   resume, paused/revoked fail-closed behavior and request-field rejection. The
   Docker smoke itself used only the synthetic provider.
6. **The read-only review findings were fixed in place** for the migration
   upgrade, turn lock ordering, post-lock history, empty-completion retention,
   stale-write guards, recovery scoping and demo status repair. The remaining
   P0 settlement/chat atomicity gap was not half-fixed; it still needs the
   reviewed draft/recovery or shared-transaction design.
7. **P0 default B applied at 03:00; Option A later implemented only on an
   unmerged branch.** No Telegram answer arrived by the 03:00 deadline, so the
   integration branch kept the design/risk documentation. During the extended
   shift, Option A (durable completion draft + startup recovery + Admin report)
   was implemented and gated on `feature/SW-0037-p0-atomicity` (HEAD `756e958`)
   without merging. Integration remains on documented B, and settlement/chat
   completion are still not one transaction; the residual settlement-to-draft
   window remains. A later explicit decision is required to merge it or choose a
   fully atomic design.

## Things you need to do or decide

1. **Docker Desktop**: currently not running after the host restart; start it
   and run `docker compose up -d --wait` if you want to use the local chat or
   rerun the SW-0032 smoke. The full isolated smoke and final HTTP UI chat
   already passed before the restart; no action is needed for the recorded
   evidence.
2. **Later, explicitly authorize or reject** pushing branches or merging into
   `main`. This has not been done.
3. **Decide the P0 settlement/chat atomicity path** before treating the chat
   MVP as complete. Option A is implemented and gated only on unmerged
   `feature/SW-0037-p0-atomicity`; merging it reduces but does not close the
   crash window between settlement commit and draft write. Full atomicity needs
   the reviewed Option B/C design (or an explicit acceptance of the residual
   risk). See `P0-ATOMICITY.md`.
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
7. **Network exposure**: the remote single-owner profile (decision B) is
   implemented (`94ba6da`) with a local access token, TLS and open health probe,
   but the running product was deliberately switched to plain HTTP/no-auth for
   your testing. Keep the token private and do not treat the test-mode stack or
   decision B as multi-user authentication; OIDC/roles remain unimplemented.
   Restore `certs/remote-profile.env` to re-enable token/TLS.
8. **Rotate the test API key after the live smoke if it is not disposable.**
   The key was supplied in chat and used only for the real `deepseek-flash`
   smoke through a process environment variable. It is not stored in the
   repository, test fixtures, logs or the database; no secret value is printed.
9. **Reasoning-model sizing**: `deepseek-flash` emits `reasoning_content`; the
   adapter streams only user-visible `content`. With the default
   `SEREINWHILE_MAX_OUTPUT_TOKENS=512`, a complex prompt can spend the cap on
   reasoning and yield a typed empty response. Raise the max-output setting and
   the Agent budget for real use, and review the provider's current limits.

## Backend risks found by review

These are the highest-priority correctness issues, not UI polish:

1. **Open P0 on integration: settlement and chat completion are not atomic.**
   A settlement can commit and the assistant message can then fail to persist,
   charging the user without a saved reply. The read-only `recovery` report can
   detect the resulting orphan, but it does not repair it; for an ambiguous
   commit cross-check the ledger rather than trusting the turn flag. Option A
   exists only on unmerged `feature/SW-0037-p0-atomicity` and still leaves a
   settlement-to-draft crash window (plus silent draft-save failure,
   startup-only recovery and conflict-draft retention). See `P0-ATOMICITY.md`.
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
6. **Library-level backend slices are implemented; some Host integration is
   still absent.** Outbox, scheduler, cognitive workers, memory, exploration,
   tools, tasks, world and profile now have deterministic cores; memory/chat/
   Dreaming have loopback Host wiring. Tasks, world and profile are durable
   adapters without Host HTTP endpoints, and Radar/Inbox still lack network and
   durable integration. No autonomous execution or tool invocation runs.

## Telegram bridge

- Bot: `@opencode_smazone_bot`
- `/start` has been received; `/status` and `/help` are available.
- The bridge daemon polls Telegram, handles inline buttons and text replies,
  and writes state outside the repository.
- The bridge support directory on this machine:
  `C:\Users\SmaZo\AppData\Local\Temp\opencode\sereinwhile-autopilot`
- The daemon was found stopped after the host restart and restarted manually
  (`py -3 bridge.py ensure` from the support directory) during final wrap-up;
  its status reports `daemon: true`. The shift watchdogs expired on 2026-12-13.
  Run the same `ensure` command if it stops again.
- If no answer arrives for a question, the agent uses the stated conservative
  default after the timeout and continues.

## Safety notes

- No bot token is stored in the repository.
- No private data, credential, or secret is written into product tables, logs,
  exports or Telegram messages.
- The SW-0032 demo database password and provider key are declared local,
  non-secret demo values. Do not reuse them for a real deployment.
