# TODO — Sereinwhile
Task status is tracked below. Status: Open / In Progress / Blocked / Review / Done. IDs never reused; update dependencies, acceptance evidence, review status and commit hash only after actual checks. Unplanned discoveries go to Backlog, not the current scope. Document package creation is not a software milestone.

## Open-source product completion program (SW-0053+, active)

Goal: turn the working local backend stack into a self-hostable open-source v0.1
product and then into the complete cognitive-agent platform described by the
product vision. UI is beUI-only, with the user-approved superellipse shape
system and a restrained, high-craft effects direction.

Execution protocol: sequential supervised rounds. At most one implementation
subagent edits at a time; the supervisor reviews the diff, runs the listed gates,
updates evidence/TODO/CHANGELOG, commits atomically, then dispatches a fresh
subagent for the next dependent round. No subagent commits, pushes, tags or
widens scope. Blocked rounds block their dependents.

- [x] **SW-0053 — Program plan and supervised-round rules.** TODO rounds added;
  AGENTS.md updated with sequential subagent supervision, beUI-only
  superellipse implementation rules and effects budget. Commit `a33aa70` is the
  last backend follow-up; planning docs follow this task.

### User interaction and initialization design (required across rounds)

The product must include a complete first-run experience, not only feature pages:

- **Fresh install / setup state**: a fresh volume with no owner setup enters a
  restricted setup mode (only setup/auth/diagnostics endpoints); existing volumes
  detect the existing owner/Agents and skip setup to login/workstation.
- **Bootstrap proof**: one-time setup code printed once to the Host console,
  single-use, expires after setup completes and is never reused/logged later.
- **Wizard sequence**: environment diagnostics (DB/provider route/secret presence
  only, never secret values) -> owner auth/session creation -> provider readiness
  check with explicit bounded test action -> create first Agent (default Lvy Ma
  persona or custom, explicit default budget/grant, all autonomy off) -> finish
  into the workstation. No marketing hero or fake demo success.
- **Login/session/logout**: owner login, safe return path, logout/change token,
  CSRF/origin protection, clear permission/expired-session states; dev no-auth
  test mode only behind an explicit env flag, never a default.
- **Product-wide interaction patterns**: every autonomous feature shows default
  off, budget, last run, pause/revoke; approval cards show exact scope; destructive
  actions confirm with typed consequences; empty/loading/error/offline/permission
  states are designed; keyboard/focus/IME/reduced-motion verified on desktop and
  mobile independently. Details of each screen are confirmed before UI rounds.
- **Visual language**: Digital Humanism moss/forest/warm/sage/gold workstation;
  approved superellipse buttons/containers/inputs; restrained luminous depth,
  spring/reveal motion and calm status signaling; no tacky neon/glass/particle
  effects.

Confirmed initialization decisions (2026-12-15):

- Provider address/model/key are configured only through host env/Admin CLI;
  the browser wizard never collects or stores provider keys. The wizard shows
  host-side configuration/readiness diagnostics and guides the exact next step.
- One-time setup code is printed once to the Host console; the wizard exchanges
  it to set an owner token/passphrase and establish an owner session. Local and
  remote workspaces require that session/token; remote requires TLS; an explicit
  dev/test no-auth mode may remain only through a clearly marked env flag and
  must never be the clean-install default. Dev stack behavior requested earlier
  is preserved via explicit dev configuration, not by weakening the product
  default.
- First Agent creation defaults to Lvy Ma persona with editable name/budget and
  explicit basic grant; the user can edit or skip it; all autonomy stays off.
- Provider not configured or failed readiness allows finishing local setup into
  a clear "provider pending" read-only workspace with guidance and no fake
  success; chat/model functions fail closed until configured.
- Existing workspace data is detected and preserved; setup skips first-Agent
  creation but still creates the owner credential.

Wizard UI implementation uses the Round 6/8 beUI + superellipse foundation;
Round 2 implements the backend setup/auth/diagnostics/admin-CLI contract and
packaging that the wizard consumes.

### Round 1 — Build truth (P0)

- [x] **SW-0054 — Reproducible clean build and baseline gates.**
  Fixed the beUI pin mismatch by tracking the already-reviewed 44-file vendor
  snapshot that matches the existing `registry-pins.json` (no hash changes, no
  unverified files), including it in the Docker context, and pinning its bytes
  with `.gitattributes`. `prepare.mjs`/`verify.mjs` verify the snapshot offline.
  `scripts/quality.mjs` now builds/formats all 31 backend projects. Evidence:
  `docker build --no-cache --target web` and `docker compose build --no-cache
  host` passed (`Verified 44 pinned files`); `node scripts/quality.mjs` passed
  (`[quality] all checks passed`); supervisor re-ran MobileWeb `prepare`/`verify`
  (44 files), `git diff --check`; vendor snapshot has 44 files. Commit pending
  supervisor commit `Refs: SW-0054`.

### Round 2 — Installable product (P0)

- [x] **SW-0055 — Owner onboarding backend, auth/session and production profile.**
  Implement the confirmed first-run contract: setup-state detection with
  existing-data preservation, one-time console setup code, owner credential
  hashing/session login/logout/me with cookie/CSRF/origin safety and
  decision-B token compatibility, explicit dev no-auth test mode separate from
  the clean-install default, provider-readiness diagnostics (no secret values,
  no paid test call), and safe first Agent creation/reuse through setup and the
  Admin CLI (`init`) with Lvy Ma default, editable budget and explicit basic
  grant, all autonomy off. Add production compose/profile/env/docs including
  loopback default, remote TLS/token guidance, backup/upgrade notes and a
  bilingual quickstart; preserve the running dev stack behavior via explicit
  dev configuration. Acceptance: fresh-volume onboarding backend contract works
  and is tested without live paid calls or real secrets; existing data is
  preserved; unauthenticated management/setup mutations fail closed.
  Status: Done (2026-12-15; supervisor verified quality and SW-0055 runner).
  Evidence: OwnerAuthSchema/owner credential/session store, setup/status +
  setup/complete + auth login/logout/me + setup/agent endpoints, Admin
  `init [--check]`, clean `compose.yaml` product default with explicit
  `compose.dev.yaml`, `.env.example`/bilingual README/API/schema docs and
  `tests/contracts/SW-0055` runner. Supervisor re-ran `node scripts/quality.mjs`
  (exit 0, all checks passed) and `node tests/contracts/SW-0055/runner.mjs`
  (all unit + disposable-PostgreSQL phases passed); subagent also ran SW-0017,
  SW-0036 and SW-0032 runners through `compose.dev.yaml`. Clean product-default
  Docker runtime, real TLS handshake, browser wizard UI (SW-0062) and live paid
  calls remain Not Run. Existing running dev stack and untracked `.env` were
  intentionally untouched; future dev-stack recreates use
  `docker compose -f compose.yaml -f compose.dev.yaml ...`.

### Round 3 — Durable lifecycle and reliability (P0)

- [x] **SW-0056 — Ordered migrations, retention and Option A reconciliation.**
  Replace startup `IF NOT EXISTS`-only schema application with a tracked,
  ordered migration path for new schemas (keeping existing data), add bounded
  retention/cleanup for events/outbox/inbox/radar/cognition, and add an operator
  reconciliation tool for Option A orphans/drafts (owner decision: stay on
  Option A; do not reopen B/C without new approval). Acceptance: upgrade from a
  pre-migration volume preserves data; cleanup is idempotent and bounded;
  reconciliation reports/repairs only approved cases.
  Status: Done (2026-12-15; supervisor verified quality and SW-0056 runner).
  Evidence: `Sereinwhile.Schema` tracked ordered catalog (EF history preserved,
  `sereinwhile.schema_migration` versions 1-11, adoption/backfill, fail-closed
  checksum/order/name); Admin `retention` dry-run/apply bounded batches with
  validated env/options and domain/unprocessed-outbox preservation; Admin
  `reconcile` dry-run/apply only for redundant Completed-turn drafts and stale
  Pending Settled turns (never mutates budget ledger, Option B/C closed);
  disposable-PostgreSQL `SW-0056` runner covers migration adoption/upgrade,
  retention bounds/idempotence/FK integrity, reconcile dry-run/apply/idempotence/
  owner isolation/schema tolerance. Schema/deployment/API/P0-ATOMICITY/CHANGELOG/
  USER_ATTENTION docs updated. Supervisor re-ran `node scripts/quality.mjs`
  (exit 0, 32 backend projects) and `node tests/contracts/SW-0056/runner.mjs`
  (all 12 phases passed); subagent also ran SW-0017, SW-0036, SW-0055 and
  isolated SW-0032 runners. Live/paid calls Not Run.

### Round 4 — Security and operations (P0)

- [x] **SW-0057 — Auth-consistent management, audit, limits and health.**
  Decide and implement the owner-authenticated management path needed by the
  product UI without adding unauthenticated HTTP admin routes; add structured
  audit records for tool/radar/watch/admin actions, per-route rate limits,
  dependency-aware health, outbox/inbox/cognition stats, and safe auth/TLS test
  coverage. Acceptance: management mutations require the approved auth mode;
  audit never stores secrets/prompts/reasoning; abuse limits and dependency
  failures are typed and tested.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0057 runner).
  Evidence: owner-authenticated `/api/management/agents*`, `/audit`, `/stats`
  under existing owner auth middleware; no unauthenticated admin route; dev
  no-auth keeps chat but management reads/mutations fail closed 403
  `ManagementRequiresOwnerAuth`. Create/config/lifecycle reuse ControlPlane
  semantics with route-matched model selectors, explicit user-interaction budget
  and basic grant, default Lvy Ma, autonomy off, idempotent command ids and
  version guards with typed errors. Migration `12:host-audit`
  (`sereinwhile.host_audit_event`) records management/first-Agent, tool
  execution (effective name/grant prefix/class/outcome; no args/results), Radar
  topic create/opt-in and auth setup/login/logout outcomes without
  secrets/tokens/prompts/reasoning; management mutations fail closed 503
  `AuditUnavailable` when audit storage is unavailable; owner-scoped bounded
  audit pagination/filter. Singleton injectable-clock per-route 60s rate limits
  with typed 429 + `Retry-After` (defaults chat 60, tool 30, management 60,
  Radar writes 60; `SEREINWHILE_RATE_LIMIT_*_PER_MINUTE`). `/api/health`
  unchanged; public `/api/readiness` DB/migration/provider/outbox/loop booleans
  with 503 degraded/unavailable and secret-free; owner `/api/management/stats`
  outbox/inbox/cognition/loops. SW-0057 unit + disposable-PostgreSQL runner
  (migration 12, unauth/dev denial, lifecycle/idempotency/version/model errors,
  tool/Radar/auth audit, audit pagination/owner scope/secret scan, audit
  failure fail-closed, readiness ready/degraded, stats, management 429) passed
  in working tree; `node scripts/quality.mjs`, SW-0056 (12 migrations), SW-0055,
  SW-0017, SW-0036 and SW-0032 (isolated Docker smoke, own resources only) also
  passed; supervisor re-ran `node scripts/quality.mjs` (exit 0) and
  `node tests/contracts/SW-0057/runner.mjs` (all phases passed).
  UI (SW-0062), full matrix (SW-0058), live paid calls, Docker volumes, `.env`/
  `certs/` and push/tag/release untouched.

### Round 5 — Automated confidence (P0)

- [x] **SW-0058 — Contract tests, CI and loop soaks.**
  Add deterministic contract tests/fixtures for the new Host endpoints and
  services (outbox→inbox projection, Radar feed source offline fixture, MCP
  execution/tool grants/approvals, file watcher, image/reasoning validation,
  cognition/motivation persistence, migrations), add them to quality/CI, and
  run bounded soaks/restart tests for background loops. Acceptance: new
  features are covered by reproducible automated checks; required gates are
  green with exact evidence recorded.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0058 runner).
  Evidence: added `tests/contracts/SW-0058` with offline `ContractChecks`
  (Radar HTTP RSS/Atom/JSON parsing, allowlist, redirect/size/XML-DTD/JSON/
  transport/timeout/cancellation failures; image/reasoning validation and
  provider serialization; Host config and MCP registry validation) and a
  disposable-PostgreSQL Host runner covering previously untested Host endpoints
  (profile/world/tasks/approvals/evolution/tool grants/MCP execution/Radar
  topics+discoveries/Inbox), outbox→inbox projection with malformed skip and
  read lifecycle, temp-directory filesystem world watcher
  create/modify/delete and prefix/extension filters, image-disabled branch,
  Host-restart session persistence with image+reasoning chat serialization, and
  bounded 1-second Dreaming/Cognitive loops with restart persistence/stopped
  checks (explicit timeouts; no multi-minute soak). Wired SW-0058 build/format/
  offline checks into `scripts/quality.mjs`, added aggregate
  `scripts/backend-contracts.mjs` (PG discovery + SW-0058/0057/0056/0055) and a
  CI step with explicit `--allow-missing-postgres` Not Run fallback; docs
  updated. Commands passed: `node scripts/quality.mjs` (`[quality] all checks
  passed`), `node scripts/backend-contracts.mjs` (PG_BIN discovered; SW-0058,
  SW-0057, SW-0056, SW-0055 all passed; 282.9s). Supervisor also re-ran
  `node scripts/quality.mjs` (exit 0) and `node tests/contracts/SW-0058/runner.mjs`
  (all offline checks + 10 Host phases passed). Not Run: hosted GitHub Actions
  execution, Docker/SW-0032 smoke, SW-0017/SW-0036 reruns, browser/UI matrix,
  native platforms, long multi-minute soaks, live/paid calls, release packaging.

### Round 6 — UI foundation (P0)

- [x] **SW-0060 — beUI and superellipse design foundation.**
  Re-verify https://beui.dev/llms.txt, registry index and every chosen official
  component doc/slug/variant/export/license/hash; record the reviewed snapshot.
  Implement the approved global superellipse token system (`corner-shape:
  squircle` under `@supports` with approved radius fallback) for buttons,
  containers/dialogs, inputs and surfaces through documented beUI theme/props/
  slots without editing component internals. Define desktop/mobile shells,
  light/dark token mapping, and the restrained effects/motion budget; capture
  desktop/mobile light/dark baseline screenshots and reduced-motion evidence.
  Acceptance: no custom visible controls or unapproved libraries; all
  superellipse uses pass component policy; visual baseline recorded.
  Status: Done (2026-12-15; supervisor verified quality, foundation check and
  real-Host browser matrix after raising default user-interaction budget to
  100,000 to cover Lvy Ma prompt reservations plus cancellation holds).
  Evidence: `config/design-tokens.json` approved-v1 (2026-12-15; semantic
  light/dark roles, 8 superellipse radius tokens, motion/easing, effect budget,
  20 contrast checks); `src/Sereinwhile.MobileWeb/style.css` theme mapping,
  `.shape-*` fallback + `@supports (corner-shape: squircle)`, focus/composer/
  shell/reveal/status-pulse/reduced-motion rules; `app/i18n.ts` +
  `locale.en.json`/`locale.zh-CN.json` auto browser detection + `?lang=`
  override; existing Base Button/Prompt Input and real/fixture chat shells use
  documented className props only (no vendor edits, no new controls; Prompt
  Input internal send/stop shape/32px gap recorded). Registry re-verified
  2026-12-15, Prompt Input docs updated 2026-12-14, upstream `tooltip.tsx`
  drift `7BF1F53F...` not adopted. `tests/spikes/SW-0060/check-foundation.mjs`
  passed; `tests/spikes/SW-0060/verify.py` 0 failures (11 screenshots incl.
  desktop/mobile light/dark, reduced-motion, zh-CN auto/query, focus, fallback
  shape); `tests/spikes/SW-0006/verify.py` 64 cases 0 failures (en-US context
  fix; refreshed 67 baseline screenshots); `node scripts/quality.mjs` passed;
  SW-0017 backend runner passed; unmodified SW-0017 browser runner not passed
  (host demo `BudgetDenied` after first sends; partial output reverted; no
  backend change). Native/real IME/screen-reader/zoom Not Run; details in
  `tests/spikes/SW-0060/README.md`.

### Round 7 — Chat product UI (P0)

- [x] **SW-0061 — Chat pro UX and image/effort controls.**
  Add UI for image attachment/preview and persisted image history (requires a
  bounded backend persistence/API slice if images must survive reload), model
  reasoning-effort selection from Host capabilities, conversation management,
  retry/regenerate where safe, citation rendering, long/empty/error/loading and
  keyboard/IME states. Acceptance: real rendered desktop/mobile light/dark
  checks, upload validation and budget/usage visibility; no private reasoning
  exposure.
  Status: Done (2026-12-15; supervisor re-ran quality, SW-0061 runner including
  new right-button drag guard check, and full browser matrix). Conversation
  rename/delete remains a follow-up UI item (existing create/list/select and
  retry flows work); no private reasoning is exposed.
  Evidence: SQL migration `13:chat-images` (`0004-chat-images.sql`, tracked
  after 12 without editing old migrations) adds `sereinwhile.chat_message_image`
  for bounded decoded user images with owner/Agent/conversation/message scope,
  ordinal/count/size/type checks and message cascade; ChatStore persists images
  atomically with the user turn, returns bounded metadata (`imageId`, `mediaType`,
  `byteLength`) in messages, binds idempotency payloads to ordered image content
  hashes, and preserves images across replay/conflict/draft recovery/restart.
  Owner-authenticated `GET /api/chat/capabilities` exposes image/effort limits
  and Host options without secrets; `POST /messages` accepts optional
  `reasoningEffort` bounded to `ModelReasoningEffort` + Host `AI_EFFORT`/
  `SEREINWHILE_EFFORT_OPTIONS` with pre-SSE 400 validation and Host default when
  omitted; owner/Agent-scoped image endpoint returns bytes with stored
  content-type, `nosniff` and `no-store`. Real desktop/mobile chat adds official
  Base Button image trigger + hidden native file input, removable previews with
  client bounds validation, persisted image history rendering with
  loading/error fallbacks, and official Dropdown Menu/Base Button effort
  selector populated from capabilities (hidden when disabled/empty), with en/
  zh-CN copy and a fixture image state. Added a global right-button drag guard
  (`app/rightDragGuard.ts`) that cancels page-level context menu/selection/
  native drag/auxclick while suppressing Edge/Chromium right-drag gesture side
  effects, exposes cleanup/test state, and uses approved CSS tokens only; browser-
  level/extension mouse gestures are documented as outside the web sandbox.
  Component docs rechecked and recorded;
  no vendor edits/custom visible controls/direct lucide import. Verified:
  `node scripts/quality.mjs`, `node scripts/backend-contracts.mjs`, SW-0017
  runner, SW-0058 offline/PG runner, new SW-0061 real-Host browser matrix
  (desktop/mobile light/dark, upload validation, effort selector keyboard/menu,
  reduced motion, safe area, narrow/keyboard overflow, zh-CN, image error
  fallback, Host-restart image persistence; 17 screenshots), SW-0006 fixture
  matrix, SW-0060 foundation/browser checks. Not Run: native WebView/MAUI, real
  OS file-picker/IME/keyboard, physical safe areas, screen reader/high-contrast/
  200% zoom, Docker UI smoke, live paid calls, release packaging. See
  `tests/contracts/SW-0061/README.md`, `USER_ATTENTION.md` and `CHANGELOG.md`.

### Round 8 — Control center UI (P0)

- [x] **SW-0062 — Setup wizard, login and control center UI.**
  The confirmed first-run wizard (setup code, owner credential/session,
  provider diagnostics with exact env/CLI guidance, default Lvy Ma first
  Agent editable/skippable) plus login/logout, Agent creation/configuration,
  pause/resume/revoke, budget visibility and capability grants under the
  approved owner-auth model; expose clear errors when the host route is not
  configured. Acceptance: a user can complete onboarding and pause/revoke flow
  in the UI; server-side secret handling is unchanged; desktop/mobile
  light/dark and accessibility screenshots recorded.
  Status: Done (2026-12-15; supervisor re-ran quality and all SW-0062 browser phases).
  Evidence: `app/AppRoot.tsx` bootstrap gate (`setup/status` + `auth/me`,
  dev-no-auth straight to chat, setup/login/owner routing, 401
  `UNAUTHORIZED_EVENT` -> login session-expired notice without chat flicker);
  `SetupWizard.tsx` setup code + 12-256 credential/confirm, secret-free
  provider booleans/provider/model + exact host env guidance, pending finish,
  editable/skippable default Lvy Ma first Agent (100000 budget, explicit
  model.completion grant, autonomy off), existing-workspace skip and no browser
  storage of code/credential; `LoginScreen.tsx` official Input + Base Button
  show/hide, typed credential/rate-limit feedback, logout; `ControlCenter.tsx`
  owner management list/detail, route-safe create (body only
  commandId/name/budgetLimitUnits; Host route default verified), model reset
  (commandId/expectedVersion only), expectedVersion+commandId pause/resume/
  revoke with confirmation/idempotent retry, budget/grants/audit/stats,
  provider-pending disabled create/chat and dev-no-auth 403 fail-closed;
  official beUI Input + Card added with 7 new pinned registry files (51 total;
  existing 44 pins/vendor unchanged; multi-registry `prepare.mjs`, documented
  provenance, no new icon exception), en/zh-CN browser-detected copy,
  superellipse/focus/reduced-motion/safe-area/right-drag checks. E2E
  `tests/contracts/SW-0062` runner passed pending/ready/skip/existing/
  dev-no-auth phases with 34 screenshots. Subagent ran
  `node scripts/quality.mjs` (passed), `node scripts/backend-contracts.mjs`
  (SW-0058/0057/0056/0055 passed), `node tests/contracts/SW-0061/runner.mjs`
  (passed), `node tests/contracts/SW-0017/browser.mjs` (40 matrix + resume
  passed), `node tests/contracts/SW-0062/runner.mjs` (all phases passed). No
  backend change was needed: management create/model already default omitted
  route fields to `HostConfiguration.Route` with explicit mismatch rejection.
  Existing SW-0017/SW-0061 screenshot baselines restored unchanged after runs.
  Not Run: native MAUI/WebView, real OS keyboard/IME, physical safe-area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  calls, release packaging. Supervisor attention: review new vendor/pin files,
  AppRoot/session-expiry routing, control-center mutation behavior, docs and
  screenshots; commit atomically with `Refs: SW-0062` after re-running gates.

### Round 9 — Memory, profile and cognition UI (P1)

- [x] **SW-0063 — Memory, persona/profile, cognition/motivation views.**
  Owner UI for remember/recall/exclude/delete facts, persona/style-only
  replacement and profile facts, cognition status/committed action and
  read-only background loop on/off states (per-Agent opt-in controls remain
  SW-0070). Acceptance: permission boundaries are visible; all mutations use
  owner-scoped endpoints; desktop/mobile states and accessibility checks
  recorded.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0063 main+loops phases).
  Evidence: desktop sidebar + independent mobile
  bottom nav extended to Memory/Profile/Cognition with shared Agent selector
  shell (`OwnerScopedShell`, `MemoryView`, `ProfileView`, `CognitionView`);
  Memory recall/filter/remember/conflict/confirm exclude-until-supersede-delete
  with refresh and typed loading/empty/error/offline/long-content states;
  Profile style-only persona summary/edit preserving personaId/granted
  requested permissions, active-grant/permission boundary copy, profile facts
  list/edit via new bounded `GET /api/agents/{agentId}/profile/facts` reusing
  `PostgresProfileStore.ListFactsAsync` + `HostAgentGuard` and existing
  `PUT .../profile/facts/{key}`; Cognition status/committed action + read-only
  loop on/off/interval from management stats with default-off Host-controlled
  copy and no autonomy toggles/endpoints; en/zh-CN parity keys, superellipse
  components (no vendor/pin/exception changes), focus/alert/status a11y,
  reduced motion, safe-area and 320/390 mobile checks. Private subagent runs:
  `node tests/contracts/SW-0063/runner.mjs` (main + loops-on phases passed, 27
  screenshots); `node scripts/quality.mjs` passed (`[quality] all checks
  passed`, 51 pinned files, 24 locale sections); `node
  tests/contracts/SW-0058/runner.mjs` passed including updated profile facts
  list/scope assertions; `node tests/contracts/SW-0062/runner.mjs` passed all
  phases after mobile nav count 6 update with 21 owner-shell screenshots
  intentionally refreshed; `node tests/contracts/SW-0017/browser.mjs` passed
  (screenshots restored); `node tests/contracts/SW-0061/runner.mjs` passed on
  rerun (first run hit pre-existing flaky effort-keyboard timeout; screenshots
  restored); SW-0060/SW-0006 fixture browser checks passed (screenshots
  restored). Supervisor attention: re-run gates listed in
  `tests/contracts/SW-0063/README.md`, review new endpoint/docs/screenshots,
  intentional SW-0062 nav baseline updates and commit atomically with `Refs:
  SW-0063`.

### Round 10 — Tasks, tools and inbox UI (P0)

- [x] **SW-0064 — Tasks/approvals, tool grants, MCP/skills, Inbox.**
  Task plan/checkpoint/approval cards, tool grant issue/revoke, MCP tool
  catalog and reviewed skills read-only catalog, tool execution with approval
  and result display, durable Inbox list/read lifecycle. Acceptance: approval
  and grant flows work end-to-end in the UI with no unaudited side effects;
  approval cards show exact scope; desktop/mobile light/dark tested.
  Status: Done (2026-12-15; supervisor re-ran quality and both SW-0064 phases).
  Evidence: `ITaskStore`/`PostgresTaskStore`/`InMemoryTaskStore` bounded
  owner/Agent-scoped list plus `DurableTaskService.ListAsync`/`GetRecordAsync`;
  new `GET /api/agents/{agentId}/tasks` (`TaskListDto`, limit 50 newest first)
  and enriched `GET .../tasks/{taskId}` (`TaskDetailDto`: plan/steps/deadline/
  maxCheckpoints/approvals/version/expired; existing snapshot fields preserved;
  no schema migration). `TasksView` plan validation/create/start/cancel
  confirmation/sequential checkpoint, exact-scope approval cards with
  Approve/Reject/Revoke confirmations + consequences, stale-state conflict,
  expired state and explicit preflight/confirmation tool execution showing
  content/`isError` without console result/secret logging; `ToolsView` read-only
  MCP catalog, reviewed-skill metadata/body viewer, tool grant list/issue/revoke
  with catalog-only tools, relative prefix/class/expiry validation and explicit
  empty/disabled states; `InboxView` durable list fields/receipt and Mark read
  without focus theft; shared `OwnerScopedShell` Agent selector and desktop nav
  extended with Tasks/Tools/Inbox while mobile bottom nav keeps six >=44px
  targets plus official Dropdown Menu overflow menu in all owner mobile
  headers; en/zh-CN parity, superellipse/focus/reduced-motion/safe-area/320–390
  layouts, no vendor/pin/exception change (51 pins unchanged). New
  `tests/contracts/SW-0064` runner passes `main` + `empty` phases with disposable
  PostgreSQL, loopback synthetic provider, local mock MCP stdio server and
  reviewed-skill fixture (37 tracked screenshots, no DEBUG captures);
  `node scripts/quality.mjs`, SW-0058 (with updated task list/detail assertions),
  SW-0057, SW-0062 (intentional nav screenshot refreshes; login baseline
  restored), SW-0063 (intentional nav screenshot refreshes), SW-0061 (pass on
  rerun after documented flaky effort-keyboard timeout; screenshots restored),
  SW-0017 browser (pass on rerun after two nondeterministic timing timeouts;
  screenshots restored) passed in working tree. API_CONTRACT/DATABASE_SCHEMA/
  WEB_CLIENT/CHANGELOG/USER_ATTENTION/registry usedBy/tests README updated.
  Not Run: native shells/real OS IME-keyboard/physical safe areas/screen reader/
  high-contrast/200% zoom, Docker UI smoke, live/paid calls, release packaging,
  SW-0065/0070+ scopes. Supervisor attention: review new bounded task
  list/detail endpoints, new views/nav overflow, SW-0062/0063 nav screenshot
  baselines and commit atomically with `Refs: SW-0064`.

### Round 11 — Knowledge and evolution UI (P1)

- [x] **SW-0065 — Radar topics/discoveries, World/Living Projects, Evolution/Lab.**
  Topic opt-in/budget/expiry controls, discovery list and evidence links, World
  claims/recall/delete, Evolution proposal/experiment review screens and Lab
  metrics display. Acceptance: opt-in/pause/budget controls are explicit;
  conflict/empty/loading/error states covered.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0065 runner).
  Evidence: `PostgresEvolutionStore` bounded owner/Agent
  `ListProposalsAsync`/`ListExperimentsAsync` (1–100, newest first) with new
  `GET /api/agents/{agentId}/evolution/proposals` and `/experiments` (default
  limit 50, typed 400 out-of-range); `PostgresWorldStore.ListProjectsAsync` +
  new bounded `GET /api/agents/{agentId}/world/projects` distinct project list;
  existing Radar/World/Evolution routes and DB schema preserved (no migration).
  New `RadarView` (topic create validation, source-class hint, budget/deadline/
  confidence/expiry, explicit opt-in default off/toggle with consequences,
  expired state, per-topic discovery fields and safe HTTPS links without auto
  fetch), `WorldView` (project list/input, recall filters/subject/predicate/at,
  claim fields, bounded remember form, conflict/duplicate presentation,
  Get/Supersede/Delete confirmations/consequences, long-value wrapping) and
  `EvolutionView` (proposal kind/title/rationale/64-hex hash + browser SHA-256
  helper, list/detail, review approve/reject/revoke confirmations with owner
  reviewer, experiment start/list/detail/complete/abort, typed conflicts,
  explicit no-auto-apply/install copy); desktop sidebar + mobile overflow menu
  add Radar/World model/Evolution while keeping six 44px bottom-nav targets;
  en/zh-CN parity, superellipse/focus/reduced-motion/safe-area checks, no
  vendor/pin/exception changes (51 pins unchanged); `tests/contracts/SW-0065`
  real-Host/disposable-PostgreSQL/synthetic-provider browser E2E passed `main`
  phase (31 tracked screenshots, no DEBUG captures); SW-0058 updated with world
  projects/evolution list assertions and passed; SW-0062/SW-0063/SW-0064 passed
  with intentional owner-shell nav screenshot refreshes; SW-0061 passed with
  screenshots restored; SW-0017 browser passed on rerun after documented resume
  timing flake with screenshots restored; `node scripts/quality.mjs` passed
  (`[quality] all checks passed`, 51 pinned files, 30 locale sections).
  Not Run: native shells/real OS IME-keyboard/physical safe areas/screen
  reader/high-contrast/200% zoom, Docker UI smoke, live/paid calls, release
  packaging, SW-0070+ scopes. Supervisor attention: review new bounded list
  endpoints, views/nav overflow, SW-0058 assertions, SW-0062/0063/0064 nav
  screenshot baselines and commit atomically with `Refs: SW-0065`.

### Round 12 — Real autonomy core (P0/P1)

- [x] **SW-0070 — Per-Agent autonomy settings and model-driven cognition cycle.**
  Add durable per-Agent autonomy settings (default all false) with an owner-
  authenticated API and Cognition UI controls; require explicit opt-in for all
  existing and new loops in addition to Host opt-in env and Agent Available
  status. Turn the deterministic cognitive cycle into an opt-in model-driven
  cycle using the existing budget/grant/ledger execution boundary, strict typed
  proposals/validation, bounded output/deadline/rate, durable motivation
  snapshots and pending reflections, restart persistence and audit. Acceptance:
  default off, deterministic/synthetic-model tests, paused/revoked/budget-denied
  fail closed, no private reasoning or prompt/response secrets in logs.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0070 runner, then
  applied user-requested component/background contrast fix EX-0070-CONTRAST-001).
  Evidence: migrations `14:autonomy-settings` and `15:cognitive-motivation`
  (`0005-autonomy-settings.sql`, `0006-cognitive-motivation.sql`) add durable
  per-Agent flags (all false, version/timestamps) and durable motivation
  drives/version/updatedAt/pending_reflections; owner-authenticated
  `GET/PUT /api/agents/{agentId}/autonomy` with dev-no-auth 403 fail-closed,
  optimistic `expectedVersion`, required `management/autonomy.update` audit and
  ModelCognition provider/grant/budget prerequisites (`ProviderNotReady`,
  `ModelGrantMissing`, `BudgetAllocationMissing`); all existing loops require
  Host env + per-Agent flag + Available; `HostModelCognitionRunner` uses the
  existing `ModelExecutionService` grant/budget/ledger boundary with bounded
  strict-JSON proposals (256 tokens, bounded deadline, stable per-cycle key,
  malformed/unsupported actions -> Rest), motivation evaluation, single kernel
  commit, verified satisfaction only after commit, durable pending state and
  safe logs/audit; CognitionView adds five official vendored Switch controls
  (no vendor/pin changes; 51 pins unchanged), default-off/prerequisite/
  paused/revoked/conflict/loading/provider-pending states, en/zh-CN parity and
  desktop/mobile light/dark/reduced-motion screenshots; new
  `tests/contracts/SW-0070` disposable-PostgreSQL/synthetic-provider real-Host +
  browser runner passed all phases (16 screenshots); SW-0058 (incl. strict
  parser checks and explicit loop/watcher opt-in), SW-0063 (updated assertions
  and refreshed screenshots), SW-0056/SW-0057 (15 migration rows), SW-0062
  passed; `node scripts/quality.mjs` passed; upgrade note documented (existing
  env-enabled loops stop until per-Agent opt-in). Not Run: native shells/real
  OS IME-keyboard/physical safe areas/screen reader/high-contrast/200% zoom,
  Docker/SW-0032 (updated runner opt-in not executed here), live/paid calls,
  SW-0075 tool-calling/memory extraction, SW-0071/72+. Details in
  `tests/contracts/SW-0070/README.md`. Supervisor follow-up for the user's
  contrast feedback: stronger light card/background separation, stronger
  border/card elevation tokens, solid `switchOff`/`switchOn` tokens with
  >=3:1 non-text contrast (24 contrast checks), scoped user-approved exception
  `EX-0070-CONTRAST-001` applying only track colors/inset boundary on rendered
  `role=switch` without vendor edits; SW-0070 screenshots refreshed and quality
  re-passed.
- [x] **SW-0075 — Model tool-calling loop and reviewed memory extraction.**
  Add an opt-in model tool-call loop with structured preflight authorization
  (active grant/approval, task ownership, scope, no automatic external action
  without approved policy), and reviewed automatic memory extraction from chat
  with user review/disable/delete controls and provenance. Acceptance: default
  off, mock model/tool tests deterministic, paused/revoked/revoked-grant fail
  closed, no unaudited side effects, no private reasoning logged.
  Status: Done (2026-12-15; supervisor re-ran quality, SW-0075 runner and
  SW-0070 runner). Evidence: migration `16:tool-memory-autonomy`
  (`0007-tool-memory.sql`) extends `agent_autonomy_setting` with default-false
  `tool_calling`/`memory_extraction` and adds `tool_call_run`,
  `memory_extraction_cycle`, `memory_extraction_candidate`; owner-authenticated
  autonomy API/UI expose seven flags with `ModelCognitionRequired` and model
  provider/grant/budget prerequisites; owner-triggered idempotent
  `POST .../tasks/{taskId}/tool-runs` + `GET .../tool-runs/{runId}` require
  Host `SEREINWHILE_TOOL_CALLING=1`, per-Agent flags, Available, owned running
  task and model prerequisites; bounded strict JSON proposals through
  `ModelExecutionService` allow only allowlisted/actively granted/scoped
  ReadOnly execution, while Mutating/External create exact-scope approvals and
  stop `AwaitingApproval` (execution only after owner approval through existing
  tool endpoint); Host `SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS` +
  per-Agent flag loop extracts strict bounded candidates into Pending rows with
  provenance (never auto-committed), owner review list/accept-via-memory-path/
  reject/delete routes and MemoryView panel with disable via autonomy switch;
  paused/revoked/grant-revoked/budget/malformed/task-mismatch fail closed with
  typed errors/audit and no private reasoning/secrets logged. Verified in
  working tree: `node scripts/quality.mjs`, `node
  tests/contracts/SW-0075/runner.mjs` (all backend + UI phases, 22 screenshots),
  SW-0056, SW-0057, SW-0058, SW-0070 and SW-0063 runners (updated migration
  counts and intentional Cognition/Memory screenshot baselines); docs/API/
  schema/client/changelog/USER_ATTENTION updated. Not Run: native shells/real OS
  keyboard-IME/physical safe areas/screen reader/high-contrast/200% zoom,
  Docker/SW-0032, SW-0062/0064/0065/SW-0017 browser reruns, live/paid calls,
  release packaging, SW-0071+ scopes. Details in
  `tests/contracts/SW-0075/README.md`.

### Round 13 — Plugins and studios (P1)

- [x] **SW-0071 — Plugin lifecycle, Mind/Prompt Studio, Skill Studio/Lab evaluator.**
  Owner-authenticated plugin install/enable/disable/revoke APIs and sandbox/
  manifest review; durable Mind/Journal/Prompt Studio with prompt review/
  activation into Host prompts; Skill Studio and Lab deterministic evaluator
  with no auto-apply. Acceptance: no plugin code loads without reviewed
  manifest/policy; prompt activation is versioned/rollbackable; tests cover
  denial paths.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0071 runner).
  Evidence: migration `17:plugins-studios` (`0008-studios-plugins.sql`) adds
  owner-scoped `plugin_record` and owner/Agent `mind_snapshot`,
  `mind_journal_entry`, `prompt_version`, `skill_record`, `lab_evaluation_run`;
  owner-authenticated management endpoints (dev no-auth 403 fail-closed, rate
  limit, required fail-closed audit) cover metadata-only plugin manifest
  register/quarantine/review/rejected/enable/disable/revoke with strict schema/
  path/executable validation, terminal revoke, new-version path and explicit
  no-code-execution DTOs; durable Mind/Journal filters/cursor; Prompt Studio
  reviewed template list, safe bounded versions, review, activation into
  `HostChatSystemPromptSource` as bounded lower-priority supplemental chat block,
  diff and rollback-as-new-active-version; Skill Studio text-only lifecycle with
  denial paths; deterministic Lab evaluator over Prompt/Skill/Proposal/Inline
  with six local checks, hashes/checks persistence, repeatable result hash and no
  auto-apply; new owner Mind/Journal, Prompt Studio, Skill Studio/Lab and Plugins
  views reuse 51 pinned beUI components unchanged, desktop sidebar + mobile
  overflow updated (six bottom-nav targets preserved), confirmations and en/
  zh-CN/light/dark/reduced-motion/320/390/error states verified. Tests:
  `node tests/contracts/SW-0071/runner.mjs` (with `PG_BIN`; all backend + UI
  phases, 36 screenshots), `node scripts/quality.mjs`, SW-0056/0057 runners
  passed with 17-migration catalog, SW-0017 and SW-0075 runners passed (15
  SW-0075 desktop screenshots refreshed for intentional sidebar nav changes) and
  SW-0022 MindChecks passed; see `tests/contracts/SW-0071/README.md` for exact
  rerun results and Not Run items.

### Round 14 — Communication, exploration and workspace depth (P1)

- [x] **SW-0072 — Proactive channels/policy, richer Radar, workspace operations.**
  Wire CommunicationPolicy evaluation (quiet hours, daily limits, value
  threshold, deferral) and at least one explicit local notification channel;
  add richer reviewed Radar sources/search and per-topic controls; add
  Workspace read/write/execute authorization-backed operations with real path
  rechecks and audit (Device Runtime boundary kept separate). Acceptance:
  background behavior opt-in/budgeted/pausable; workspace escapes denied and
  tested.
  Status: Done (2026-12-15; supervisor re-ran quality and SW-0072 runner including browser phase).
  Evidence: migration `18:communication-workspace-radar`
  (`0009-communication-workspace-radar.sql`) adds durable `communication_policy`,
  `communication_evaluation`, `communication_receipt`, local-only
  `local_notification`, owner `workspace_root`/owner-Agent `workspace_grant`,
  Radar `allowed_source_ids`/`search_terms`/`version` and `communication`/
  `workspace` audit categories; old migrations untouched; SW-0056/SW-0057
  catalog counts updated to 18. Communication policy/evaluate/notifications/
  receipts/evaluations endpoints use owner management auth (401/dev-no-auth 403
  fail-closed), optimistic versioning, timezone/quiet-hour/limit/value/channel/
  muted validation, required audit fail-closed and deterministic evaluation
  (cross-midnight/timezone quiet hours, daily limit, minimum interval, value,
  muted, expired, duplicate, default-off, paused/revoked, unauthorized-channel
  no-delivery; explicit local-inbox channel records notification + receipt only
  in-app; no OS popup/network/background loop). Radar reviewed source catalog,
  source-id/search-term selection, versioned update/opt-in, explicit loopback
  HTTP test opt-in, loopback fixture/allowlist/host filtering and autonomy/
  opt-in/paused/env gating. Workspace root/grant CRUD + real filesystem
  read/write/list/stat (UTF-8 64 KiB, atomic write with expected SHA-256,
  symlink/junction/reparse/secret/traversal/absolute/control/out-of-prefix/
  expired/revoked/state/wrong-Agent fail-closed with no side effects) and
  authorization-backed allowlisted command Execute (no shell, minimal env,
  cwd/prefix/link rechecks, timeout/output caps, `WorkspaceExecutionUnavailable`
  when no host catalog); every operation audited fail-closed. UI extends Inbox
  policy/local notifications, Radar source/search/edit controls and adds
  Workspace view to desktop sidebar/mobile overflow with shared Agent selector,
  confirmations/states, en/zh-CN parity, 51 pins unchanged. Verified in working
  tree: `node scripts/quality.mjs` (all checks passed, 51 pins, 37 locale
  sections), `node tests/contracts/SW-0072/runner.mjs` with `PG_BIN` (C# checks,
  backend/restart/secret-scan + Playwright using system Chrome fallback, 19
  tracked screenshots), SW-0056, SW-0057, SW-0058, SW-0017 and SW-0014-postgres
  runners passed. Not Run: existing owner-shell browser suites SW-0062/0063/
  0064/0065/0070/0071/0075/SW-0017 browser/SW-0061 (Python Playwright browser
  binary absent here; intentional sidebar/mobile-overflow nav screenshot
  baselines may need refresh when rerun), native shells/real OS keyboard-IME/
  physical safe areas/screen reader/high-contrast/200% zoom (SW-0073),
  Docker/SW-0032, live/paid calls, release packaging (SW-0074).
  Supervisor attention: review migration 18/API/UI diff, SW-0072 runner +
  screenshots, and whether to refresh nav-affected screenshot baselines for
  existing browser suites.

### Round 15 — Native, accessibility and release polish (P1/P2)

- [x] **SW-0073 — Desktop/mobile native shells, accessibility, i18n, performance.**
  Native MAUI/WebView packaging and validation where in scope, real OS
  IME/keyboard/safe-area/touch checks, screen reader/high-contrast/200% zoom,
  zh-CN/English locale resources, performance/soak budgets. Acceptance:
  untested platforms explicitly reported; accessibility and localization checks
  recorded; no release claim for untested platforms.
  Status: Done for the web-first v0.1 scope (2026-12-15; supervisor re-ran quality and SW-0073 runner). Native shells and real-device checks remain explicitly Not Implemented / Not Run per the recorded scope decision.
  Scope decision: production native MAUI/WebView shells (Windows/macOS/Android/
  iOS) are not implemented in this v0.1 web-first slice; the only supported and
  validated v0.1 UI surface is the Host-served Web browser. Native shells,
  native bridge/PlatformAdapter, real OS keyboard/IME, physical safe areas/
  rotation/touch devices, real screen readers, OS high-contrast and native
  200% zoom are explicitly **Not Implemented / Not Run**; no release claim is
  made for untested platforms (recorded in `docs/platform/PLATFORM_MATRIX.md`,
  `NATIVE_BRIDGE.md`, `docs/13-ui-ux.md`, `VISUAL_TESTING.md`,
  `USER_ATTENTION.md`).
  Evidence (uncommitted): Web a11y fixes (`main`/`h1` boot states, `aria-busy`,
  accessible confirmation focus + Escape via `app/useConfirmationKeys.ts` on
  Control center/Workspace/Communication/Memory/World/Evolution/Tools/Tasks/
  Plugins/Prompts/Skills, 44px mobile nav/app actions, 767px media-query layout
  switch for zoom/reflow, `@media (forced-colors: active)` global token CSS,
  reduced-motion verified); locale completeness hardening (`config/locales.json`,
  strict duplicate-key/empty/placeholder/key parity + 1483 static `locale.*`
  references in `tests/spikes/SW-0060/check-foundation.mjs`, fixed untranslated
  Plugins runtime/codeLoaded/confirm names, Prompt/Skill version prefix,
  Workspace state/operation/kind/boolean labels, en/zh-CN + `?lang` + `html lang`);
  `config/performance-budgets.json` asset/browser/soak ceilings checked against
  built dist (js 1,162,840 raw / 303,108 gzip B; css 47,258/10,030 B; total
  1,210,636 B) and new `tests/contracts/SW-0073/` real-Host/disposable-PostgreSQL/
  synthetic-provider/Playwright runner (11 bounded screenshots; observed
  initial load ~96 ms, 7 initial API requests, 125 initial/275 peak DOM nodes,
  max 3 API requests per view switch, DOM/listener/interval growth 0 in final
  run, API soak 30 iterations/120 requests p95 344 ms max 396 ms, stable
  `profile_fact` row count 1; browser-language/`?lang`/`html lang`, landmarks/
  accessible names/aria snapshot/live errors, keyboard focus, confirm Escape,
  reduced motion, forced-colors emulation, 200%/320px reflow, 44px targets,
  localized Workspace labels). Commands run: `node scripts/quality.mjs`
  (passed: 51 pinned files, 37 locale sections/2011 leaf keys, 24 contrast
  checks), `node tests/contracts/SW-0073/runner.mjs` with PG_BIN (passed all
  phases), `node tests/contracts/SW-0072/runner.mjs` (passed all phases;
  refreshed 19 SW-0072 screenshot baselines), `node tests/contracts/SW-0017/runner.mjs`
  (passed), `node tests/contracts/SW-0017/browser.mjs` (passed on rerun after
  documented resume timing flake; refreshed 45 SW-0017 screenshot baselines),
  `py -3 tests/spikes/SW-0060/verify.py` (passed 0 failures after aligning
  stale SW-0060 expected tokens to approved-v1 #F1F3EB/#6F8C61/#65776B/#78897C;
  refreshed SW-0060 baseline screenshots) and `py -3 tests/spikes/SW-0006/verify.py`
  (64 fixture cases, 0 failures; refreshed 67 stale SW-0006 fixture baselines).
  Component policy: 51 pinned beUI files unchanged, no vendor edits/new
  components/direct lucide imports/exception changes; skip-to-main omitted
  (no official Skip Link component; custom visible link blocked by policy);
  Prompt Input internal 32px send/stop and Switch 28px track height recorded as
  unchanged component gaps. Not Run: native shells/bridges, real OS IME/
  keyboard/screen reader/OS high contrast/native 200% zoom/physical touch/safe
  area/rotation, Firefox/WebKit, Docker/SW-0032, live/paid calls, real multi-hour
  soak, SW-0074 release packaging/baseline refresh of other browser suites.
  Supervisor attention: review web-first scope/reporting docs, new runner +
  screenshots, refreshed SW-0017/SW-0072 baselines (SW-0074 will refresh all
  remaining baselines), locale/budget configs and commit atomically with
  `Refs: SW-0073`.

### Round 16 — Open-source release readiness (P0 final)

- [x] **SW-0074 — Public release candidate.**
  Synchronize README/quickstart (bilingual), API_CONTRACT, DATABASE_SCHEMA,
  USER_ATTENTION, CHANGELOG, SECURITY/CONTRIBUTING/issue templates, licensing/
  notice alignment (owner has confirmed vivo Sans and Lvy Ma avatar availability;
  update repo records rather than re-asking); run full gates/browser matrix/
  soaks; produce versioned container image/release notes. Acceptance: clean
  checkout builds and passes documented gates; release tag/push/publish happens
  only after explicit user authorization for those actions.
  Status: Done for local release-candidate preparation (2026-12-15; committed
  locally as `9d3f421`, supervisor re-ran quality/release-check and verified a
  clean detached worktree build/gates after npm ci). Docker daemon was
  unavailable so local image build/image ID and SW-0032 Docker runtime smoke
  remain Not Run; no Git tag, push, image publish or public release performed —
  all pending explicit owner authorization.
  Evidence: `VERSION` = `0.1.0-rc.1`; Dockerfile `ARG VERSION` default
  `0.1.0-rc.1` plus OCI title/description/version/Apache-2.0 labels; compose
  Host image default `sereinwhile-host:0.1.0-rc.1` with `VERSION` build arg and
  documented local `docker build`; `.dockerignore` hardened (`.env.*`, `certs`);
  bilingual README/quickstart rewritten for the web-first v0.1 release candidate
  (design-spec v0.3.0 kept distinct; clean owner-auth install, one-time setup
  code, explicit dev no-auth warning, host-only `AI_*`/`SEREINWHILE_*`, isolated
  Web-only supported surface, additive migrations 1–18 + autonomy opt-in note,
  upgrade/backup notes, links to docs/license/notice); `docs/releases/v0.1.0-rc.1.md`
  release notes with scope, highlights, breaking/upgrade notes, install/run,
  configuration/security, verification evidence, limitations/risks, license and
  pending-owner-authorization statement; CHANGELOG consolidated into
  `## 0.1.0-rc.1 — 2026-12-15` (no Unreleased placeholder; duplicate SW-0070
  line removed); SECURITY/CONTRIBUTING rewritten for v0.1.0-rc.1 without
  inventing contacts; `.github/ISSUE_TEMPLATE/{bug_report,feature_request}.md`,
  `config.yml` and `.github/PULL_REQUEST_TEMPLATE.md` added with
  secrets/private-data/private-security-reporting warnings; GIT_CONVENTIONS
  updated; NOTICE/ASSET_LICENSES/DESIGN/TYPOGRAPHY/profiles-lvy-ma/DECISIONS/
  README aligned with 2026-12-15 owner confirmations (vivo Sans family reference
  only, no binary; user-provided avatar copyright remains owner/user as
  provided; Source Han OFL notes unchanged; LICENSE copyright line added without
  altering Apache-2.0 terms); API_CONTRACT/DATABASE_SCHEMA (migration catalog
  count 1–18 and SW-0072 route rows)/WEB_CLIENT/ARCHITECTURE/ROADMAP/VALIDATION/
  USER_ATTENTION synced; new deterministic
  `tests/contracts/SW-0074/release-check.mjs` + README (32 checks).
  Verification (2026-12-15, Windows; Node 24.13.0; .NET SDK 11.0.101 targeting
  net10.0; Python 3.14.5 + Playwright; PG_BIN=`C:\Program Files\PostgreSQL\18\bin`;
  Docker Compose v5.5.0): `node scripts/quality.mjs` passed (`[quality] all
  checks passed`; 51 pins, 37 locale sections/2011 leaf keys, 24 contrast
  checks, 6 asset budgets JS 1,162,840/303,108 B, CSS 47,258/10,030 B, total
  1,210,636 B); `node scripts/backend-contracts.mjs` passed SW-0058/0057/0056/
  0055 (291.1s); `node tests/contracts/SW-0032/runner.mjs` passed non-Docker
  bind/Compose checks, Docker runtime smoke NOT RUN (daemon unavailable) and
  `docker compose config` (default + dev) passed with image/version/read-only
  markers; `py -3 tests/spikes/SW-0060/verify.py` passed 0 failures (11
  screenshots) and `py -3 tests/spikes/SW-0006/verify.py` passed 64 cases 0
  failures (67 screenshots); `SW-0017/browser.mjs` passed on attempt 3 (40
  matrix cases + interaction 0 failures, request boundary, resume after Host
  restart; 45 screenshots verified/refreshed, 8 changed; attempt 1 matrix
  600s timeout, attempt 2 known resume timing failure); `SW-0061` passed on
  attempt 3 (matrix 0 failures, 5 high-effort image requests, persisted image
  history after restart; 17 screenshots; earlier attempts hit timing-sensitive
  effort-menu/focus and attachment-validation flakes; no app code change);
  `SW-0062` passed all phases (34 screenshots), `SW-0063` main+loops (27),
  `SW-0064` main+empty (37), `SW-0065` passed on attempt 3 after updating two
  stale verify assertions in `tests/contracts/SW-0065/verify.py` to SW-0072's
  rich Radar payload (`allowedSourceIds`/`searchTerms`, `expectedVersion` on
  opt-in/pause; attempts 1–2 failed those assertions; 31 screenshots),
  `SW-0070` (16), `SW-0071` (36), `SW-0072` (19 screenshots/15 changed),
  `SW-0073` (11 screenshots/10 changed; API soak 30 iterations/120 requests p95
  572.4 ms max 690.0 ms, profile_fact rows 1; initial load 241.3 ms, 7 API
  requests, 125 initial/275 peak DOM, 0 growth), `SW-0075` (22);
  `node tests/contracts/SW-0074/release-check.mjs` passed 32 checks;
  `git diff --check` clean (LF→CRLF advisories only); no tracked or untracked
  DEBUG captures/`__pycache__`/`.pyc`/`bin`/`obj`/`.env`/certs artifacts.
  Not Run: Docker local image build/image ID/size and SW-0032 Docker runtime
  smoke (Docker daemon unavailable: npipe missing), native MAUI/WebView shells
  and real OS keyboard/IME/screen-reader/high-contrast/native zoom/physical
  device checks, Firefox/WebKit/Safari, live/paid provider calls, real
  multi-hour soak. Supervisor verification (2026-12-15): re-ran
  `node scripts/quality.mjs` and `node tests/contracts/SW-0074/release-check.mjs`
  (32 checks passed) at commit `9d3f421`; created a clean detached worktree at
  `9d3f421`, ran `npm ci` for both web projects, and both checks passed from the
  clean checkout. Owner actions pending: explicit authorization for annotated
  tag `v0.1.0-rc.1`, push, image publish
  and public release — none occurred.

### Owner decisions (2026-12-15)

- Release-candidate licensing (SW-0074, 2026-12-15): owner confirmed vivo Sans
  and the user-provided `profiles/lvy-ma/avatar.jpg` are available for
  open-source repository and public release use. No vivo Sans font binary is
  bundled (CSS family reference + declared fallback only; exact package terms
  still required before adding any binary); avatar copyright remains with the
  owner/user as provided, no fabricated third-party license; Source Han Serif
  OFL 1.1 conditions remain unchanged.
- Release-candidate versioning (SW-0074, 2026-12-15): local software release
  candidate is `0.1.0-rc.1` (independent of the v0.3.0 design archive). Creating
  the `v0.1.0-rc.1` tag, pushing, publishing images or issuing a public release
  requires separate explicit owner authorization after supervisor review; none
  is authorized by this preparation round.

- Product scope: single-owner self-hosted v0.1; multi-user/OIDC/paired devices
  remain later milestones.
- Management UI: owner-authenticated management HTTP API is approved; no
  unauthenticated HTTP admin routes. Local mode uses an owner token/session and
  refuses unauthenticated management mutations.
- Autonomy default: every background/model-driven loop and tool/memory action is
  default-off and must be explicitly enabled per Agent with visible budget,
  permissions and pause/revoke state.
- Visual direction: Digital Humanism restrained natural luxury with the existing
  moss/forest/warm/sage/gold palette, approved superellipse shapes and
  high-craft restrained light/spring/reveal effects.
- UI language: follow browser/system preference with English and zh-CN locale
  resources.
- Git release: keep all work local (commits allowed on `main`); do not push,
  create tags or publish images until the release-candidate round and an
  explicit request/approval from the owner.

## Final shift wrap-up — 2026-12-14 19:35 Beijing

The extended shift targeted 2026-12-13 18:00 Beijing; the host restarted and this
wrap-up was completed the next day. No production code changed after the gates
below and no gate was running at wrap-up.

- Integration branch: `feature/SW-0034-integration` now includes the merged
  SW-0037 completion-draft work (`8987c56`), with the draft-save hardening
  follow-up. Local `main` merge is authorized by the owner and performed after
  the final gates; nothing is pushed, tagged or released.
- Final prior commits: `94ba6da` decision-B single-owner token/TLS profile,
  `23fbe49` ChatGPT/Claude-style desktop/mobile Web chat redesign, `4e57c96`
  removal of browser debug captures. P0 Option A:
  `feature/SW-0037-p0-atomicity` merged into integration as `8987c56`.
- Verified gates on the final tree: `node scripts/quality.mjs` passed
  (`quality=0`, `quality-ui.log`); `npm --prefix src/Sereinwhile.MobileWeb run
  build` and `run verify` passed (44 pinned files); `node
  tests/contracts/SW-0017/browser.mjs` passed all 40 matrix cases plus
  interaction, IME, Shift+Enter, keyboard, touch, safe-area, request-boundary
  and Host-restart resume checks (`matrix-browser-ui2.log`); Docker Compose
  rebuilt healthy, `/api/health` returned 200 and the real HTTP UI chat passed
  (`product-ui-final.log`, screenshot `product-http-chat.png` in the autopilot
  support directory). Earlier full fixture/PostgreSQL matrix, six durable
  adapters, SW-0017 runner, SW-0032 Docker smoke and 300s/1,800s/7,200s soaks
  were green.
- Not Run at wrap-up: Docker/live-stack checks after the host restart (Docker
  Desktop is not running; the stack is currently stopped and no duplicate gate
  was started); live paid provider smoke after the UI redesign (UI smoke used
  the deterministic synthetic provider); native Windows/Android/iOS matrix,
  real OS IME/keyboard, hardware rotation/safe-area, screen reader,
  high-contrast/200% zoom, device crash/soak and release packaging;
  push/merge/tag/release.
- Remaining P0 risk: budget settlement and chat completion are still not one
  transaction. Option A (durable completion draft + startup recovery) is now
  merged into integration; it narrows the gap but leaves the settlement-to-draft
  crash window, startup-only recovery and conflict-draft retention. The
  read-only Admin `recovery` report detects orphans for operator follow-up but
  does not repair them. The draft-save failure is recorded and surfaced when
  direct finalization also fails. See [P0-ATOMICITY.md](P0-ATOMICITY.md).

## Backend runtime follow-up — 2026-12-14

Local `main` includes SW-0039–SW-0045 after the integration merge: real model
config mapping and packaged Admin CLI (`c361d5c`), profile persona/facts in
chat (`f109302`), world claim endpoints (`37fe80d`), task/approval endpoints
(`62df35a`), evolution/lab endpoints (`81e877b`), Radar discovery listing
(`4f95795`), and durable cognition store plus opt-in reflection loop
(`8b5af61`). The dev stack at `0.0.0.0:5217` runs the updated backend with the
real `deepseek-flash` route; the demo Agents were reconfigured via the Admin
CLI. Minimal smoke checks passed for real SSE chat/usage/budget settlement,
the new endpoints, and the cognitive loop (enabled temporarily, then returned
to default off; state persisted across restart). No push, tag or release.

Backend follow-up SW-0047–SW-0051 completed on 2026-12-15 local `main`:
reasoning effort + inline image input verified against real `deepseek-flash`;
durable Inbox + outbox projection; allowlisted HTTPS Radar feed source, topics
and opt-in loop (HN RSS smoke); host-owned MCP server execution, reviewed skill
catalog, durable tool grants and approval-gated task tool execution (MCP echo
smoke); opt-in Workspace-authorized read-only World file watcher (file claim
smoke). UI for the new endpoints remains not implemented. No push/tag/release.

## MVP delivery order
**MVP exit (not yet delivered):** start the local single-user app, create one Agent, configure one provider/model through a host-side secret path, send a message in the Web client, receive a streamed response, resume the persisted conversation after restart, inspect budget/grant state, and pause or revoke the Agent. Every model call must pass the capability and budget gate. Provider credentials never enter the browser or ordinary database records. The first MVP does not enable autonomous external actions, background exploration, or desktop automation. The SW-0032 Docker composition now serves the real local chat, but the full MVP exit still requires host-side Agent/model setup and pause/revoke controls; the old one-button probe is no longer the branch's local run path.

**Interaction reference:** [OpenMausBot](https://github.com/milind-soni/OpenMausBot) informs an Agent roster, per-Agent model settings, conversation-first navigation, and visible streaming/activity state. Sereinwhile keeps its own workstation layout, authorized beUI components, runtime boundaries, and server-side secret handling. Inline approval cards and tool activity belong with the later explicitly authorized task/tool flow, not an MVP that has no tool execution.

The first user-facing business flow depends on these tasks, in order:

- [x] SW-0033 define the chat-first MVP scope and delivery order.
- [x] SW-0001 verify technology versions — Phase 0 evidence only.
- [x] SW-0002 repository quality gates — local gates only.
- [x] SW-0003 BeUI/Gravity compatibility — base button compatibility only; no chat UI.
- [x] SW-0007 English prompt loader and mock model — local loader/mock only; no live provider.
- [x] SW-0008 database ownership spike — schema/ownership evidence only; no runtime persistence adapter.
- [x] SW-0009 capability and budget policy — deny-by-default in-memory implementation and synthetic checks. Commit `f7cabdd`.
- [x] SW-0013 Agent instance and control plane — persist one user's Agent, model/grant configuration, pause/revoke and audit; depends on SW-0008, SW-0009.
- [x] SW-0031 configured model provider adapter — one user-configured provider/model, streaming, cancellation, usage settlement and secret-safe handling; depends on SW-0007, SW-0009, SW-0013.
- [x] SW-0004 font/avatar license review — licensing decision recorded; vivo Sans package terms and avatar redistribution remain open gates.
- [ ] SW-0006 mobile/WebView spike — Web shell complete; native WebView, real OS IME and device safe areas remain Not Run.
- [x] SW-0017 chat and context — Agent roster, persistent isolated conversations, per-Agent model selection, streamed responses, IME, typed errors, usage and session isolation; depends on SW-0013, SW-0003, SW-0006, SW-0031. Status: Review (implemented and tested; committed locally).
- [x] SW-0032 Docker application composition — launch the real Host, database and Web client together and verify setup, chat, restart/resume, budget visibility and paused/revoked fail-closed behavior; depends on SW-0013, SW-0017, SW-0031. Status: Review (committed locally; Docker runtime Not Run in the latest recheck).

After the first usable chat MVP, continue with SW-0010 cognitive kernel, SW-0011 motivation engine, SW-0012 durable background scheduler, SW-0016 memory/dreaming, SW-0014 exploration/Radar, SW-0015 proactive communication, SW-0018 Device Runtime/workspace, and SW-0019 tasks/MCP/skills. SW-0005 is required before native desktop workspace access. SW-0020–SW-0026 remain later milestones/backlog.

## SW-0001 — Verify technology versions
- Milestone: Phase 0
- Priority: P0
- Status: Done
- Dependencies: None
- [x] Implementation
- [x] Acceptance: Record .NET/MAUI/React/provider versions, licenses and platform build evidence.
- Evidence: [Versions, licenses, reproduction commands and results](tests/spikes/SW-0001/README.md). Docker and browser smoke checks passed. Both target MAUI template builds passed.
- Commit: `git log --diff-filter=A --format=%h -- tests/spikes/SW-0001/Dockerfile`

## SW-0002 — Establish repository quality gates
- Milestone: Phase 0
- Priority: P0
- Status: Done (local gates)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Configure build/lint/test/commit validation; verify rejected invalid commit in test repo.
- Evidence: 2026-12-12, Windows, Git 2.49.0, Node 24.13.0, npm 11.6.2, .NET SDK 10.0.300. `npm --prefix tests/spikes/SW-0001/web ci --offline --ignore-scripts --no-fund --no-audit` and `node scripts/quality.mjs` passed. Four hook tests include invalid commits rejected without changing HEAD. The first format check caught CRLF. Applied LF checkout rules and ran `dotnet format whitespace tests/spikes/SW-0001/runtime/RuntimeProbe.csproj --no-restore` before repeating the gate.
- CI: [Workflow scope](docs/engineering/GITHUB_ACTIONS.md). Local YAML parse and pin checks passed. `node scripts/check-pr-commits.mjs` with BASE_SHA and HEAD_SHA from main and a543b72 validated two commits. Equal and malformed SHAs exited 2. Hosted checks and branch protection Not Run (no remote). No persistent hooks configured.
- Commit: `git log --diff-filter=A --format=%h -- scripts/quality.mjs`

## SW-0003 — BeUI and Gravity compatibility spike
- Milestone: Phase 0
- Priority: P0
- Status: Done (base button web compatibility)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Inspect official registry, icon slots, license and screenshot; missing components remain approval-blocked.
- Evidence: 2026-12-12 Windows, Chrome 158.0.8127.108. [Reproduction](tests/spikes/SW-0003/README.md) and [screenshots](tests/spikes/SW-0003/screenshots). All eight hashes matched. After pinning csstype, strict TypeScript and Vite passed, npm audit reported zero vulnerabilities. Playwright passed 40 cases after fixing the test to check keyboard focus before pointer activation. English, light/dark, normal/long/empty/error/loading, desktop 1440×900 and 1024×768, touch emulation 320×640 and 390×844. No native coverage or permission for other controls.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Web/main.tsx`

## SW-0004 — Font and avatar license review
- Milestone: Phase 0
- Priority: P0
- Status: Done (licensing decision; vivo/avatar gates open)
- Dependencies: None
- [x] Implementation
- [x] Acceptance: Document embedding and distribution rights; no public avatar/font without clearance.
- Evidence: 2026-12-12. [Asset license review](docs/design-system/ASSET_LICENSES.md) records the Source Han Serif SIL OFL 1.1 upstream license and Reserved Font Name clause, vivo Sans commercial-use article without package-level binary/conversion terms, and private-only avatar restrictions. Source Han Serif can be distributed under OFL-compliant conditions; no font binary is included. `git ls-files` found only `profiles/lvy-ma/avatar.jpg` and no font binaries; no font or avatar binary was added. Local Markdown link check passed over eight changed documents (33 links); `git diff --check` passed. The Adobe official repository/license and SIL OFL FAQ were verified from primary sources; a direct PowerShell `curl` attempt to GitHub returned HTTP 000 in this environment. The official vivo page responded HTTP 200 but its body was not readable; indexed official-source evidence states commercial use is allowed, while package-specific rights remain unverified. Remaining clearance gates: vivo Sans package terms and avatar redistribution rights. No public release occurred. Not Run: vivo package-term archive, avatar permission.
- Commit: `git log --diff-filter=A --format=%h -- docs/design-system/ASSET_LICENSES.md`

## SW-0005 — MAUI desktop window spike
- Milestone: Phase 0
- Priority: P0
- Status: Done (native window behavior)
- Dependencies: SW-0001, SW-0003
- [x] Implementation
- [x] Acceptance: Verify native fallback, drag/no-drag, DPI and controls; user approves any custom visible control before design.
- Evidence: 2026-12-12, Windows 11 build 26300 x64, .NET SDK 10.0.300 pinned by [tests/spikes/SW-0005/global.json](tests/spikes/SW-0005/global.json), MAUI workloads 10.0.20/10.0.100 (workload set 10.0.301.1), MAUI Controls 10.0.20. [Reproduction and environmental observations](tests/spikes/SW-0005/README.md), [screenshots](tests/spikes/SW-0005/screenshots). From `tests/spikes/SW-0005`, both Release builds passed with zero warnings/errors and both `dotnet format --verify-no-changes` commands passed. Three consecutive native probe runs each reported 33 passed, 0 failed, 1 skipped: default native title bar style, 168 DPI PerMonitorV2, HTCAPTION/HTCLIENT hit tests, actual title-bar drag versus client-area non-drag, and minimize/maximize/restore through `WM_SYSCOMMAND`. The system menu inventory including enabled `SC_CLOSE` passed; the system-menu icon `HTSYSMENU` target is absent in the WinUI 3 native title bar, and the popup was not opened. Topmost/`AttachThreadInput` activation and pre-drag pointer-target checks handled the host's SnapToDefaultButton setting. No custom visible control was needed or added.
- Commit: `d20d500`

## SW-0006 — Mobile UX and WebView spike
- Milestone: Phase 0
- Priority: P0
- Status: Review (web shell; native WebView Not Run)
- Dependencies: SW-0003
- [x] Implementation
- [x] Acceptance: Independent mobile shell, keyboard, safe area, touch, light/dark screenshots.
- Evidence: 2026-12-12 Windows, Node 24.13.0, npm 11.6.2, Chrome 158.0.8127.108, Python 3.14.5, Playwright 1.62.0. [Reproduction, source/license/hash review and limitations](tests/spikes/SW-0006/README.md); [screenshots](tests/spikes/SW-0006/screenshots). `node prepare.mjs` verified 44 pinned files. `npm audit --audit-level=high` found 0 vulnerabilities. Strict build and `npm run verify` passed. `verify.py` passed 64 matrix cases across mobile 320×640 and 390×844, desktop 1024×768 and 1440×900, light/dark, normal/long/empty/error/loading, plus navigation, composer, Shift+Enter, CJK input, IME composition guard, Retry, Stop, safe-area simulation and 390×430 keyboard simulation. `node scripts/quality.mjs` passed. No standalone Prettier/ESLint configuration exists; strict TypeScript and `git diff --check` were used. Android WebView, iOS WKWebView, native keyboard, real OS IME, rotation and real safe-area insets are Not Run. The official Prompt Input send target is 32×32; app-owned targets are ≥44×44.
- Commit: `1494a42`
- Recheck: 2026-12-12, Windows, Node 24.13.0, Chrome 158.0.8127.108, Python 3.14.5, Playwright 1.62.0. The SW-0017 Web client keeps the fixture path behind `?mode=fixture`. `npm --prefix src/Sereinwhile.MobileWeb run preview -- --host 127.0.0.1 --port 4174 --strictPort` followed by `py -3 tests/spikes/SW-0006/verify.py` passed all 64 matrix cases with 0 failures. No native WebView or real OS IME claim is added.

## SW-0007 — Mock model and prompt loader
- Milestone: Phase 0
- Priority: P0
- Status: Done (local loader and mock model)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Load English only, validate hash/variables/schema, reject missing or malicious input.
- Evidence: 2026-12-12, Windows, .NET SDK 10.0.300. [Commands and limits](tests/spikes/SW-0007/README.md). Release build had zero warnings or errors. Both format checks passed. The probe reported 107 passed, 0 failed across 13 modules and 9 schemas, including candidate ID validation and isolated rollback. A missing argument exited 2 and a root without prompts exited 1. No live model or production activation.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Prompts/PromptFileLoader.cs`

## SW-0008 — Database ownership spike
- Milestone: Phase 0
- Priority: P0
- Status: Done (database spike)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Prove transaction and outbox recovery, decide EF/Marten and document ADR.
- Evidence: 2026-12-12 Windows, PostgreSQL 18.6 and Node 24.13.0. [Reproduction](tests/spikes/SW-0008/README.md), [ADR-0006](docs/adr/0006-relational-state-and-outbox.md). From the spike directory with PG_BIN set, `node --check runner.mjs`, `node --check lib/cluster.mjs` and `node runner.mjs` passed. Migration, rollback, connection loss, restart, logical restore, dedupe, tenant scope, concurrent version and event uniqueness verified. EF Core and Marten integration not run.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Persistence/Sql/0001-state-and-outbox.sql`

## SW-0009 — Capability and budget policy
- Milestone: Phase 0
- Priority: P0
- Status: Done
- Dependencies: SW-0007
- [x] Implementation
- [x] Acceptance: Deny by default; fail-closed typed per-operation approval verification bound to the full grant/request/current time; one ticket per owner/agent/request ID; ticket-first reservation idempotency; malformed, duplicate and failing identifier cases leave no grant, ticket, budget or execution-state leak; settlement requires a successful BeginExecution permit; revoke races, hard budget limits and no side effects in synthetic tests.
- Evidence: 2026-12-12, Windows, .NET SDK 11.0.101, target net10.0. [Implementation and verification](tests/contracts/SW-0009/README.md). Both Release builds passed with 0 warnings and 0 errors. Both `dotnet format ... --verify-no-changes --no-restore` checks and `git diff --cached --check` passed. `dotnet run --project tests/contracts/SW-0009/PolicyChecks.csproj -c Release --no-build` passed all 6 groups. Regression coverage includes approval replay revalidation, concurrent duplicate request IDs, consumed/expired ticket rejection, forged-ticket non-disclosure, duplicate ticket/reservation/permit IDs, ticket-ID reuse after cleanup, malformed IDs, ticket/reservation time overflow, budget settlement, cancellation, concurrency and revocation races. Budget-version exhaustion is guarded before mutation but not practically exercised. The implementation is in-memory only. No persistent adapter, model/network call, UI, real approval service or external side effect is claimed.
- Commit: `f7cabdd`

## SW-0010 — Cognitive kernel vertical slice
- Milestone: Post-MVP
- Priority: P0
- Status: Done (library-level deterministic core; persistence/scheduler remain SW-0012)
- Dependencies: SW-0007, SW-0009
- [x] Implementation
- [x] Acceptance: Synthetic event -> proposal -> commit/rest; no fake activity, four worker boundaries.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added `src/Sereinwhile.Cognition` with typed contracts for the subconscious, consciousness, dreaming and execution boundaries; an optimistic in-memory blackboard keyed by owner/Agent, event-id idempotency, bounded proposal validation, an always-eligible Rest outcome, typed stale-version conflicts, an offline-only dreaming boundary and an execution boundary that requires the latest committed `ExecuteAuthorized` action plus a matching unexpired grant. The deterministic rule-based workers are explicitly not an LLM or the motivation engine. The console fixture `tests/contracts/SW-0010` passed six groups: synthetic event wake/Continue commit/replay idempotency; quiet heartbeat with no consciousness call, Rest and no-version-change; stale `VersionConflict` without a write and reread/repropose recovery; worker/proposal boundaries including spoofed source, missing Rest, invalid risk and missing evidence; execution grant refusals, `ExecutionUnavailable` without a handler, one authorized handler call and superseded-commit refusal; invalid event identifiers. Release builds passed with 0 warnings/0 errors and format verification passed for both projects. The full `node scripts/quality.mjs` gate passed, including the new Cognition build and format checks. No model call, tool execution, network, PostgreSQL, outbox, scheduler or UI is claimed; external execution is unavailable without an injected handler. [Implementation and reproduction](tests/contracts/SW-0010/README.md).
- Commit: `0b3c3a9`

## SW-0011 — Motivation engine
- Milestone: Post-MVP
- Priority: P0
- Status: Done (deterministic in-memory engine; calibration pending)
- Dependencies: SW-0010
- [x] Implementation
- [x] Acceptance: Virtual clock, decay/saturation, deterministic scoring and rest; calibrated parameters pending.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Motivation](src/Sereinwhile.Motivation/Sereinwhile.Motivation.csproj): seven bounded drives; virtual-clock decay toward baseline, growth, saturation, bounded event boosts and a configurable offline catch-up cap; only verified satisfaction lowers a drive; deterministic utility scoring with cost/risk/redundancy penalties; hard-denial filtering; always-eligible Rest; tie-breaks by lower cost, continuing research and ordinal proposal id. [The SW-0011 fixture](tests/contracts/SW-0011/README.md) passed five groups: time evolution/catch-up/immutability; scoring/penalties/ties; Rest/threshold/hard denial; parameter/snapshot/assessment validation; repeated determinism. Release builds passed with 0 warnings and 0 errors; format verification passed for both projects. The full `node scripts/quality.mjs` gate passed, including the new Motivation build and format checks. Defaults are illustrative, not calibrated. No model, persistence, scheduler, kernel selector wiring, external side effect or UI is claimed. Known limits: in-memory/stateless, caller-supplied semantic scores, double-precision calculations.
- Commit: `aa6632e`

## SW-0012 — Durable scheduler and checkpoint
- Milestone: Post-MVP
- Priority: P0
- Status: Done (durable PostgreSQL lease/checkpoint engine; control-plane sync pending)
- Dependencies: SW-0008, SW-0011
- [x] Implementation
- [x] Acceptance: Lease, duplicate wake, restart, pause, budget concurrency tests.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18.6, Npgsql 10.0.4. Added [Sereinwhile.Scheduler](src/Sereinwhile.Scheduler/Sereinwhile.Scheduler.csproj) and [Sql/0001-scheduler.sql](src/Sereinwhile.Scheduler/Sql/0001-scheduler.sql): scheduler-local agent budget/pause, idempotent wake keys, `FOR UPDATE SKIP LOCKED` leases with owner/until/version/attempt, expired-lease takeover, completion/release budget settlement and opaque checkpoints. [The SW-0012 fixture](tests/contracts/SW-0012/README.md) and runner passed a seed phase and a real PostgreSQL restart phase: duplicate wake replay and changed-payload conflict, one lease/duplicate-worker `NoWork`, pause/resume, hard-budget denial, concurrent second-task lease, completion checkpoint, completed-task/checkpoint persistence, expired-lease takeover and reservation reuse, and final completion. The full `node scripts/quality.mjs` gate passed, including the new Scheduler build and format checks. Known limits: the scheduler-local agent status/budget is not synchronized from SW-0013/SW-0031; no max-attempt terminal policy, outbox, multi-node wake, model/tool execution, HTTP or UI is claimed; checkpoint payloads are opaque and must not contain credentials.
- Commit: `eda26e0`

## SW-0013 — Agent instance and control plane
- Milestone: MVP
- Priority: P0
- Status: Done
- Dependencies: SW-0008, SW-0009
- [x] Implementation
- [x] Acceptance: Persist one user-owned Agent with isolated state, provider/model configuration, explicit grants and hard budget allocation; pause/revoke blocks new calls; model work uses a read-only eligibility check that issues no ticket or reservation and performs no provider or network work; audit and export contain no secrets; no background scheduler or external tool execution is required.
- Evidence: 2026-12-12, Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18.6. [Implementation and reproduction commands](tests/contracts/SW-0013/README.md). Release builds and format checks passed for Policy, ControlPlane, Persistence and the SW-0013 fixture. The isolated PostgreSQL runner passed migration, isolation, idempotency, concurrency, lifecycle, policy eligibility, secret safety, cancellation, audit/export and real restart-recovery checks. The SW-0009 policy regression fixture passed all 6 groups. Vulnerability checks reported no vulnerable packages for ControlPlane, Persistence or the fixture. Offline install from the pinned web-probe lockfile followed by `node scripts/quality.mjs` passed all repository quality gates. `git diff --cached --check` passed. Tests prove the eligibility result carries no executable ticket or reservation, and the credential-shaped sentinel is rejected through create/configure model selectors without persisted rows, receipts or audit changes. Store-failure classification is covered for provider-wrapped and direct database exceptions. No host identity provider, outbox consumer, budget reservation/execution, provider call, network listener, scheduler, UI or external side effect is claimed. Identity binding and outbox delivery remain in Backlog.
- Commit: `248021d`

## SW-0014 — Exploration and Radar
- Milestone: v0.3
- Priority: P0
- Status: Done (deterministic Radar library and durable discovery projection; network source adapters pending)
- Dependencies: SW-0013
- [x] Implementation
- [x] Acceptance: Opt-in allowed public sources, stop on no value/budget; verifiable discoveries.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Exploration](src/Sereinwhile.Exploration/Sereinwhile.Exploration.csproj): explicit topic opt-in, source id/class/host allowlists, HTTPS-only public URLs without credentials, SHA-256 evidence hashes, future-dated-evidence rejection, source/discovery/deadline budgets, content-hash/URL dedupe, confidence filtering, expiry and typed cancellation/source-failure stops. [The SW-0014 fixture](tests/contracts/SW-0014/README.md) passed five check groups (opt-in/verifiable discoveries, dedupe/quality, budgets/deadline, policy/evidence, cancellation/failure). Added [Sereinwhile.Exploration.Postgres](src/Sereinwhile.Exploration.Postgres/Sereinwhile.Exploration.Postgres.csproj): durable discovery rows with owner/Agent/topic scope, URL/id dedupe, deterministic ordering, restart persistence and pre-insert validation. [The PostgreSQL fixture](tests/contracts/SW-0014-postgres/README.md) passed four groups (save/order/restart, dedupe/replay, scope/validation, engine round trip with stored known discoveries). Release builds and formats passed; no HTTP/search/RSS adapter, ranking, scheduler or Host/API/UI is claimed; the injected source is a read-only boundary and the caller owns access policy.
- Commit: `b075383`; boundary hardening `a2aa08a`; durable Radar `14b6dcd`; evidence validation/round trip `24596ea`; the same commit also carries SW-0015.

## SW-0015 — Proactive communication and Inbox
- Milestone: v0.3
- Priority: P0
- Status: Done (deterministic Inbox and delivery engine; durable/API integration pending)
- Dependencies: SW-0014
- [x] Implementation
- [x] Acceptance: Quiet hours, suppress, dedupe and actual delivery, no focus theft.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Communication](src/Sereinwhile.Communication/Sereinwhile.Communication.csproj): proactive opt-in, the documented value formula, quiet hours in the configured time zone (including midnight wrapping), daily limit, minimum interval, topic mute, expiry, message/dedupe-key replay protection, explicit channel authorization, two-attempt typed retry and delivery receipts. The engine has no focus/open/activate API; delivery only updates the Inbox item and receipt. [The SW-0015 fixture](tests/contracts/SW-0015/README.md) passed five check groups (value/quiet/opt-in/mute, submit/dedupe/expiry, limits, delivery/receipts/retry, validation/no-focus). Release build and format passed for the library and fixture; `node scripts/quality.mjs` includes the Communication build/format gate. Known limits: in-memory/single-process, no PostgreSQL Inbox or receipt table, no external channel adapter, no digest batching, scheduler, model or Host/API/UI.
- Commit: `b075383`; boundary hardening `a2aa08a`; the same commit also carries SW-0014.

## SW-0016 — Memory and Dreaming
- Milestone: v0.3
- Priority: P0
- Status: Done (core, PostgreSQL adapter, Dreaming, retrieval, one-pass worker, loopback Host memory API, chat context injection and opt-in Host Dreaming loop)
- Dependencies: SW-0013
- [x] Implementation
- [x] Acceptance: Source/time/conflict, temporary exclusion, deletion propagation.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Memory](src/Sereinwhile.Memory/Sereinwhile.Memory.csproj), [Sereinwhile.Memory.Postgres](src/Sereinwhile.Memory.Postgres/Sereinwhile.Memory.Postgres.csproj) and [Sereinwhile.Memory.Worker](src/Sereinwhile.Memory.Worker/Sereinwhile.Memory.Worker.csproj): bounded provenance, half-open validity, conflict/duplicate detection, supersession, exclusion, recursive deletion, owner/Agent scope and deterministic ordering; the PostgreSQL adapter adds transactional writes, a per-scope advisory lock, durable recall/lifecycle and a recursive derived-deletion CTE. In-memory fixture: 8 groups including Dreaming consolidation, lexical retrieval and the one-pass Dreaming worker; PostgreSQL runner: 5 groups including restart persistence. Release builds/formats passed; `node scripts/quality.mjs` includes the memory, PostgreSQL and worker projects. The loopback Host applies the embedded schema at startup, serves owner/Agent-scoped recall/remember/exclude/delete/supersede endpoints and injects bounded lexical memory as a non-persisted system context block into chat turns; the SW-0032 Docker runner and SW-0017 fixture passed these checks including Host-restart persistence and a provider marker proving context receipt; the SW-0036 Admin CLI passed a durable Dreaming task with checkpoint and idempotent repeat; the opt-in Host loop (SEREINWHILE_DREAMING_INTERVAL_SECONDS=2) created a derived summary in the SW-0032 Docker runner. Known limits: no model-driven Dreaming worker, vector/embedding ranker, Host Dreaming loop enabled by default or model call; conflict returns a typed result.
- Commit: `3a32fe4` (in-memory core), `5ee8a16` (PostgreSQL adapter), `687aaf3` (Dreaming consolidation), `bda7930` (lexical retrieval), `fe52e40` (one-pass Dreaming worker), `17e8761` (Host memory API), `e529b6b` (chat context injection), `596ef03` (Admin dreaming command).

## SW-0017 — Chat and context
- Milestone: MVP
- Priority: P0
- Status: Review (implemented and tested; committed locally)
- Dependencies: SW-0013, SW-0003, SW-0006, SW-0031
- [x] Implementation
- [x] Acceptance: User can select an Agent from the roster, create and resume its isolated persisted conversation after Host restart, send a message and receive a streamed provider response with visible activity; typed loading/error/usage states, IME and context isolation pass interaction tests across desktop and mobile views. Citations are shown when the provider returns source references.
- Evidence: 2026-12-12, Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18.6, Node 24.13.0, npm 11.6.2, Chrome 158.0.8127.108, Python 3.14.5, Playwright 1.62.0. [Implementation, boundary, provenance, commands and limits](tests/contracts/SW-0017/README.md); [screenshots](tests/contracts/SW-0017/screenshots). Release builds passed for ControlPlane, ModelProvider, Chat, Persistence, Host and the SW-0017/SW-0013/SW-0031 fixtures with warnings as errors. All nine `dotnet format ... --verify-no-changes --no-restore` checks passed after normalizing the generated migration to LF/UTF-8. `node tests/contracts/SW-0017/runner.mjs` passed roster/idempotent creation, streamed completion with a typed source and validated usage, budget settlement and replay, cross-owner/cross-Agent isolation, paused Agent, missing route, budget denial, malformed/interrupted streams, empty/over-reservation/oversized output, caller cancellation with a held reservation, reservation-linkage failure without provider work, credential scans and real PostgreSQL restart persistence, stale-turn `Interrupted` with and without a durable reservation, idempotent replay and continued conversation. `node tests/contracts/SW-0017/browser.mjs` passed 40 Chrome screenshot/interaction cases plus IME, Shift+Enter, keyboard, touch, safe-area, 390×430 keyboard, reduced motion and no-external-request checks; the Host request boundary rejected owner/endpoint/price/credential fields with 400, exposed none in roster/budget JSON, and a Host-only restart resumed the persisted conversation in desktop light and mobile dark. The SW-0006 fixture matrix was rerun in `?mode=fixture` and passed all 64 cases. Dependency reruns passed: SW-0013 control-plane/restart and SW-0031 provider/ledger/restart. `npm audit --audit-level=high` found 0 vulnerabilities; `npm run verify` verified 44 pinned files; NuGet `--vulnerable --include-transitive` reported 0 vulnerable entries for ControlPlane, ModelProvider, Chat, Persistence, Host and the fixture; `node scripts/quality.mjs` and `git diff --check` passed. The Host is loopback-only, resolves one owner from host configuration, rejects non-loopback binding, and accepts no browser owner/provider/price/credential selection. The credential stays in host environment; scans found no credential in any chat/control/ledger table or provider request body. At the original evidence date, no Docker composition (SW-0032), live provider/paid call, tool execution, scheduler, autonomous action, native WebView/MAUI, real OS IME/keyboard, device safe-area/rotation, screen-reader, high-contrast or 200% zoom run was claimed; the later Recheck records the opt-in live smoke. Not Run at the original evidence date: SW-0032 Docker startup, live provider capability/pricing probe, multi-node budget coordination, soak/benchmark, native platforms and release packaging. The host authentication/identity decision remains required before any broader exposure.
- Recheck: 2026-12-13, Windows, PostgreSQL 18.6, .NET SDK 11.0.101, Node 24.13.0, Chrome 158.0.8127.108. On `feature/SW-0034-integration`, `node tests/contracts/SW-0017/browser.mjs` passed 40 matrix cases plus interaction checks, the Host request boundary and Host-restart resume against the real Host, built Web client and synthetic provider. The disposable cluster and provider were stopped and removed. This rerun covers the SW-0035 chat changes; no screenshot content change was committed. An optional live smoke on the same branch (`node tests/contracts/SW-0017/live.mjs`) passed against `https://vite.sma.zone/v1/chat/completions` with `deepseek-flash`: roster, conversation, SSE `accepted/started/delta/completed`, reply `LIVE_OK`, usage 38/41, actual cost 2 units, two persisted messages, turn `Completed`, budget settled=2/reserved=0, and no credential in Host output or API responses. The credential was read from the process environment only and was not stored or printed; the smoke is opt-in and not part of CI.
- UI recheck: 2026-12-13, Windows, Chrome 158.0.8127.108, Playwright 1.62.0. The real Web chat was redesigned into a ChatGPT/Claude-style workspace: a muted navigation sidebar with agent status dots and chats, a centered conversation column, right-aligned user bubbles, assistant rows with inline citations and a borderless composer. The technical inspector, footer, provider/model strings, usage lines, activity text and setup explanations were removed from the visible UI and the two shells keep independent desktop/mobile layouts. The browser matrix was updated for the product layout and passed all 40 cases plus interaction, IME, Shift+Enter, keyboard, touch and safe-area checks; screenshots were regenerated. Only the approved Button and PromptInput controls are used; no new visible control was invented.
- Commit: `032b2d6`; context injection recheck 2026-12-13 (commit `e529b6b`): `node tests/contracts/SW-0017/runner.mjs` passed seed/restart including bounded memory context injection, and `node tests/contracts/SW-0032/runner.mjs` passed memory API plus a synthetic provider marker proving the chat request contained the recalled fact.

## SW-0018 — Device Runtime and workspace
- Milestone: v0.4
- Priority: P0
- Status: Done (workspace authorization core; OS adapter and device runtime pending)
- Dependencies: SW-0009, SW-0005
- [x] Implementation
- [x] Acceptance: Local ACL + scoped grant, revoke/lock/offline, no directory escape.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Workspace](src/Sereinwhile.Workspace/Sereinwhile.Workspace.csproj): workspace scope with local ACL prefixes/operations; owner/Agent/workspace-scoped grants; read/write/execute permissions; expiry; idempotent revocation with version; lock/offline states; normalized relative paths with typed denials for rooted, drive/UNC, empty, `.`/`..`, trailing dot/space and invalid-name segments; grant and ACL prefix containment. [The SW-0018 fixture](tests/contracts/SW-0018/README.md) passed four groups (scoped grant/isolation, directory escape, lock/offline/expiry, revocation/invalid requests). Release build and format passed; `node scripts/quality.mjs` includes the Workspace build/format gate. Known limits: no file I/O, symlink/reparse resolution, device runtime, local HTTP endpoint, persistence or UI; the adapter must re-check the resolved OS path.
- Commit: `5bf1d3a`; the same commit also carries the workspace quality gate.

## SW-0019 — Tasks, MCP and reviewed skills
- Milestone: v0.4
- Priority: P1
- Status: Done (bounded tasks, MCP stdio client, reviewed skills and a durable PostgreSQL task/approval adapter; Host/API and UI pending)
- Dependencies: SW-0013
- [x] Implementation
- [x] Acceptance: Bounded task checkpoints, explicit tool grants, invalid output/revocation tests, and inline approval cards that show the exact proposed scope and let the user approve, reject or revoke before external execution.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Tasks](src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj): sequential bounded checkpoints with deadline/step/output validation, explicit owner/Agent/tool/prefix/class tool grants with expiry/version/revocation, external-call approval cards carrying the exact `ToolScope`, one-way approve/reject/revoke with expiry, scope matching and task-state denial. Added [Sereinwhile.Tools](src/Sereinwhile.Tools/Sereinwhile.Tools.csproj): a bounded MCP 2024-11-05 stdio client (explicit reviewed tool allowlist, cleared child environment, message/tool/page/schema/argument limits, timeouts and process-tree cleanup) and a hash-pinned reviewed-skill loader. Added [Sereinwhile.Tasks.Postgres](src/Sereinwhile.Tasks.Postgres/Sereinwhile.Tasks.Postgres.csproj) and a transaction-scoped durable service: `ITaskStore` load-modify-save under a per-task advisory lock, version-guarded writes, restart recovery and durable approval decisions. [The SW-0019 fixture](tests/contracts/SW-0019/README.md) now passes eight groups (checkpoints/lifecycle, grants, external approvals, revocation/validation, MCP handshake/pagination/calls, MCP bounds/timeout/environment isolation, reviewed skill pinning/bounds, durable service round trip); [the PostgreSQL fixture](tests/contracts/SW-0019-postgres/README.md) passes five groups (lifecycle/restart, approvals/authorization, concurrent writers, guards/idempotent schema, inconsistent-aggregate validation) on a disposable cluster. Release builds and formats passed; owner-bound approval decisions and fail-closed aggregate validation are included; no Host HTTP surface, local tool execution, HTTP/SSE MCP transport, scheduler/worker execution, sandbox or approval UI is claimed.
- Commit: `e4fae7e` (tasks/approvals; the same commit also carries the Tasks quality gate), `3bbef48` (MCP stdio client and reviewed-skill loader), `0685ca0` (durable task store), `baae5da` (fail-closed aggregate hardening).

## SW-0020 — World Model and Living Projects
- Milestone: v0.5
- Priority: P1
- Status: Done (temporal world core and durable PostgreSQL projection; file watcher/ranking/UI pending)
- Dependencies: SW-0016, SW-0018
- [x] Implementation
- [x] Acceptance: Temporal claims, conflicts, scoped retrieval and file event provenance.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.WorldModel](src/Sereinwhile.WorldModel/Sereinwhile.WorldModel.csproj): owner/Agent/project-scoped temporal claims with validity intervals, source/observed/hash provenance, half-open recall, overlapping-value conflict and duplicate detection, supersession, recursive deletion of derived claims and file-event ingestion with path/hash validation. [The SW-0020 fixture](tests/contracts/SW-0020/README.md) passed five groups (temporal/scope, conflict/duplicate, file provenance, supersession/deletion, validation). Added [Sereinwhile.WorldModel.Postgres](src/Sereinwhile.WorldModel.Postgres/Sereinwhile.WorldModel.Postgres.csproj): durable `world_claim`/`world_derived_from` storage with a per-project scope advisory lock, overlapping-value checks, half-open recall, deterministic ordering, supersession, recursive deletion and restart persistence. [The PostgreSQL fixture](tests/contracts/SW-0020-postgres/README.md) passed six groups with restart assertions (temporal/scope, conflict/duplicate, file provenance, supersession/deletion, validation, concurrent writers); negative checks cover future-date supersession, dangling/duplicate derived links and project isolation. Release builds and formats passed; no file watcher/content parser, ranking/graph projection, Living Project UI, Host/API or model is claimed.
- Commit: `516f42a` (in-memory world model; the same commit also carries the quality gate), `87e2889` (durable PostgreSQL world store), `be05010` (supersession/derived-parent hardening).

## SW-0021 — Profile and plugin lifecycle
- Milestone: v0.6
- Priority: P1
- Status: Done (persona/profile/plugin core and durable PostgreSQL store; signed manifests/UI pending)
- Dependencies: SW-0019
- [x] Implementation
- [x] Acceptance: Replace persona without permissions; reviewed plugin protocol and isolation gate.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Profile](src/Sereinwhile.Profile/Sereinwhile.Profile.csproj): owner-approved style-only persona replacement with a permission-subset gate; versioned/scoped profile facts; reviewed plugin manifests with an allowed protocol, 64-hex content hash, owner-approved capabilities; install/enable/disable/revoke lifecycle with one-way revocation; capability authorization only for enabled plugins and declared capabilities. [The SW-0021 fixture](tests/contracts/SW-0021/README.md) passed four groups. Added [Sereinwhile.Profile.Postgres](src/Sereinwhile.Profile.Postgres/Sereinwhile.Profile.Postgres.csproj): durable `profile_persona`/`profile_fact`/`profile_plugin` rows, atomic fact versioning, row-locked plugin transitions, restart persistence and the same permission/protocol/capability gates. [The PostgreSQL fixture](tests/contracts/SW-0021-postgres/README.md) passed four groups with restart assertions and owner/Agent isolation; the approved content hash and protocol version are persisted for audit. Release builds and formats passed; no plugin loading/sandbox, signed manifest, UI or Host/API is claimed.
- Commit: `0810cf6` (profile/plugin core; the same commit also carries the quality gate), `238727e` (durable PostgreSQL profile store), `be05010` (plugin integrity columns).

## SW-0022 — Mind, Journal and Prompt Studio
- Milestone: v0.7
- Priority: P1
- Status: Done (in-memory mind/journal/prompt core; durable studio pending)
- Dependencies: SW-0016, SW-0017
- [x] Implementation
- [x] Acceptance: Real state, version diff, controlled editing and rollback.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Mind](src/Sereinwhile.Mind/Sereinwhile.Mind.csproj): optimistic versioned mind state with history/rollback, scope-bound journal with visibility and log redaction, prompt drafts with SHA-256 hashes, explicit review/activation, supersession, line-level diff and versioned rollback. [The SW-0022 fixture](tests/contracts/SW-0022/README.md) passed five groups. Release build and format passed; no persistence, UI, model call, token counter or Host/API is claimed.
- Commit: `2aba09d`; the same commit also carries the mind/prompt quality gate.

## SW-0023 — Evolution, Skill Studio and Lab
- Milestone: v0.8
- Priority: P1
- Status: Done (reviewed evolution/lab core and durable PostgreSQL store; isolated evaluator pending)
- Dependencies: SW-0020, SW-0022
- [x] Implementation
- [x] Acceptance: Isolated evaluation, reviewed drafts, no automatic install or rule change.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0. Added [Sereinwhile.Evolution](src/Sereinwhile.Evolution/Sereinwhile.Evolution.csproj): draft proposals with kind/rationale/source hash, explicit reviewer approve/reject, idempotent revocation, approved-proposal gating for isolated experiments, running/completed/aborted experiment records with metrics, and scope isolation. There is no apply/install method; completing an experiment leaves the proposal Approved. [The SW-0023 fixture](tests/contracts/SW-0023/README.md) passed four groups. Added [Sereinwhile.Evolution.Postgres](src/Sereinwhile.Evolution.Postgres/Sereinwhile.Evolution.Postgres.csproj): durable proposal and experiment rows with row-locked transitions, approval gating, idempotent revocation, restart persistence and scope isolation. [The PostgreSQL fixture](tests/contracts/SW-0023-postgres/README.md) passed four groups (proposal review/restart, experiment gating/lifecycle, scope/validation, proposal-lock serialization). Release builds and formats passed; no evaluator/sandbox, automatic apply, Host/API or UI is claimed.
- Commit: `71ca5f5` (in-memory evolution core; the same commit also carries the quality gate), `823f30b` (durable PostgreSQL store), `24596ea` (lock contention test).

## SW-0024 — Platform packaging and soak
- Milestone: v0.9
- Priority: P0
- Status: Review (Docker/quality evidence and 300s/1800s/7200s soaks exist; native matrix and license review remain; the owner waived the privacy/license gate for this local product run)
- Dependencies: SW-0018, SW-0023
- [ ] Implementation
- [ ] Acceptance: Native matrix, recovery, long-run tests, privacy and license review.
- Evidence: 2026-12-13. `node tests/contracts/SW-0032/runner.mjs` passed twice on Docker Engine 29.7.2 / Compose v5.5.0: fail-closed bind policy, isolated Compose networking/volumes, clean startup health, real Web page, roster boundary, streamed text/source/usage, persisted conversation, budget settlement, Host-container restart resume, paused/revoked fail-closed behavior, browser request-field rejection, demo status repair and isolated cleanup. The opt-in soak then passed for 300 seconds, 1,800 seconds and 7,200 seconds with the 2-second Dreaming loop enabled; each run removed only its isolated project resources. During the 7,200-second run, five consecutive chat turns also passed with validated usage (12/8, 28 units each). The remote single-owner profile (decision B) then ran on a local HTTPS stack with a self-signed PFX and access token: `/api/health` was open, `/api/roster` returned 401 without the token and 200 with it, the LAN address served health, the Web page loaded through the native Basic prompt, and an authenticated chat turn completed with usage 12/8 and 28 units. An earlier soak attempt hit a transient Docker build failure; a direct `docker build` and `docker compose build` both passed before the successful runs. Not Run: real Windows/Android native matrix, device soak, crash/restart under sustained load and a formal license review (the owner waived the latter for this local run). This is an operational/platform task, not a new backend slice; no completion is claimed.
- Commit: `7246246` (opt-in soak runner), `7798d8c` (300s/1800s evidence), `dc1e7b5` (7200s soak and five chat turns). Docker evidence otherwise remains in the SW-0032 slice.

## SW-0025 — Release readiness
- Milestone: v1.0
- Priority: P0
- Status: Blocked (release/tag requires explicit user authorization; native/accessibility/privacy evidence incomplete)
- Dependencies: SW-0024
- [ ] Implementation
- [ ] Acceptance: Document gates, accessibility and benchmark evidence; tag/release explicitly approved.
- Evidence: The repository quality gate, CHANGELOG and TODO are the current readiness record. A 7,200-second container soak passed. Not Run: native packaging, accessibility evidence, privacy/benchmark sign-off, release notes approval and tag/release. No tag, release or push is authorized in this shift.
- Commit: None; no release action.

## SW-0026 — Commons and optional cloud
- Milestone: v2.0
- Priority: P2
- Status: Blocked (separate product/privacy approval; not part of the local backend MVP)
- Dependencies: SW-0025
- [ ] Implementation
- [ ] Acceptance: Explicit sharing, public-only assets and privacy review; separate product approval.
- Evidence: No Commons/cloud surface is implemented. This is a later optional product requiring explicit sharing/privacy design, public-asset policy and separate user approval; it is not an implicit part of the local single-owner backend and no data-sharing behavior is claimed.
- Commit: None

## SW-0027 — Specify client-to-client application control
- Milestone: Phase 0 architecture decision
- Status: Done (specification)
- Dependencies: None
- Acceptance: Record connection direction, target AI ownership, local grants and verification scenarios.
- Evidence: ADR-0004; Node.js relative-link check over seven changed documents (22 links resolved); `git diff --cached --check`. Runtime scenarios are specified for future implementation.

## SW-0028 — Verify Service egress and target-client control boundary
- Milestone: Phase 0 architecture decision
- Priority: P0
- Status: Done (contract fixture)
- Dependencies: SW-0027
- [x] Implementation
- [x] Acceptance: Encode Service-to-Client/peer-Service rejection and target-client ownership in a deterministic contract fixture. Cover pairing, revocation, pause, disconnect, scope, idempotency and unknown writes.
- Evidence: 2026-12-11, .NET SDK 10.0.300: `dotnet run --project RemoteControlBoundary.csproj -c Release` passed all 7 contract groups; `dotnet format RemoteControlBoundary.csproj --verify-no-changes --no-restore` passed; `git diff --check` passed; local Markdown links passed across 9 changed documents. OpenCode review was Not Run because the automatic permission review did not finish before launch on two attempts. No production network, tunnel, Service or Client integration was exercised.
- Recheck: 2026-12-12, Windows, .NET SDK 10.0.300. OpenCode Yuxi-AVIC Pro review completed. Flash revised replay validation and interrupted-write handling. From [the fixture](tests/contracts/SW-0028/README.md), `dotnet run --project RemoteControlBoundary.csproj -c Release --no-restore` passed 7 groups including the new cases. `dotnet format RemoteControlBoundary.csproj --verify-no-changes --no-restore` passed. No live integration.
- Commit: `git log --diff-filter=A --format=%h -- tests/contracts/SW-0028/Program.cs`

## SW-0031 — Configured model provider adapter
- Milestone: MVP
- Priority: P0
- Status: Done (provider adapter, durable ledger and receipt-only recovery)
- Dependencies: SW-0007, SW-0009, SW-0013
- [x] Implementation
- [x] Acceptance: Integrate one user-configured provider/model through a typed adapter; support streaming, deadlines/cancellation and typed failures; keep credentials out of prompts, logs and exports; cover timeout, cancellation, malformed usage and provider errors with synthetic HTTP fixtures; hold one policy session through authorization, budget reservation, `BeginExecution`, provider work, durable provider-validated usage receipt persistence and settlement; settle and recover only from the stored receipt, never caller-constructed usage; prove hard budget usage stays bounded across concurrent requests and process restart with missing receipts leaving the reservation in flight. No live paid call by default.
- Evidence: 2026-12-12, Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18.6, Node 24.13.0. [Implementation, design adjustment, transaction boundaries and reproduction](tests/contracts/SW-0031/README.md). Release builds passed with 0 warnings and 0 errors for Policy, ControlPlane, ModelProvider, Persistence and the SW-0031 fixture. All seven `dotnet format ... --verify-no-changes --no-restore` checks and `git diff --check` passed. The disposable-cluster runner passed migrations, policy restore negative cases, synthetic HTTP streaming and usage (including reasoning-only and interleaved `reasoning_content` that is never surfaced as visible answer text), HTTP 500/401, malformed usage, caller cancellation, one-policy-session settlement with audit order, receipt idempotency and conflict, missing-usage retention with no receipt, deadline retention, caller-cancellation retention, six-way concurrent reservation bounding under a 500-unit limit (2 completed, 4 denied), missing-route denial, credential-in-prompt rejection, Agent export/table secret scans, and real PostgreSQL restart recovery: one receipt-backed in-flight reservation settled idempotently from the stored receipt despite a changed route price and the original price snapshot preserved; one receiptless in-flight reservation was refused with typed `UsageReceiptMissing` and remained held. The SW-0009 policy regression passed all 6 groups after the optional restore/checkpoint addition; the SW-0013 control-plane fixture passed its seed groups and restart verification on the same additive migrations. NuGet `--vulnerable --include-transitive` reported no vulnerable packages for Policy, ControlPlane, ModelProvider, Persistence or the fixture. Offline `npm ci` from the pinned web-probe lockfile followed by `node scripts/quality.mjs` passed. No live provider or external network call, paid request, chat UI, Host composition, Docker file, scheduler, tool execution or cognition loop is claimed. Production endpoint, price and credential values remain trusted host configuration; the fixture uses synthetic HTTP and a disposable loopback PostgreSQL cluster. Not Run: live provider capability/pricing probe or paid call, multi-node or multi-database budget coordination, UI/native/desktop checks, soak/benchmark, and Host/Docker/scheduler/tool integration (out of scope).
- Commit: `500434c`

## SW-0032 — Docker application composition
- Milestone: MVP
- Priority: P0
- Status: Review (implemented and tested; committed locally)
- Dependencies: SW-0013, SW-0017, SW-0031
- [x] Implementation
- [x] Acceptance: A clean local Docker start serves the real Web chat and Host with persistent database state; smoke-test setup, configured mock-provider chat, restart/resume, budget visibility and paused/revoked Agent fail-closed behavior. Bind only to the explicitly configured local interface by default; no live provider call in CI. Browser-side create/pause/revoke controls are not claimed.
- Evidence: 2026-12-13, Windows, Docker Engine 29.7.2, Docker Compose v5.5.0, .NET SDK 11.0.101 targeting net10.0, Node 24.13.0, npm 11.6.2, PostgreSQL 18.6 container. [Operator guide, design limits and commands](tests/contracts/SW-0032/README.md). A default `docker compose up -d --build` served the real built Web chat and Host at `http://127.0.0.1:5217/`; `/api/health` returned `{"status":"ok"}`, the page title was `Sereinwhile`, and the roster contained the four demo Agents plus the revoked seed. `node tests/contracts/SW-0032/runner.mjs` passed the fail-closed Host bind policy, Compose definition (only the Host port published to `127.0.0.1`; PostgreSQL and provider unpublished; named volume; internal plus host-only edge network), clean startup health, real page, owner-scoped roster without route or credential values, streamed synthetic text/source/usage, persisted conversation, settled budget, resume after a Host-container restart, paused-Agent failure, revoked-Agent failure and browser request-field rejection; it removed only its isolated project's containers, images, networks and named volume. The Docker-unavailable path was exercised with a temporary invalid `DOCKER_HOST`; the runner printed `NOT RUN` and exited 0 without claiming a pass. `dotnet run --project tests/contracts/SW-0032/HostBindChecks.csproj -c Release` passed 15 checks. `dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release` passed with 0 warnings and 0 errors; all `dotnet format ... --verify-no-changes --no-restore` checks passed for Host, Persistence and the fixture. `node scripts/quality.mjs`, `npm --prefix src/Sereinwhile.MobileWeb audit --audit-level=high` (0 vulnerabilities), NuGet `--vulnerable --include-transitive` (no vulnerable packages for Host, Persistence or the fixture), `node tests/contracts/SW-0017/runner.mjs`, `node tests/contracts/SW-0017/browser.mjs` (40 cases plus interaction checks) and `git diff --check` passed. The SW-0017 public chat contracts and default loopback boundary are preserved; the container wildcard bind is an explicit narrow opt-in and Compose publishes to a loopback host interface by default. EF migrations now pin the history table to `public.__EFMigrationsHistory` so a database user named `sereinwhile` cannot move it into the `sereinwhile` schema on a second start. Not Run: live provider or paid call, host authentication/TLS/origin-CSRF or multi-user authorization, native MAUI/WebView, real OS IME/keyboard, screen reader, high-contrast/200% zoom, multi-node budget coordination, soak/benchmark, manual visual browser inspection; the SW-0006 fixture-mode matrix was not rerun in this pass (the real-mode SW-0017 browser matrix passed). The default stack was started for user inspection at `http://127.0.0.1:5217/`; stop it with `docker compose down`.
- Recheck: 2026-12-13, Windows, .NET SDK 11.0.101, Node 24.13.0. Restored the original `2030-12-31T23:59:59Z` demo grant default to avoid changing the idempotent create payload on an existing volume; documented the expiry-change recovery path. Added LF rules for `*.yaml`, `Dockerfile`, `*.sh` and `*.ps1`; made the non-Docker runner report `Not Run` instead of a pass when the .NET SDK or Compose CLI is missing; passed every interpolated Compose variable explicitly to the definition check. `dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release` passed with 0 warnings and 0 errors; Host/Persistence format checks passed; `dotnet run --project tests/contracts/SW-0032/HostBindChecks.csproj -c Release` passed 15 checks; `node tests/contracts/SW-0032/runner.mjs` passed the non-Docker bind and Compose checks and printed `Not Run` for the Docker runtime phase because Docker Desktop was unavailable; `node scripts/quality.mjs` passed. Not Run: Docker runtime smoke, pause/revoke control actions (only already-paused/revoked seeds are exercised), live provider, host authentication/TLS/origin-CSRF, native MAUI/WebView, real OS IME/keyboard, screen reader, high-contrast/200% zoom, soak/benchmark.
- Docker recheck: 2026-12-13 01:35, Windows, Docker Engine 29.7.2, Compose v5.5.0. `node tests/contracts/SW-0032/runner.mjs` on `feature/SW-0034-integration` passed the non-Docker checks and the full isolated Docker runtime smoke: clean Compose startup health, real built Web page, owner-scoped roster without route/credential values, budget visibility, streamed synthetic text/source/usage, persisted conversation, settled budget, Host-container restart resume, paused/revoked fail-closed behavior and browser request-field rejection; only the isolated project's containers, network and named volume were removed. This also exercised the SW-0035 migration. The demo bootstrap applies a seed status while the Agent is still at version 1, so a crash after create but before the status write is repaired on the next boot, while a host/user pause, resume or revoke bumps the version and is not overwritten by a later demo restart. The Docker runner now simulates both cases (Paused v1 -> repaired Available; Paused v2 -> preserved). After `b2d1cb9`, `3f981c2` and the version-1/v2 Docker checks, the full isolated Docker smoke passed. The Host restart policy is now `on-failure:5` instead of an infinite loop, and the Host/PostgreSQL stop grace periods are 30 seconds (provider 10 seconds) so in-flight streams get a bounded shutdown window. Not Run: browser screenshot matrix in this pass, pause/revoke control actions (only paused/revoked seeds), live provider, auth/TLS, native WebView/MAUI, real OS IME/keyboard, screen reader, high-contrast/200% zoom, soak/benchmark.
- Commit: `0954b77`; bootstrap repair `3f981c2`

## SW-0033 — Define the first usable chat MVP
- Milestone: MVP planning
- Priority: P0
- Status: Done
- Dependencies: SW-0003, SW-0008, SW-0009
- [x] Implementation
- [x] Acceptance: Define a user-verifiable MVP exit, order the required Agent/model/chat/Docker slices, record non-goals, and capture the user-provided OpenMausBot interaction reference without copying its implementation.
- Evidence: 2026-12-12. `TODO.md` now describes the local single-user chat outcome, persisted conversation recovery, host-side secret boundary, capability/budget gate, pause/revoke controls, implementation order, and post-MVP autonomy boundary. It records Agent roster, per-Agent model selection, conversation-first navigation, and visible streaming/activity as reference points. No source UI or feature completion is claimed.
- Commit: `9809b2e`

## SW-0034 — Integrate the MVP branches
- Milestone: MVP integration
- Priority: P0
- Status: Review (integrated locally; main merge not authorized)
- Dependencies: SW-0032, SW-0004, SW-0005
- [x] Implementation
- [x] Acceptance: Create one integration branch from the committed SW-0032 chat/Docker base; include the SW-0004 licensing decision and the SW-0005 MAUI probe; keep SW-0029 and SW-0030 as archived historical branches rather than merging incompatible Host/preview paths; reconcile TODO/CHANGELOG/README/DECISIONS; run the relevant build and non-Docker contract gates.
- Evidence: 2026-12-13. Created `feature/SW-0034-integration` from `9ec4f47`; cherry-picked the SW-0004 license decision as `3dfa0e3` and the SW-0005 probe as `d20d500`. SW-0029 and SW-0030 remain on their own branches; neither is merged into this branch. `USER_ATTENTION.md` records the user-facing decisions, pending approvals and Not Run items. Gates: `dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release` passed with 0 warnings/0 errors; Host and Persistence `dotnet format --verify-no-changes` passed; `dotnet run --project tests/contracts/SW-0032/HostBindChecks.csproj -c Release` passed 15/15; `node tests/contracts/SW-0017/runner.mjs` passed all seed and restart groups; `node tests/contracts/SW-0032/runner.mjs` initially passed the non-Docker bind and Compose checks and printed `Not Run` for Docker runtime because the daemon was unavailable; after Docker Desktop started, the same runner passed the full isolated Docker runtime smoke on this branch (including SW-0035's migration); `node tests/contracts/SW-0017/browser.mjs` passed 40 matrix cases plus the request boundary and Host-restart resume; `node scripts/quality.mjs` passed after adding Host/Admin builds and format checks for the backend projects. Not Run: native WebView/MAUI, live provider, auth/TLS, screen reader/high-contrast/200% zoom.
- Commit: `0d05848`

## SW-0035 — Serialize chat turns and bind idempotency
- Milestone: MVP
- Priority: P0
- Status: Review (implemented and tested; committed locally)
- Dependencies: SW-0017
- [x] Implementation
- [x] Acceptance: At most one pending turn may exist per conversation; an upgrade from the previous migration cleans pre-existing duplicate Pending turns deterministically before creating the index; the turn lock is acquired before the idempotency lookup; history is rebuilt after the lock so a just-completed turn is in the model context; a second different idempotency key returns `TurnInProgress`; reusing a key with different user text returns `IdempotencyConflict` and makes no provider call; a pending same-key retry reports `UserMessagePersisted=true`; a stale pending turn reports `ReservationRetained` only when the durable budget reservation is actually `Active`; a settled empty completion is not reported as retained; reservation recording rejects missing/non-pending turns; failure and completion use conditional `Pending` updates so a concurrent terminal write wins; the behavior is covered by deterministic PostgreSQL checks.
- Evidence: 2026-12-13. Added a transaction-scoped PostgreSQL advisory lock and a partial unique index `chat_turn_one_pending_uidx` to serialize turn starts per owner/conversation; added payload binding against the stored user message in `ChatStore.BeginTurnAsync` and the completed-turn replay path; changed startup stale-turn recovery to derive `reservation_retained` from `budget_reservation.state = 'Active'` instead of a non-null id. The migration pre-cleans duplicate Pending turns (newest survives, older rows become `Failed`/`Interrupted` with ledger-derived retention) before creating the index. The lock now precedes the idempotency lookup; `ChatService` re-reads history after `BeginTurn` and excludes the new user message; a settled empty completion reports `ReservationRetained=false`; `RecordReservationAsync` rejects missing/non-pending turns and reservation-id switches; `CompleteTurnAsync` uses a conditional `Pending` update; pending same-key retries report the persisted message and held reservation. `dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release` passed with 0 warnings/0 errors; Chat/Persistence/SW-0017 format checks passed; `node tests/contracts/SW-0017/runner.mjs` passed the upgrade fixture, same-key lock race, post-lock history race (anchor and current input exactly once), store guards including a missing turn, pending/cancelled retry assertions, the empty completion's own Settled ledger check, deterministic row-lock interleavers proving the conditional completion and failure guards, and all seed/restart groups; the SW-0032 Docker runtime smoke passed after the related Host changes, exercising the new migration, and `node tests/contracts/SW-0017/browser.mjs` passed 40 matrix cases plus the request boundary and Host-restart resume. Not Run: live provider, failure injection between settlement commit and chat completion (the open P0).
- Commit: `64d42d7`; upgrade fix `e5ea585`; concurrency/retention fixes `89b2f6e`, `97fa1b6`, `2dbefbd`, `6830e4e`, `9cf9790`, `a4b505d`

## SW-0036 — Host-side Agent admin CLI
- Milestone: MVP
- Priority: P0
- Status: Review (implemented and tested; committed locally)
- Dependencies: SW-0013
- [x] Implementation
- [x] Acceptance: A host-side CLI can list, create, show, export, audit, configure, pause, resume and revoke one owner's Agents; a read-only `recovery` report runs before migrations, is owner-scoped, uses one repeatable-read snapshot, lists active budget reservations, non-completed turns with a reservation id, and settled reservations without a completed chat turn whose assistant message is stored; the secret key name is never a credential value; budget and grant allocation are explicit; no unauthenticated HTTP admin surface is added; a disposable PostgreSQL fixture proves the happy path, idempotent replay, stale-version rejection, second-owner isolation, the unmigrated-database error and the populated recovery groups.
- Evidence: 2026-12-13. Added `src/Sereinwhile.Admin` and the `AgentControlService.ListAgentsAsync` read boundary. `dotnet build src/Sereinwhile.Admin/Sereinwhile.Admin.csproj -c Release` passed with 0 warnings/0 errors. `node tests/contracts/SW-0036/runner.mjs` passed with a disposable PostgreSQL 18 cluster: empty roster, empty recovery report, unmigrated database fails closed with `StoreUnavailable` before migration, create (Paused v1), list, show, resume (v2), configure (v3), pause (v4), idempotent pause replay, resume (v5), revoke (v6), export without credential value, audit, stale-version rejection, and a populated recovery fixture (active reservation, pending turn bound to it, settled orphan, completed control with a stored assistant message, a completed turn whose assistant message is missing that must still be reported, and a second owner whose reservation and turn must not leak). The recovery report is read-only and reports the three diagnostic groups; it is not an automatic settlement or repair path. A second available-Agent path now runs `dreaming --agent`: it applies the embedded memory/scheduler schemas, configures the scheduler budget, enqueues a durable task and runs the one-pass worker; the runner passed empty, created (one summary, checkpoint) and idempotent repeat runs. No provider/network call; no credential value printed. Not Run: HTTP admin API, browser UI, live provider.
- Commit: `b36f2ee`; recovery report `613d385`, populated fixture `95e3c76`/`0d3928d`, scoped isolation `2c3afd9`, dreaming command `596ef03`

## SW-0038 — Durable outbox consumer
- Milestone: Post-MVP
- Priority: P0
- Status: Done (idempotent producer and transactional consumer; EF/Host migration pending)
- Dependencies: SW-0008
- [x] Implementation
- [x] Acceptance: claim with SKIP LOCKED, duplicate delivery dedupe, handler rollback/retry, receipt/effect/ack atomicity and concurrent-consumer tests.
- Evidence: 2026-12-13, Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18. Added [Sereinwhile.Outbox](src/Sereinwhile.Outbox/Sereinwhile.Outbox.csproj) over the SW-0008 outbox/receipt/effect SQL: `FOR UPDATE SKIP LOCKED` claims, per-consumer receipts, idempotent projection effects, receipt/effect/ack in one transaction, handler rollback/retry and typed outcomes. Added `PostgresOutboxWriter` and the embedded idempotent schema resource: it validates tenant/event ids, type and bounded JSON, inserts with `ON CONFLICT (event_id) DO NOTHING`, returns the existing envelope for a repeated id and never marks an event processed. The [SW-0038 runner](tests/contracts/SW-0038/README.md) passed producer write/duplicate/validation, processing, redelivery skip without a handler call, handler failure/retry, concurrent consumers and invalid effect keys. `node scripts/quality.mjs` passed, including the Outbox Release build and format checks. Known limits: the schema is SW-0008 test SQL, not an EF migration; the producer commits its outbox insert in its own transaction and no same-transaction state/outbox writer is exposed; no retry scheduler, dead-letter queue, telemetry, HTTP or external handler is claimed; the handler runs inside the transaction and external effects need their own idempotency.
- Commit: `861ae04` (consumer), `afea3e6` (producer).

## SW-0037 — Durable completion draft and startup recovery
- Milestone: MVP
- Priority: P0
- Status: Done (Option A merged into local `main`; residual windows documented)
- Dependencies: SW-0035
- [x] Implementation
- [x] Acceptance: A settled assistant completion is durably staged before the chat turn write; draft save requires a Pending owner/Agent/conversation-matching turn; a finalize failure leaves the turn Pending with the draft intact; the stale sweep preserves drafted turns; Host startup retries transient failures and completes Pending drafts at most once, removes drafts for matching Completed turns, and reports terminal/mismatched/corrupt drafts without overwriting them; a recorded reservation must be Settled/Released; draft sources are revalidated; the Admin report tolerates a previous schema and lists owner-scoped drafts; the residual windows are documented.
- Evidence: 2026-12-13 implementation; 2026-12-14 integration and hardening. Added `chat_completion_draft` (migration `20261213013211_AddCompletionDrafts`), draft save/delete/recovery store methods, ChatService staging and failure handling, draft-aware stale sweep, Host startup recovery before the sweep, and the Admin draft group. Merged via `8987c56`; the follow-up fix records a draft-save failure as a typed error and surfaces it when direct finalization also fails. On the merged+fixed tree, `node scripts/quality.mjs` passed; `node tests/contracts/SW-0017/runner.mjs` passed including the new failure-injection test and all draft/recovery/restart groups; `node tests/contracts/SW-0017/browser.mjs` passed 40 matrix cases plus interaction, request-boundary and Host-restart resume checks; `node tests/contracts/SW-0036/runner.mjs` passed with the draft report group; `node tests/contracts/SW-0032/runner.mjs` passed with Docker Engine 29.7.2, Compose v5.5.0 and the Host-container startup draft-recovery phase. Residual windows are documented in [P0-ATOMICITY.md](P0-ATOMICITY.md). Not Run: a real process kill between settlement commit and draft write; a live long-running Host recovery trigger.
- Commit: `227db5a`; review hardening `923139f`; docs `26206c6`; Admin group rename `794f0e1`; integration merge `8987c56`

## SW-0039 — Real model configuration and packaged Admin CLI
- Milestone: MVP
- Priority: P0
- Status: Done (local Compose real-provider path verified; reasoning-effort/image-input deferred)
- Dependencies: SW-0031, SW-0032, SW-0036
- [x] Implementation
- [x] Acceptance: Compose maps `AI_BASEURL`/`AI_MODEL`/`AI_APIKEY` into the Host route without leaking the credential to the browser or database; the Admin CLI is packaged in the Host image; an existing demo volume can be reconfigured without data loss; one real streamed chat turn settles usage and budget and resumes after Host restart.
- Evidence: 2026-12-14. `compose.yaml` maps `AI_*` with synthetic fallback for isolated tests, `Dockerfile` publishes `/app/admin`, and `HostBootstrap` tolerates the create-fingerprint `IdempotencyConflict` when an existing demo Agent row is present after a route change. Existing demo Agents were reconfigured in the running volume with `docker compose exec -T host dotnet /app/admin/Sereinwhile.Admin.dll configure`. Real `deepseek-flash` smoke on the Compose stack: memory fact injected, streaming `accepted/started/delta/completed`, usage 92/32 settled 156 units, budget settled increased, Host restart preserved the conversation and a resumed turn returned the persisted codeword, paused/revoked fail-closed, Admin `recovery` empty. Not Run: full regression matrix; `AI_EFFORT` and `AI_MODEL_IMGINPUT` are not yet supported by the text adapter.
- Commit: `c361d5c`

## Backlog
- Decide the host authentication/identity binding that supplies `owner_user_id` before the control plane is exposed beyond the local trusted host. SW-0017 is loopback-only and rejects non-loopback binding; broader exposure also needs TLS, origin/CSRF protection, per-route authorization, rate limiting and a multi-user data review.
- Emit control-plane state changes to the durable outbox/event path once a consumer is authorized; SW-0013 commits state, receipts and audit only.
- Evaluate embedding/reranking providers; decide exact model/versions.
- Decide plugin IPC and sandbox after threat review.
- Determine product logo and Chinese name; verify trademarks.
- Request explicit professional UI component exceptions only when needed.
