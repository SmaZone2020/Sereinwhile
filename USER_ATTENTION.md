# User attention and pending decisions

Last updated: 2026-12-15 (SW-0074 local release candidate committed at 9d3f421; supervisor verified)
Updated by: Round 17 implementation; verified and committed by supervisor

## SW-0074 public release candidate v0.1.0-rc.1 (2026-12-15)

Status: **Local release candidate committed on `main` at `9d3f421`; supervisor
re-ran quality and release-check in the repository and in a clean detached
worktree after `npm ci`. Docker daemon was unavailable so the local image build
and SW-0032 Docker runtime smoke are Not Run. No Git tag, push, image publish or
public release occurred; each requires explicit owner authorization.**

- **Release identity/artifacts:** `VERSION` = `0.1.0-rc.1` (independent of the
  v0.3.0 design archive); Dockerfile `ARG VERSION=0.1.0-rc.1` + OCI
  title/description/version/Apache-2.0 labels; compose Host image
  `sereinwhile-host:0.1.0-rc.1` with `VERSION` build arg; `.dockerignore` also
  excludes `.env.*` and `certs`; documented local image build. Bilingual
  README/quickstart rewritten for the web-first single-owner product state;
  `docs/releases/v0.1.0-rc.1.md` release notes; `CHANGELOG.md` consolidated to
  `## 0.1.0-rc.1 — 2026-12-15`; SECURITY/CONTRIBUTING/issue+PR templates;
  NOTICE/ASSET_LICENSES/DECISIONS/DESIGN/TYPOGRAPHY/profiles README reflect the
  2026-12-15 owner confirmations (vivo Sans family reference/no binary; avatar
  user-provided with copyright remaining owner/user); API_CONTRACT/
  DATABASE_SCHEMA (migration catalog 1–18, SW-0072 routes)/WEB_CLIENT/
  ARCHITECTURE/ROADMAP/VALIDATION synced; deterministic
  `tests/contracts/SW-0074/release-check.mjs` added.
- **Verification record (actual local results, 2026-12-15):**
  - `node scripts/quality.mjs` — passed (`[quality] all checks passed`; 51 pinned
    beUI files, 37 locale sections/2011 leaf keys, 24 contrast checks, 6 asset
    budgets JS 1,162,840/303,108 B raw/gzip, CSS 47,258/10,030 B, total
    1,210,636 B).
  - `node scripts/backend-contracts.mjs` with
    `PG_BIN=C:\Program Files\PostgreSQL\18\bin` — passed SW-0058/0057/0056/0055
    (291.1s).
  - `node tests/contracts/SW-0032/runner.mjs` — non-Docker Host bind/bootstrap
    and Compose default/dev checks passed; Docker runtime smoke **NOT RUN**
    (daemon unavailable: `npipe:////./pipe/dockerDesktopLinuxEngine` missing).
    `docker compose config` (default + dev) passed with Host image
    `sereinwhile-host:0.1.0-rc.1`, `VERSION=0.1.0-rc.1`, default auth and dev
    override verified; Docker Compose CLI v5.5.0.
  - `py -3 tests/spikes/SW-0060/verify.py` passed 0 failures (11 screenshots);
    `py -3 tests/spikes/SW-0006/verify.py` passed 64 cases 0 failures (67).
  - `node tests/contracts/SW-0017/browser.mjs` passed on attempt 3 (40 matrix
    cases + interaction 0 failures, request boundary, resume after Host
    restart; 45 screenshots verified/refreshed, 8 bytes changed); attempt 1
    timed out in matrix at 600s, attempt 2 passed matrix then hit the documented
    intermittent resume timing failure.
  - `node tests/contracts/SW-0061/runner.mjs` passed on attempt 3 (matrix 0
    failures, 5 high-effort image requests, persisted image history after Host
    restart; 17 screenshots refreshed); earlier attempts hit documented
    timing-sensitive effort focus/menu and attachment-validation flakes; no app
    code changed.
  - `node tests/contracts/SW-0065/runner.mjs` passed on attempt 3 after updating
    two stale verify assertions in `tests/contracts/SW-0065/verify.py` to match
    SW-0072's versioned rich Radar payloads (`allowedSourceIds`/`searchTerms`,
    `expectedVersion` on opt-in/pause); attempts 1–2 failed those assertions;
    31 screenshots refreshed.
  - `SW-0062` all phases (34 screenshots), `SW-0063` main+loops (27), `SW-0064`
    main+empty (37), `SW-0070` all phases (16), `SW-0071` all (36), `SW-0072`
    all (19 screenshots/15 changed), `SW-0073` all (11/10 changed; API soak 30
    iterations/120 requests p95 572.4 ms max 690.0 ms, profile_fact rows 1;
    initial load 241.3 ms, 7 initial API requests, 125 initial/275 peak DOM,
    0 listener/interval/DOM-cycle growth), `SW-0075` all (22) — all passed.
  - `node tests/contracts/SW-0074/release-check.mjs` passed 32 checks;
    `git diff --check` clean (LF→CRLF advisories only); no tracked or untracked
    DEBUG captures/`__pycache__`/`.pyc`/`bin`/`obj`/`.env`/certs artifacts.
- **How to run gates:**
  ```powershell
  npm --prefix tests/spikes/SW-0001/web ci --ignore-scripts --no-fund --no-audit
  npm --prefix src/Sereinwhile.MobileWeb ci --ignore-scripts --no-fund --no-audit
  node scripts/quality.mjs
  $env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
  node scripts/backend-contracts.mjs
  node tests/contracts/SW-0074/release-check.mjs
  # browser suites: node tests/contracts/SW-00xx/runner.mjs (or browser.mjs);
  # SW-0060/SW-0006 need `npm --prefix src/Sereinwhile.MobileWeb run preview -- --host 127.0.0.1 --port 4174 --strictPort`
  # then `py -3 tests/spikes/SW-0060/verify.py` and `py -3 tests/spikes/SW-0006/verify.py`
  ```
- **Not Run:** Docker local image build/image ID/size and SW-0032 Docker runtime
  smoke (daemon unavailable), native MAUI/WebView shells/bridges, real OS
  keyboard/IME, physical safe areas/rotation/touch, actual screen readers,
  OS high-contrast, native 200% zoom, Firefox/WebKit/Safari, live/paid provider
  calls, real multi-hour soak, and supervisor post-commit clean-worktree gate.
  Existing dev stack, untracked `.env`/`certs/` and volumes were untouched; no
  live/external calls, Git identity changes or tag/push/publish actions occurred.
- **Pending owner actions:** supervisor review and atomic local commit
  (`Refs: SW-0074`); separate explicit owner authorization before creating the
  annotated `v0.1.0-rc.1` tag, pushing, publishing container images
  (`sereinwhile-host:0.1.0-rc.1`) or issuing a public release. Details:
  `docs/releases/v0.1.0-rc.1.md`, `tests/contracts/SW-0074/README.md`, `TODO.md`.

## SW-0073 browser accessibility, localization and performance/soak hardening (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0073/runner.mjs` (API
soak + browser accessibility/localization/performance checks passed). No
Git identity change, `.env`/`certs/` edit, Docker volume destruction,
live/paid calls or SW-0074 release packaging touched. **Scope decision:**
v0.1's supported and validated UI surface is the Host-served **Web browser**.
Production native MAUI/WebView shells (Windows/macOS/Android/iOS) and native
bridges are **Not Implemented / Not Run** in this
web-first slice; no native release claim is made. Real OS keyboard/IME, physical
safe areas/rotation/touch devices, actual screen readers, OS high-contrast
modes and native 200% zoom are explicitly **Not Run**.

- **Accessibility (web):** boot loading/error states now expose `main`/`h1`
  landmarks; setup/login/chat carry `aria-busy`/error semantics; all visible
  controls have accessible names and every owner view has `main`/heading/nav
  landmarks; shared `app/useConfirmationKeys.ts` moves confirmation focus to
  Cancel and handles Escape on Control center revoke, Workspace write/revoke/
  execute, Communication policy, Memory, World, Evolution, Tools, Tasks,
  Plugins, Prompt Studio and Skill Studio confirmations; keyboard focus-visible
  ring verified; mobile nav and app-owned actions >=44px; official Prompt
  Input internal send/stop 32px and Switch 28px track height remain unchanged
  component gaps; skip-to-main omitted because beUI has no official Skip Link
  and a custom focus-visible anchor is blocked by component policy; layout
  switches dynamically on the 767px media query when no explicit `layout` query
  is given (zoom/reflow); `@media (forced-colors: active)` global CSS disables
  ambient background while preserving system Highlight focus and token borders;
  reduced-motion rules verified. No vendor edits; 51 pinned files unchanged;
  no new icons/exceptions/direct lucide imports.
- **Localization:** `config/locales.json`; strict en/zh-CN parity, empty value,
  placeholder, duplicate-key and 1483 static `locale.*` reference checks in
  `tests/spikes/SW-0060/check-foundation.mjs`; fixed untranslated Plugins
  runtime/codeLoaded/confirm accessible names, Prompt/Skill version prefix,
  Workspace root state/operations/stat kind/timeout/truncated booleans;
  browser-language detection + `?lang=en|zh-CN` + `html[lang]`/`data-locale`
  verified in browser.
- **Performance/soak budgets:** `config/performance-budgets.json`; asset
  ceilings checked against built dist (js 1,162,840 raw / 303,108 gzip B; css
  47,258/10,030 B; total 1,210,636 B); new `tests/contracts/SW-0073/` runner
  (disposable PostgreSQL + loopback synthetic provider + real Host + Playwright
  Chromium; 11 bounded screenshots, no DEBUG captures). Observed final run:
  initial load ~96 ms, 7 initial API requests, 125 initial/275 peak DOM nodes,
  max 3 API requests per view switch, 0 DOM/listener/interval growth, API soak
  30 iterations/120 requests p95 344 ms max 396 ms, `profile_fact` row count 1.
- **Evidence commands:** `node scripts/quality.mjs` passed (24 contrast checks,
  51 pinned files, 37 locale sections / 2011 leaf keys, asset budgets);
  `PG_BIN=... node tests/contracts/SW-0073/runner.mjs` passed all phases;
  `node tests/contracts/SW-0072/runner.mjs` passed all phases (19 SW-0072
  screenshots refreshed); `node tests/contracts/SW-0017/runner.mjs` passed;
  `node tests/contracts/SW-0017/browser.mjs` passed on rerun after documented
  resume timing flake (45 SW-0017 screenshots refreshed); SW-0060 browser verify
  passed after aligning stale expected tokens to approved-v1 (SW-0060
  screenshots refreshed); SW-0006 fixture matrix passed 64 cases/0 failures
  (67 SW-0006 baselines refreshed).
- **Not Run:** native shells/bridges, real OS IME/keyboard, physical safe areas/
  rotation/touch devices, actual screen readers, OS high-contrast, native 200%
  zoom, Firefox/WebKit, Docker/SW-0032, live/paid calls, real multi-hour soak,
  SW-0074 release packaging and refresh of remaining browser screenshot suites.
  Browser emulation/automation is not native validation. Details in
  `tests/contracts/SW-0073/README.md`, `docs/platform/PLATFORM_MATRIX.md` and
  `docs/design-system/VISUAL_TESTING.md`.
- **Supervisor attention:** review the web-first platform reporting, new
  SW-0073 runner/configs/screenshots, refreshed SW-0017/SW-0072 baselines,
  locale/budget static checks and commit atomically with `Refs: SW-0073` after
  re-running gates. SW-0074 will refresh all remaining screenshot baselines.

## SW-0072 communication, richer Radar and workspace operations (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0072/runner.mjs`
(all deterministic C#/backend/restart/browser phases passed, 19 screenshots).
No Git identity change, `.env`/`certs/` edit, Docker volume destruction,
live/paid/external call or background loop was added.

- **Migration 18 (`communication-workspace-radar`, `0009-communication-workspace-radar.sql`):**
  adds `communication_policy`, `communication_evaluation`,
  `communication_receipt`, `local_notification`, `workspace_root` and
  `workspace_grant`; extends `radar_topic` with `allowed_source_ids`,
  `search_terms` and `version`; extends `host_audit_event` categories with
  `communication`/`workspace`. Existing migrations untouched; SW-0056/SW-0057
  expected catalog counts are now 18.
- **Communication:** owner-authenticated/audited policy GET/PUT (default off,
  timezone/quiet hours/daily limit/interval/value/local-inbox allowlist/muted
  topics, optimistic version), evaluate endpoint reusing deterministic
  `InboxService` evaluation with durable receipt history, durable evaluation
  log, explicit `local-inbox` channel writing only an in-app
  `local_notification` + `Delivered` receipt (no OS popup, focus theft or
  network), notification list/read, evaluations/receipts list, duplicate/
  default-off/paused/revoked/unauthorized-channel suppression and deferral.
  No background communication loop is implemented; evaluation is explicitly
  triggered and policy default-off.
- **Radar:** reviewed source catalog endpoint, per-topic bounded source ids and
  search terms, owner-auth guards, versioned update/opt-in (409 conflict),
  audit update, explicit `SEREINWHILE_RADAR_ALLOW_LOOPBACK=1` dev/test opt-in
  for loopback HTTP feeds only; HTTPS/allowlist/Host loop/per-Agent autonomy/
  Available/opt-in gating remains. Browser never fetches sources.
- **Workspace:** owner root registration/update/revoke and owner/Agent grant
  issue/revoke (subset prefixes/operations, optional bounded expiry, optimistic
  version, required audit), real read/list/stat/atomic UTF-8 write (64 KiB,
  expected SHA-256 overwrite guard) and authorization-backed allowlisted
  Execute via strict `SEREINWHILE_WORKSPACE_COMMANDS_FILE` (no shell, cleared
  env, cwd/prefix/link rechecks, timeout/output caps; unavailable typed error
  when unconfigured). Evidence: real path rechecks reject symlinks/junctions/
  reparse points in any segment plus traversal/absolute/control/NUL/out-of-
  prefix/secret names/expired/revoked/state/wrong-Agent with no side effects;
  every operation audited fail-closed when audit storage is unavailable.
  Remaining risk: path rechecks are not an OS handle-relative race-free
  primitive (future native Device Runtime); writes are text-only, with no
  delete/rename/directory-creation/streaming.
- **UI:** Inbox adds communication policy/local notifications; Radar adds
  reviewed source catalog + source ids/search terms create/edit/opt-in;
  Workspace view (desktop sidebar + mobile overflow, six bottom-nav targets
  unchanged) covers roots/grants/list/read/write-confirm/execute-confirm/revoke
  with explicit permission/denial/loading/empty/error/offline/zh-CN states.
  Existing 51 pinned beUI components only; no vendor/pin/exception changes.
- **Evidence:** `node tests/contracts/SW-0072/runner.mjs` with `PG_BIN` passed
  all phases (C# deterministic checks, disposable-PostgreSQL/loopback fixtures/
  restart/secret scans, browser E2E with 19 screenshots under
  `tests/contracts/SW-0072/screenshots/` using system Chrome fallback because
  Python Playwright browser binary is absent); SW-0056, SW-0057, SW-0058,
  SW-0017 and SW-0014-postgres runners passed; `node scripts/quality.mjs`
  passed. Not Run: existing browser suites SW-0062/0063/0064/0065/0070/0071/
  0075/SW-0017 browser/SW-0061 (same Playwright binary blocker; intentional
  nav screenshot baselines may need refresh), native shells/real OS keyboard-
  IME/physical safe areas/screen reader/high-contrast/200% zoom, Docker/
  SW-0032, live/paid calls, release packaging. Details in
  `tests/contracts/SW-0072/README.md`.

## SW-0071 plugins, Mind/Journal/Prompt Studio, Skill Studio and Lab (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0071/runner.mjs` (all
backend + UI phases passed). No live/paid/external call, Git identity change,
`.env`/`certs/` edit or Docker volume destruction was made.

- **Migration 17 (`plugins-studios`, `0008-studios-plugins.sql`):** adds `plugin_record` (owner-scoped metadata-only manifests), `mind_snapshot`, `mind_journal_entry`, `prompt_version`, `skill_record` and `lab_evaluation_run` with bounded checks, FKs/cascades and partial unique active indexes. Old migrations untouched; SW-0056/SW-0057 expected catalog counts updated to 17.
- **Plugins:** owner-authenticated `/api/plugins` register/list/get/review/enable/disable/revoke with strict structured manifest validation, quarantine default, `Reviewed`/`Rejected`, terminal `Revoked`, new-version path, required audit fail-closed and dev-no-auth 403. No plugin code or entrypoint path is loaded/resolved/executed; capability/permission metadata grants nothing; no runtime installation/execution/sandbox is implemented in this slice.
- **Mind/Journal/Prompt Studio:** owner/Agent-scoped durable mind snapshot (optimistic version), filtered/paginated journal entries, prompt templates, bounded safe prompt versions with review/activate/diff/rollback; active prompts are appended by `HostChatSystemPromptSource` as bounded lower-priority supplemental chat instructions (observed in synthetic provider request) and never override Constitution/host policy/permissions/budgets. Rollback creates a new active version and restores prior chat behavior; restart persistence verified.
- **Skill Studio/Lab:** owner/Agent text-only skill versions with lifecycle denial paths (unreviewed/revoked/disabled/rejected/skill cannot grant capabilities or execute scripts), and deterministic local Lab checks/hashes/durable runs over Prompt/Skill/Proposal versions or bounded inline fixture with no model/network call and no auto-apply. Raw inline content is not persisted.
- **UI:** desktop sidebar and mobile overflow add Mind/Journal, Prompt Studio, Skill Studio & Lab and Plugins (six mobile bottom-nav targets preserved); existing 51 pinned beUI components only (no vendor/pin/exception changes); confirmations for enable/disable/revoke/activate/rollback; en/zh-CN, light/dark, reduced-motion, 320/390, loading/empty/error/offline/conflict/denied states verified.
- **Evidence (working tree):** `node scripts/quality.mjs` passed (`51 pinned files`, `35 locale sections`); `node tests/contracts/SW-0071/runner.mjs` with `PG_BIN` passed all backend and UI phases (36 screenshots under `tests/contracts/SW-0071/screenshots/`); SW-0056 and SW-0057 runners passed (17-migration catalog), SW-0017 runner passed (default chat/system prompt unchanged), SW-0075 runner passed (15 SW-0075 desktop screenshots intentionally refreshed for sidebar nav) and SW-0022 MindChecks passed (5 groups). Additional SW-0070/SW-0058/SW-0062/0063/0064/0065 rerun status and Not Run items are recorded in `tests/contracts/SW-0071/README.md`. Not Run: native shells/real OS keyboard-IME/physical safe areas/screen reader/high-contrast/200% zoom, Docker/SW-0032, live/paid calls, release packaging. Plugin runtime execution remains intentionally unimplemented/gated.

## SW-0075 tool calling and reviewed memory extraction (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs`, `node tests/contracts/SW-0075/runner.mjs` (all
backend + UI phases) and `node tests/contracts/SW-0070/runner.mjs`. No Git
identity change, `.env`/`certs/` edit, Docker volume destruction, or
live/paid/external call was made.

- **Migration 16 (`tool-memory-autonomy`, `0007-tool-memory.sql`):** adds
  default-false `tool_calling`/`memory_extraction` to
  `agent_autonomy_setting` and creates `tool_call_run`,
  `memory_extraction_cycle`, `memory_extraction_candidate` (owner/Agent scope,
  FKs/cascades, bounded checks, provenance ids/model metadata; no prompt,
  reasoning, arguments, results or secrets stored in run/cycle tables).
  Existing migrations untouched; SW-0056/SW-0057 expected catalog count updated
  to 16.
- **Autonomy flags/UI:** `GET/PUT /api/agents/{agentId}/autonomy` now exposes
  seven flags (all default false; legacy five-field PUT bodies default the new
  two false). Enabling `toolCalling` requires `modelCognition` in the same
  request (`409 ModelCognitionRequired`); both new flags require provider route,
  active matching model grant and positive `UserInteraction` budget
  (`ProviderNotReady`/`ModelGrantMissing`/`BudgetAllocationMissing`). Cognition
  UI adds two official already-vendored Switch controls with prerequisite/
  default-off/paused-revoked/conflict/error guidance (51 pins/vendor unchanged,
  no vendor edits/new components).
- **Tool calling:** owner-triggered idempotent
  `POST /api/agents/{agentId}/tasks/{taskId}/tool-runs` + `GET .../tool-runs/{runId}`
  require management owner auth/rate limit/required audit, Host
  `SEREINWHILE_TOOL_CALLING=1`, per-Agent `modelCognition`+`toolCalling`,
  Available Agent, owned running task and model prerequisites. Bounded strict
  JSON proposals (`CallTool`/`Finish`, max 2 model steps, 384 tokens, deadline
  clamped 1-20s, stable idempotency keys) use existing
  `ModelExecutionService`/hard-budget ledger. Only Host-allowlisted, actively
  granted, task-scoped `ReadOnly` calls execute automatically; `Mutating` and
  `External` proposals create/attach an exact-scope approval card and stop
  `AwaitingApproval` without execution; after owner approval execution still
  uses the existing bounded task tool endpoint. Paused/revoked/grant-missing/
  revoked-tool-grant/budget/policy/malformed/task mismatch paths fail closed
  with typed errors/audit and no tool execution (zero provider calls for
  preflight denials); run state stores only bounded typed metadata.
- **Memory extraction:** Host `SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS`
  (1-3600, unset default) + per-Agent `memoryExtraction` + Available loop scans
  completed chat turns created after opt-in, calls the existing model boundary
  once per unprocessed turn with strict bounded JSON 0-5 candidates and a
  credential-material filter, and persists only `Pending` candidates with
  conversation/message/cycle/model provenance. Accepted candidates commit via
  existing `IMemoryStore.RememberAsync` with `chat-extraction` source and ids;
  conflicts 409 keep the candidate pending; reject marks `Rejected`; delete
  removes the row. Owner-authenticated/audited routes and MemoryView review
  panel cover provenance/loading/empty/error/offline/conflict/zh-CN and delete
  confirmation; disabling/pause/revoke/revoked-grant/budget-denied/malformed
  never store candidates (pre-provider denials make zero provider calls).
- **Evidence (working tree):** `node scripts/quality.mjs`,
  `node tests/contracts/SW-0075/runner.mjs` (all phases + 22 screenshots under
  `tests/contracts/SW-0075/screenshots/`), SW-0056, SW-0057, SW-0058 and
  SW-0070 runners, and SW-0063 runner (updated assertions and intentionally
  refreshed screenshots) passed. Not Run: native shells/real OS keyboard-IME/
  physical safe areas/screen reader/high-contrast/200% zoom, Docker/SW-0032,
  SW-0062/0064/0065/SW-0017 browser reruns, live/paid calls, release packaging,
  SW-0071+ scopes. Note: `HostToolCallingRunner`/`HostMemoryExtractionRunner`
  store metadata only; full candidate text is stored by design for owner review.
  Accepting a candidate is not one transaction across memory store + candidate
  status; a crash between them could leave a memory fact with a still-pending
  candidate (duplicate accept then returns 409 Duplicate).

## SW-0070 per-Agent autonomy settings and opt-in model-driven cognition (2026-12-15)

Committed locally on `main`; no push/tag/release, Git identity change,
`.env`/`certs/` edit, Docker volume destruction, or live/paid/external call.
Supervisor re-ran `node scripts/quality.mjs` and
`node tests/contracts/SW-0070/runner.mjs` (all phases passed). After user
feedback that the Switch/component and background were not distinct enough,
the supervisor strengthened surface/border/elevation tokens, added solid
switch off/on tokens (24 contrast checks) and the user-approved scoped
exception `EX-0070-CONTRAST-001` on rendered `role=switch` tracks without
editing vendored source; SW-0070 screenshots refreshed.

- **Migrations (ordered, additive; old migrations untouched):** version 14
  `autonomy-settings` adds `agent_autonomy_setting` (owner/Agent key, five
  boolean flags default false, optimistic version, created_at/updated_at, FK
  cascade); version 15 `cognitive-motivation` adds `cognitive_motivation`
  (owner/Agent key, version, updated_at, drives jsonb array, pending_reflections
  0-64). Host/Admin migration catalog and SW-0056/SW-0057 expectations now record
  15 migrations.
- **Autonomy API/auth/audit:** owner-authenticated
  `GET/PUT /api/agents/{agentId}/autonomy` using the same middleware and
  dev-no-auth fail-closed 403 `ManagementRequiresOwnerAuth` as management routes;
  strict `{ expectedVersion, settings }` body, version conflicts 409, required
  `host_audit_event` `management/autonomy.update` (503 `AuditUnavailable`
  fail-closed), owner/Agent scoping, and prerequisite booleans in GET. Enabling
  `modelCognition` requires provider route/credential ready for the Agent model,
  active matching pre-approved model grant, and positive hard UserInteraction
  budget; typed 409 `ProviderNotReady`/`ModelGrantMissing`/
  `BudgetAllocationMissing` otherwise. Paused/revoked Agents may store settings;
  loops never run unless Available.
- **Loop gating / upgrade impact:** `DreamingHostedService`,
  `CognitiveHostedService`, `RadarHostedService`, `HostWorldWatcher` now require
  BOTH Host env opt-in AND matching per-Agent flag AND Available. **Upgrade
  note:** existing env-enabled loops stop for existing Agents until owners opt
  in per Agent through the API/Cognition UI (all flags default false). Model
  cognition takes precedence over deterministic Cognitive when both are on.
- **Opt-in model cognition:** `HostModelCognitionRunner` uses
  `ModelExecutionService.ExecuteAsync` with Host capability/operation/purpose/
  scope and `BudgetCategory.UserInteraction`; bounded strict JSON request (256
  max output tokens, bounded deadline, stable per-cycle idempotency key), strict
  parser rejecting malformed/oversized/unknown-field/unsupported-action output
  to Rest, Host Rest always eligible, motivation selector and single kernel
  commit, durable load/advance/save motivation + pending reflections, verified
  satisfaction only after committed non-Rest action, safe logs/audit
  (`management/cognition.model_cycle`) with only typed outcomes/counts/provider
  usage. No tool execution or external action. Malformed/output content and
  secrets are not logged or audited.
- **Cognition UI:** official already-vendored beUI Switch (`@beui/switch`,
  checked/onCheckedChange/disabled/label only; docs re-read and registry
  `beui-switch` entry added; 51 pins/vendor unchanged; no vendor internal edits)
  for Dreaming/Cognitive/ModelCognition/Radar/WorldWatch with explicit
  default-off/Host-opt-in/pause-priority copy, ModelCognition provider/grant/
  budget readiness + provider-pending guidance, optimistic version Save with
  loading/conflict/typed error states, paused/revoked notices while settings stay
  storable, en/zh-CN parity, superellipse Cards/Buttons, focus/reduced-motion/
  safe-area/mobile/desktop checks. Recorded component gap: Switch internal
  track/thumb stay the official pill shape (no track/shape slot; no internals
  changed). 16 fresh screenshots under `tests/contracts/SW-0070/screenshots/`.
- **Tests/evidence (working tree):** `node tests/contracts/SW-0070/runner.mjs`
  passed all backend + browser phases (autonomy API defaults/auth/dev-noauth/
  owner scope/version conflict/prerequisites/audit; loop env+opt-in+Available/
  pause/restart; model valid/malformed/opt-out/ledger 40 settled units/motivation
  satisfaction/pending across restart; paused/revoked/grant-missing/budget-denied
  fail-closed with zero provider calls; secret/private-reasoning scans; UI
  desktop/mobile light/dark/reduced-motion/zh-CN/conflict/prerequisite/paused/
  revoked/provider-pending/loading/saving/error/screenshots). Also passed:
  `node tests/contracts/SW-0058/runner.mjs` (strict parser offline checks +
  explicit loop/watcher opt-in), `node tests/contracts/SW-0063/runner.mjs`
  (updated Cognition assertions, intentionally refreshed screenshots),
  `node tests/contracts/SW-0056/runner.mjs`, `node tests/contracts/SW-0057/
  runner.mjs`, `node tests/contracts/SW-0062/runner.mjs`, and
  `node scripts/quality.mjs` (`[quality] all checks passed`). SW-0032 runner
  updated for explicit Dreaming opt-in via psql but Docker runtime not re-run.
- **Not Run:** native MAUI/WebView, real OS keyboard/IME, physical safe-area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke/SW-0032,
  live/paid calls, release packaging, SW-0075 model tool-calling/automatic memory
  extraction, SW-0071/0072+ scopes. Existing SW-0061/SW-0017 browser runners were
  not re-run in this round (Cognition changes do not touch chat paths).
- **Supervisor attention:** review new migrations/API/model-cycle runner/UI
  Switch usage and registry gap note, intentional SW-0063 screenshot refresh,
  SW-0056/SW-0057 migration count updates, SW-0032 SQL opt-in change and docs;
  re-run gates before committing atomically with `Refs: SW-0070`.

## SW-0065 Radar, World model and Evolution/Lab owner UI (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0065/runner.mjs` (main
phase passed). No Git identity change, `.env`/`certs/`, Docker volume or
external network/paid call was touched.

- **Minimal Host additions:** `PostgresEvolutionStore` gains owner/Agent-scoped
  bounded `ListProposalsAsync`/`ListExperimentsAsync` (1–100, newest
  `updated_at` first) backing new `GET /api/agents/{agentId}/evolution/proposals`
  and `/experiments` (limit default 50, invalid limits 400;
  `EvolutionProposalListDto`/`LabExperimentListDto`). `PostgresWorldStore` gains
  `ListProjectsAsync` backing new `GET /api/agents/{agentId}/world/projects`
  (`{ "projects": string[] }`, up to 100 distinct project ids from existing
  claims, owner/Agent scoped). Existing Radar/World/Evolution routes, response
  shapes and tables are unchanged; no schema migration was added.
- **Radar UI:** topic list/create with bounded validation (question, source
  classes with web-feed hint, max sources/discoveries, future deadline, minimum
  confidence, optional future expiry) and explicit opt-in toggle defaulting off;
  enable/pause opt-in with clear no-network-when-off / opted-in / expired
  consequence copy and `{ "optedIn": boolean }`-only requests; expired topics
  disable new opt-in; selected-topic discoveries show title/URL/content hash/
  confidence/source class/published/observed and render only safe HTTPS links
  with `noopener noreferrer nofollow` and no automatic fetch; loading/empty/
  error/offline states.
- **World/Living Projects UI:** project list plus bounded project-id input,
  recall filters (subject/predicate/at), active claim list with status/value/
  validity/provenance/source hash/derived-from/version, remember form matching
  server bounds, clear conflict (different value) vs duplicate (same value)
  presentation, Get/Supersede/Delete confirmations with consequences and
  recursive-delete copy, long-value wrapping and all typed states.
- **Evolution/Lab UI:** proposal list/detail/create (Skill/Prompt/Rule/Plugin,
  title/rationale, exact 64-hex source hash plus optional browser SHA-256 helper),
  Approve/Reject/Revoke confirmations recording owner reviewer, Lab experiment
  start (hypothesis)/list/detail/complete (metrics)/abort with confirmations,
  typed state-conflict display and persistent no-auto-apply/install copy.
- **Navigation/UI:** desktop sidebar adds Radar/World model/Evolution after
  Cognition; six 44px mobile bottom-nav targets remain and the official
  Dropdown Menu overflow adds Radar/World model/Evolution. Shared
  `OwnerScopedShell` Agent selector/gate retained; en/zh-CN parity; superellipse/
  focus/reduced-motion/safe-area/320–390 checks; only already-vendored official
  Base Button/Card/Input/Dropdown Menu reused (51 pins/vendor unchanged, no new
  exception, no custom visible controls/direct lucide imports).
- **Evidence (working tree):** `node tests/contracts/SW-0065/runner.mjs` passed
  `main` phase with disposable PostgreSQL + loopback synthetic provider + real
  Host and 31 screenshots under `tests/contracts/SW-0065/screenshots/` (Radar
  discoveries seeded via `psql`, no browser fake, no DEBUG captures);
  `node scripts/quality.mjs` passed (`[quality] all checks passed`, 51 pinned
  files, 30 locale sections); `node tests/contracts/SW-0058/runner.mjs` passed
  including new world projects/evolution list/scope/limit assertions;
  SW-0062/SW-0063/SW-0064 runners passed with intentional owner-shell nav
  screenshot refreshes; SW-0061 passed with screenshots restored; SW-0017
  browser passed on rerun after the documented resume timing flake with
  screenshots restored. See `tests/contracts/SW-0065/README.md`.
- **Not Run:** native MAUI/WebView, real OS keyboard/IME, physical safe-area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  calls, release packaging, browser-side Radar fetch/loop controls, SW-0070+
  autonomy/model tool-calling, plugin/Skill Studio UI.
- **Supervisor attention:** review new bounded list endpoints/DTOs and
  no-migration claim, new views/nav overflow, SW-0058 assertions, intentional
  SW-0062/SW-0063/SW-0064 owner-shell screenshot baseline updates, docs/registry
  changes and commit atomically with `Refs: SW-0065` after re-running gates.

## SW-0064 tasks, tools and Inbox owner UI (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0064/runner.mjs`
(main + empty phases passed). No Git identity, `.env`/`certs/`, Docker volume
or external network/paid call was touched.

- **Minimal Host addition:** `ITaskStore`/`PostgresTaskStore`/`InMemoryTaskStore`
  add bounded owner/Agent-scoped `ListAsync`; `DurableTaskService` exposes
  `ListAsync`/`GetRecordAsync`. New `GET /api/agents/{agentId}/tasks` returns up
  to 50 newest full task details; `GET /api/agents/{agentId}/tasks/{taskId}` now
  includes plan steps, deadline, max checkpoints, exact-scope approvals, version
  and server-computed `expired` while preserving existing `taskId`/`state`/
  `nextStepIndex`/`checkpoints`/`updatedAt`. Reuses existing durable task tables/
  owner auth/Agent guard (no migration, no owner/Agent request fields, no
  unauthenticated admin route). Existing create/start/checkpoint/cancel/
  approval/decision response shapes remain. Existing Inbox/tool-grant list
  queries cap results at up to 200 rows for bounded UI responses.
- **Tasks/approvals UI:** Agent-scoped task list/detail with create plan form
  (title, 1–16 unique step ids/descriptions, future deadline, maxCheckpoints
  step-count..64 matching backend), start, cancel confirmation with consequences/
  focus, sequential checkpoint validation, approval request form (configured
  tool, relative resource, class, reason, 1–3600s lifetime), exact-scope
  approval cards (tool/resource/class/reason/created/expires/state/decided by/
  time) with explicit Approve/Reject/Revoke confirmations restating exact scope
  and consequences, loading/empty/error/offline/expired/stale-version-conflict
  states with refresh. No auto tool execution.
- **Tools/grants/skills UI:** read-only configured MCP tool catalog, reviewed
  skills metadata and read-only skill body viewer, tool grants list/issue/revoke
  (tool only from configured catalog, safe relative resource prefix, class,
  future expiry <=365 days; revoke confirmation/consequences), explicit empty/
  disabled states when no tools/skills are configured (no fake catalog entries).
  Task-detail tool execution requires running non-expired task + active matching
  grant + (External) approved exact-scope non-expired approval card preflight,
  then a second explicit confirmation; displays result content and `isError`
  tool-reported errors/typed failures, sends only documented body fields, and
  does not log results or secrets to console.
- **Inbox UI:** durable owner/Agent Inbox list with kind/title/body/evidence/
  topic/status/reason/times/receipt, Mark read action for Delivered items,
  read-state persistence and focus stability, empty/loading/error/offline states.
- **Navigation/UI:** desktop sidebar gains Tasks/Tools/Inbox after Cognition;
  mobile keeps six >=44px bottom-nav items (Chat/Control/Memory/Profile/
  Cognition/Account) and adds an official Dropdown Menu + Base Button overflow
  menu for Tasks/Tools/Inbox in every owner mobile header. Shared
  `OwnerScopedShell` Agent selector/gate retained; en/zh-CN parity copy;
  superellipse/focus/reduced-motion/safe-area/320–390 overflow checks. Uses
  only already-vendored official Base Button/Card/Input/Dropdown Menu through
  documented props/slots/className; 51 pins/vendor files and exceptions
  unchanged; no custom visible controls or direct lucide imports.
- **Evidence (working tree):** `node tests/contracts/SW-0064/runner.mjs` passed
  `main` + `empty` phases with disposable PostgreSQL + loopback synthetic
  provider + local mock MCP stdio + reviewed-skill fixture, 37 tracked
  screenshots (no DEBUG captures); `node scripts/quality.mjs` passed (`all
  checks passed`, 51 pins, 27 locale sections); `node tests/contracts/SW-0058/
  runner.mjs` passed including new task list/detail/approval/scope assertions;
  `node tests/contracts/SW-0057/runner.mjs` passed; `node
  tests/contracts/SW-0062/runner.mjs` and `node tests/contracts/SW-0063/
  runner.mjs` passed with intentional owner-shell nav screenshot baseline
  refreshes; `node tests/contracts/SW-0061/runner.mjs` passed on rerun after the
  documented pre-existing flaky effort-keyboard timeout (screenshots restored);
  `node tests/contracts/SW-0017/browser.mjs` passed on rerun after two
  nondeterministic chat-load/resume timing timeouts (screenshots restored and
  DEBUG removed). Details in `tests/contracts/SW-0064/README.md`.
- **Not Run:** native MAUI/WebView, real OS keyboard/IME, physical safe-area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  calls, release packaging, SW-0065 Radar/World/Evolution/Lab, SW-0070+
  autonomy/model tool-calling, plugin/Skill Studio UI.
- **Supervisor attention:** review the bounded task list/detail endpoints and
  DTO compatibility, new Tasks/Tools/Inbox views and mobile overflow navigation,
  SW-0058 test additions, SW-0062/SW-0063 intentional screenshot updates, docs/
  registry changes, and commit atomically with `Refs: SW-0064` after re-running
  gates.

## SW-0063 memory, profile and cognition owner UI (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` and `node tests/contracts/SW-0063/runner.mjs`
(main + loops phases passed).

- **Navigation/shell:** authenticated desktop sidebar and independent mobile
  bottom nav (6 touch targets, safe-area padding, active `aria-current`) now
  include Memory, Profile and Cognition alongside Chat/Control center and the
  existing Account/sidebar logout. Shared shell/Agent scope selector uses
  vendored official Base Button, Card, Input and Dropdown Menu only; no vendor
  file, pin, exception or custom control changed (51 pins unchanged).
- **Memory:** owner/Agent-scoped recall query/subject/predicate/limit bounded
  results (value, identity, status, source kind/reference/source id,
  confidence, observed/validity/excluded time, derived-from, version) and
  remember form (subject/predicate/value/source kind/reference/confidence/
  validity). 409 overlap renders existing fact conflict details. Exclude until,
  supersede and delete require explicit confirmations with consequence copy,
  client future-time validation and refresh after mutation; delete copy states
  derived-fact propagation. Loading/empty/typed error/offline/long-content/focus
  states covered; no owner/secret fields are sent.
- **Profile:** style-only persona summary/edit (name/tone/instructions; up to 32
  instructions). Requested permissions are read-only and explained as unable to
  exceed active Agent grants; unsupported existing requests are omitted on save
  with visible warning; UI never adds permissions and the Host 403 `Denied`
  boundary is exercised. Profile facts use the new bounded `GET
  /api/agents/{agentId}/profile/facts` endpoint (reusing
  `PostgresProfileStore.ListFactsAsync` + `HostAgentGuard`) and existing
  `PUT .../profile/facts/{key}`; long instructions/values wrap in read-only
  summaries. Plugin UI is not included.
- **Cognition:** Agent-scoped `GET .../cognition` status (version, focus,
  pendingReflections, updatedAt, committed action/scope/outcome/time/proposal)
  and read-only loop on/off/interval table from `GET /api/management/stats`
  (Dreaming/Cognitive/Radar/WorldWatch). Concise copy states background and
  model-driven autonomy is off by default and Host-controlled; no toggles or
  autonomy mutation endpoints. Empty committed status, loading, typed error,
  offline and loop-unavailable states covered; a real 1-second cognitive loop
  phase verifies read-only On state and committed action display.
- **i18n/a11y:** en + zh-CN parity strings for every new label/copy/error;
  browser language detection; superellipse panels/inputs/buttons; token focus
  ring; focus on validation errors/confirmation groups; role=alert/status
  announcements; reduced-motion reveal/transition checks; safe-area and 320/390
  mobile width checks; no marketing copy/eyebrows/fake stats.
- **Evidence (working tree):** `node tests/contracts/SW-0063/runner.mjs` passed
  main (memory lifecycle/conflict, Agent switch scope, persona/facts
  permission-safe flow, cognition/loops default off, error/loading/offline,
  zh-CN, dark/light, 390/320 mobile, safe area, reduced motion) and loops-on
  phases with 27 tracked screenshots under `tests/contracts/SW-0063/screenshots/`
  (debug captures removed). `node scripts/quality.mjs` passed (51 pins);
  `node tests/contracts/SW-0058/runner.mjs` passed with new profile facts list
  assertions; `node tests/contracts/SW-0062/runner.mjs` passed all phases after
  the mobile nav count update (21 owner-shell screenshots intentionally
  refreshed for the new nav); `node tests/contracts/SW-0061/runner.mjs` passed on
  rerun (one pre-existing flaky effort-keyboard timeout on first run, screenshots
  restored), `node tests/contracts/SW-0017/browser.mjs` passed (screenshots
  restored), and SW-0060/SW-0006 fixture browser checks passed with screenshots
  restored. Details in `tests/contracts/SW-0063/README.md`.
- **Not Run:** native MAUI/WebView, real OS keyboard/IME, physical safe area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  calls, release packaging, Tasks/Tools/Inbox, Radar/World/Evolution, plugin UI
  and per-Agent autonomy controls (SW-0064/65/70).
- **Supervisor attention:** review the new views/shell/API docs, new profile
  facts list endpoint, SW-0062 mobile nav count/screenshot baseline updates
  (owner nav intentionally adds items), and commit atomically after re-running
  gates.

## SW-0062 setup wizard, login and control center UI (2026-12-15)

Committed locally on `main`; no push/tag/release. Supervisor re-ran
`node scripts/quality.mjs` (51 pinned files) and
`node tests/contracts/SW-0062/runner.mjs` (all five real-Host browser phases
passed). No Git identity, `.env`/`certs/`, Docker volumes or release files
changed.

- **Bootstrap/state gate:** `AppRoot` calls `GET /api/setup/status` and (when
  owner auth is configured) `GET /api/auth/me` with same-origin cookies before
  any chat/management load, so chat data cannot flicker before auth resolves.
  Dev-no-auth opens the existing chat workstation directly; fresh owner setup
  opens the wizard; configured-unauthenticated opens login; authenticated owner
  sessions open chat/guidance/control center. Protected-route 401s dispatch
  `sereinwhile:unauthorized` and return to login with a session-expired alert
  while preserving error clarity.
- **Setup wizard:** one-time setup code + 12-256 owner credential with
  confirm/match validation (errors via Input role=alert/aria-invalid; code and
  credential held only in component state and cleared after success; no web
  storage/logs), `POST /api/setup/complete`, secret-free provider readiness
  booleans/provider/model and exact host env guidance (never collects endpoint/
  key/secretKeyName, no paid test call), provider-pending read-only finish,
  editable default Lvy Ma first Agent with editable 100000 default budget,
  explicit `model.completion` grant/all-autonomy-off explanation, `POST
  /api/setup/agent`, skip, and existing-workspace skip with preservation copy.
- **Login/logout:** official Input + Base Button show/hide credential, typed
  `InvalidCredentials`/`TooManyRequests` (Retry-After) feedback, session-expired
  notice, `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me`,
  logout in desktop sidebar and mobile Account/settings view.
- **Control center:** owner-authenticated list/detail with status/version/
  provider/model/budget ledger/allocations/grants; create form (name/budget;
  model defaults to Host trusted route; request body only
  `commandId`/`name`/`budgetLimitUnits`, no provider/model/secretKeyName);
  route reset request only `commandId`/`expectedVersion`; pause/resume/revoke
  with `expectedVersion` + generated commandId, idempotent network retry,
  confirmation with permanent-revoke consequences; recent owner-scoped audit
  and operational stats; loading/empty/error/offline/provider-pending states;
  provider-pending disables chat/create cleanly with guidance; dev no-auth stays
  chat-only and management fails closed 403. No backend change was needed:
  management create/model already default omitted route fields to
  `HostConfiguration.Route` while explicit mismatches return `ModelRouteMismatch`;
  browser responses never expose secret key name/value/endpoint.
- **Components/UI:** added official beUI Input (`@beui/input`) and Card
  (`@beui/card`) after rechecking llms.txt/docs/registry detail/license/hash;
  7 new registry files pinned/vendored verbatim (51 total pins; original 44
  pins/vendor files unchanged; `prepare.mjs` now verifies prompt-input, input and
  card registries on clean builds; `npm run verify` verifies all 51). No vendor
  internals edited, no custom visible controls, app icons remain
  `@gravity-ui/icons`; Input's built-in success check is unused so no new icon
  exception was needed. Superellipse shapes use documented className/classNames
  slots with approved tokens; reduced-motion disables reveal/status transitions;
  desktop/mobile layouts are independent (desktop sidebar nav/logout, mobile
  bottom nav Chat/Control center/Account with safe-area padding); en + zh-CN
  copy with browser language detection; right-drag guard remains active.
- **Verification in working tree:** `node scripts/quality.mjs` passed (all backend
  builds/formats, web build/verify, 51 pinned files, SW-0060 foundation);
  `node scripts/backend-contracts.mjs` passed SW-0058/0057/0056/0055;
  `node tests/contracts/SW-0061/runner.mjs` passed; `node
  tests/contracts/SW-0017/browser.mjs` passed 40 matrix cases + resume; `node
  tests/contracts/SW-0062/runner.mjs` passed pending/ready/skip/existing/
  dev-no-auth phases with 34 screenshots under
  `tests/contracts/SW-0062/screenshots/`. Existing SW-0017/SW-0061 screenshot
  baselines were restored unchanged after nondeterministic captures.
- **Not Run:** native MAUI/WebView, real OS keyboard/IME, physical device safe
  areas/rotation, screen reader/high-contrast/200% zoom, Docker UI smoke,
  live/paid provider calls, release packaging, 2FA/multi-user.
- **Supervisor attention:** review the 7 new pinned vendor files and
  multi-registry prepare handling, AppRoot/session-expiry/control-center state
  behavior, no-backend-change confirmation for omitted route fields, 34
  screenshots, API/public docs updates, and commit atomically with
  `Refs: SW-0062` after re-running gates.

## SW-0061 chat images and reasoning effort (2026-12-15)

Committed locally on `main`; no push/tag/release. No vendor internals, Git
identity, `.env`/`certs/`, Docker volumes or release files changed. Supervisor
added and verified a global right-button drag guard (`app/rightDragGuard.ts`)
and re-ran `node scripts/quality.mjs` and `node tests/contracts/SW-0061/runner.mjs`
(including the new guard browser check).

- **Backend persistence/API:** SQL-managed migration `13:chat-images`
  (`0004-chat-images.sql`) adds `sereinwhile.chat_message_image` keyed by
  owner/Agent/conversation/message/image with unique ordinal, 4-image/1.5 MB/
  media-type checks, parent message cascade and internal SHA-256. Images are
  persisted in the same transaction as the user message/turn; `MessageDto`
  exposes only bounded metadata (`images: [{imageId, mediaType, byteLength}]`);
  the owner/Agent-scoped image endpoint returns exact bytes with stored
  `Content-Type`, `nosniff` and `no-store`; replay/conflict binds ordered image
  content hashes and draft recovery/restart preserve images. Existing SW-0058
  assertion that conversation JSON omits base64 remains true.
- **Capabilities and effort:** owner-authenticated `GET /api/chat/capabilities`
  returns image input flag, image limits/allowed types, default effort and the
  Host `AI_EFFORT`/`SEREINWHILE_EFFORT_OPTIONS` list (no secrets/endpoints).
  `POST /messages` accepts optional `reasoningEffort`, normalized and validated
  pre-SSE against supported values + Host options (400 on unsupported/disabled/
  empty; omitted uses Host default); value is passed to the provider request and
  never logged/persisted. Existing SendMessageRequest `images` behavior and
  image-disabled fail-closed behavior stay intact.
- **Chat UI:** real composer uses documented Prompt Input `leadingAction` with
  official Base Button attachment trigger (hidden native file input is OS-owned),
  client validation (max 4, types, size from capabilities), removable previews,
  and official Dropdown Menu + Base Button effort selector (default follows
  capability; hidden when image input disabled or no options). User history
  images load through the authenticated endpoint with blob URLs and localized
  loading/error fallback; synthetic fixture gains an `images` state. en/zh-CN
  strings added; superellipse `shape-control`/`shape-card` via documented
  className; no visible custom controls or direct lucide imports. Dropdown Menu
  built-in check icon and usage recorded in `config/component-registry.json` and
  EX-0006-ICON-001.
- **Component provenance:** rechecked `https://beui.dev/llms.txt`, Base Button
  (updated 2026-11-25), Prompt Input (updated 2026-12-14) and Dropdown Menu
  (updated 2026-11-30) docs on 2026-12-15; 44-file vendor snapshot/pins
  unchanged.
- **Verification in working tree (2026-12-15):** commands and exact outcomes are
  recorded in `tests/contracts/SW-0061/README.md` and TODO; 17 real screenshots
  under `tests/contracts/SW-0061/screenshots/`. Existing SW-0006/SW-0060
  fixture baselines are unchanged (only new fixture `images` state added).
- **Not Run:** native MAUI/WebView, real OS file-picker/IME/keyboard, physical
  safe areas/rotation, screen reader/high-contrast/200% zoom, Docker UI smoke,
  live/paid provider calls, release packaging.
- **Supervisor attention:** review migration 13 check SQL/hash, shared helper
  `ChatImage`, new fixture state, component exception scope update for official
  Dropdown Menu built-in icons, query/route auth for image bytes, refreshed
  SW-0056/SW-0057 migration-count expectations (13 rows), and commit atomically
  with `Refs: SW-0061` after re-running gates.

## SW-0060 beUI + superellipse Digital Humanism foundation (2026-12-15)

Committed locally on `main`; no push/tag/release. No vendor, `.env`/`certs/`,
Docker volume or release files changed. Supervisor raised the default
user-interaction budget (first-Agent + demo seed) from 10,000 to 100,000 so the
Lvy Ma prompt reservation plus retained cancellation holds no longer exhausts
the demo budget; SW-0055 assertions/docs updated.

- **Approved token system:** `config/design-tokens.json` is now `approved-v1`
  (2026-12-15) with moss/forest/warm/sage/gold palette, semantic light/dark
  roles, radius/superellipse tokens (8/12/14/18/20/24/28/32 px), space,
  motion/easing, effect budget and 20 contrast checks. `style.css` maps beUI
  semantic tokens to Digital Humanism light/dark, adds fallback
  `border-radius` `.shape-*` utilities plus `@supports (corner-shape: squircle)`,
  token focus ring/composer focus/placeholder AA, shell/ambient styles, reveal
  and real-busy status pulse with reduced-motion disabling CSS motion.
- **Applied to real/fixture chat shells:** documented `className` on approved
  Base Button (`.shape-control`) and Prompt Input (`.shape-input composer-surface`),
  message bubble/avatar shape classes and shell surfaces on existing real and
  fixture desktop/mobile components. No new visible controls/components, no
  feature pages, no vendor file edits. Recorded gaps: Prompt Input's internal
  send/stop Button keeps official `rounded-full` and 32×32 target (no official
  slot/className); dialogs/sheets do not exist in this slice (`shape-dialog`/
  `shape-sheet` defined for future beUI overlays).
- **i18n:** `app/i18n.ts`, `locale.en.json`, `locale.zh-CN.json` with identical
  keys/placeholders; automatic `navigator.languages` detection, `?lang=`
  (`en`/`zh-CN`/`zh*`/`en*`) override, unknown-language fallback to English;
  all current real/fixture UI strings, status labels, error fallbacks and
  synthetic fixture copy localized; `html[lang]`/`data-locale` synced.
  `tests/spikes/SW-0006/verify.py` now sets context `locale="en-US"` so its
  English assertions are deterministic on a zh-CN host.
- **Component provenance:** rechecked llms.txt, registry index, Base Button and
  Prompt Input docs/detail and theme.css on 2026-12-15 in
  `config/component-registry.json`. Prompt Input docs updated 2026-12-14; local
  44-file snapshot still matches `registry-pins.json` (not refreshed). Upstream
  `components/motion/tooltip.tsx` changed (`44EA2763...` pinned vs `7BF1F53F...`
  current); explicitly not adopted this round.
- **Verification in working tree (2026-12-15):** all passed — strict
  `npm --prefix src/Sereinwhile.MobileWeb run build`, `npm run verify` (44
  pinned files), `node tests/spikes/SW-0060/check-foundation.mjs` (20 contrast
  checks, locale parity, built shape/focus/reduced-motion rules),
  `py -3 tests/spikes/SW-0060/verify.py` (0 failures; 11 screenshots under
  `tests/spikes/SW-0060/screenshots/` incl. desktop/mobile light/dark,
  reduced-motion, zh-CN auto/query, focus, simulated fallback shape),
  `py -3 tests/spikes/SW-0006/verify.py` (64 matrix cases, 0 failures; refreshed
  67 tracked baseline screenshots), `node scripts/quality.mjs`
  (`[quality] all checks passed`), `PG_BIN=C:\Program Files\PostgreSQL\18\bin
  node tests/contracts/SW-0017/runner.mjs` (backend chat checks passed).
- **Resolved blocker (supervisor):** unmodified `node
  tests/contracts/SW-0017/browser.mjs` initially hit `BudgetDenied` because the
  Lvy Ma prompt reservation plus retained cancellation holds exceeded the old
  10,000-unit demo budget. Raised default first-Agent/demo budget to 100,000;
  supervisor re-ran the full real-Host browser matrix (40 matrix cases + resume
  after restart, 0 failures) and `node tests/contracts/SW-0055/runner.mjs`
  (passed).
- **Not Run:** native WebView/MAUI, real OS keyboard/IME, real device safe
  areas, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  calls, release packaging.
- **Supervisor attention:** review CSS `className` token overrides against
  component policy (no internals edited), the Prompt Input internal button gap,
  upstream tooltip drift, SW-0006 locale test change/refreshed 67 screenshot
  baseline, and the SW-0017 browser `BudgetDenied` observation; verify and
  commit atomically with `Refs: SW-0060`.

## SW-0058 automated confidence: contract tests, CI and bounded loop restarts (2026-12-15)

Uncommitted working-tree changes for supervisor review; no commit/push/tag made.

- **New deterministic fixtures:** `tests/contracts/SW-0058` adds offline
  `ContractChecks` (Radar HTTP source parsing/allowlist/failure, image input +
  reasoning effort validation/serialization, Host config/MCP registry checks)
  and a disposable-PostgreSQL real-Host `runner.mjs` covering the previously
  untested Host endpoints (profile, world, tasks/approvals, evolution, Radar
  topics/discoveries, tool grants, MCP execution, Inbox/cognition), outbox→inbox
  projection including malformed/unsupported row skip and read lifecycle,
  temp-directory filesystem watcher create/modify/delete and filters,
  image-disabled branch, restart-persisted session with image+reasoning chat,
  and bounded 1-second Dreaming/Cognitive loops with restart persistence and
  no background writes when restarted with loops off. No multi-minute soak,
  external network or paid call; synthetic provider is loopback-only and MCP
  uses a local stdio mock.
- **Quality/CI wiring:** `scripts/quality.mjs` builds/formats/runs the SW-0058
  offline checks in addition to existing gates. New `scripts/backend-contracts.mjs`
  discovers PostgreSQL tools (`PG_BIN` or standard installs) and runs SW-0058,
  SW-0057, SW-0056 and SW-0055 sequentially with disposable clusters. The
  quality workflow adds a step with `--allow-missing-postgres`: when PostgreSQL
  binaries are absent it prints explicit `NOT RUN` lines for PG-dependent
  runners and exits 0 while offline checks remain required; when present, all
  selected runners must pass. Workflow/docs updated; no hosted run was executed.
- **Verification in working tree (2026-12-15):** `node scripts/quality.mjs`
  passed (`[quality] all checks passed`); `node scripts/backend-contracts.mjs`
  discovered `PG_BIN=C:\Program Files\PostgreSQL\18\bin` and passed SW-0058,
  SW-0057, SW-0056 and SW-0055 (282.9s); disposable cluster/temp dirs removed.
  Not Run: hosted GitHub Actions execution, Docker/SW-0032 smoke, SW-0017/
  SW-0036 reruns, browser/UI matrix, native platforms, multi-minute soaks,
  live paid calls, release packaging. Existing dev stack/volume and untracked
  `.env`/`certs/` were untouched.
- **Supervisor attention:** review the new SW-0058 C#/Node fixtures and
  `scripts/backend-contracts.mjs`; confirm the workflow `--allow-missing-postgres`
  fallback wording matches desired CI strictness (hosted runner PostgreSQL
  availability was not verified from this host), and consider whether the
  SW-0058 TODO status should remain Review until the commit.

## SW-0057 auth-consistent management, audit, limits and health (2026-12-15)

Committed locally on `main`; supervisor re-ran quality and the SW-0057 runner.

- **Owner-authenticated management API:** `/api/management/agents` (list/create),
  `/api/management/agents/{id}` (detail with snapshot/grants/budget allocations
  and optional ledger budget), `PUT .../model` and `POST .../pause|resume|revoke`
  are under the existing owner auth middleware (session cookie or decision-B
  token). No unauthenticated admin route exists. In explicit
  `SEREINWHILE_DEV_NO_AUTH=1` mode chat stays open but management reads and
  mutations fail closed with 403 `ManagementRequiresOwnerAuth` unless a valid
  owner session is present. Create requires `commandId` and explicit
  `budgetLimitUnits`, defaults Lvy Ma, adds one basic model grant from the host
  route with autonomy off, accepts only model selectors matching the trusted
  route (or omitted to use it) and rejects owner/endpoint/unknown fields. Model
  configure/pause/resume/revoke reuse ControlPlane semantics with
  `expectedVersion`, idempotent command replay and typed errors
  (`VersionConflict`, `IdempotencyConflict`, `AgentRevoked`,
  `AgentNotFound`, `ModelRouteMismatch`).
- **Durable audit:** migration `12:host-audit` adds
  `sereinwhile.host_audit_event` (owner-scoped, bounded category/action/target/
  resource prefix/tool class/outcome/error, UTC timestamp). Records management
  mutations, first-Agent setup, tool executions (effective tool name, grant
  resource prefix, class, outcome/error; no arguments/results), Radar topic
  create/opt-in, and auth setup/login/logout success/failure. Never stores
  credentials, tokens, cookies, provider secrets/endpoints/key names, prompts,
  reasoning or tool args/results. Management mutations pre-write an audit row so
  missing/unavailable audit storage fails closed before mutation with 503
  `AuditUnavailable`; auth/tool/radar audit failures are best-effort warnings.
  Owner-authenticated `GET /api/management/audit` supports limit 1-200, opaque
  cursor pagination and category filter.
- **Rate limits:** singleton fixed 60-second window limiter with injectable
  `TimeProvider`; typed 429 `TooManyRequests` + numeric `Retry-After`. Defaults
  per minute: chat send 60, tool execution 30, management mutations 60, Radar
  topic writes 60; env configurable via `SEREINWHILE_RATE_LIMIT_*_PER_MINUTE`
  (1-100000) and forwarded in Compose. Auth failure limiters also send
  `Retry-After`. Windows are process-local and reset on restart.
- **Health/stats:** `/api/health` stays `{status:"ok"}`. Public
  `GET /api/readiness` returns 200 `ready` or 503 `degraded`/`unavailable` with
  DB/migration/provider route+secret/outbox/default-off loop booleans and no
  secrets/connection details. Owner-authenticated `GET /api/management/stats`
  reports owner-scoped outbox pending/processed/receipts/effects, inbox status
  counts, cognition agents/events/commits and loop config.
- **Verification in working tree (2026-12-15):** all passed — `node
  scripts/quality.mjs` (`[quality] all checks passed`),
  `node tests/contracts/SW-0057/runner.mjs` (unit + disposable-PostgreSQL Host
  phases: migration 12, unauth/dev management denial, create/idempotency/model
  route/lifecycle/version errors, tool execution success+denied audit, Radar
  topic audit, auth audit, audit pagination/owner scope/secret scan,
  audit-unavailable fail-closed, readiness ready/degraded, stats, management
  429+Retry-After, rate-limited mutation not applied),
  `node tests/contracts/SW-0056/runner.mjs` (12-migration catalog),
  `node tests/contracts/SW-0055/runner.mjs`,
  `node tests/contracts/SW-0017/runner.mjs`,
  `node tests/contracts/SW-0036/runner.mjs`, and
  `node tests/contracts/SW-0032/runner.mjs` (bind/Compose plus isolated Docker
  runtime smoke; its own project resources removed; existing dev stack/volume
  untouched). Supervisor still to review diff, re-run gates and commit
  atomically. No UI (SW-0062), full test matrix (SW-0058), release packaging,
  live paid calls, `.env`/`certs/` edits, push/tag/release.
- **Supervisor attention:** review deterministic fixed management grant expiry
  (`2030-12-31T23:59:59Z`) used so create command fingerprints stay idempotent;
  management `budget` field mirrors the existing ledger and may be null until a
  budget partition exists (allocations are always shown in `budgets`); migration
  `12:host-audit` is appended after 11 and SW-0056 runner expectations were
  updated to 12 rows.

## SW-0056 ordered migrations, retention and Option A reconciliation (2026-12-15)

Committed locally on `main`; supervisor re-ran quality and the SW-0056 runner.

- **Ordered tracked migrations:** `Sereinwhile.Schema` runs EF migrations first
  (existing `public.__EFMigrationsHistory` untouched), then ordered SQL-managed
  schemas recorded in `sereinwhile.schema_migration` (owner auth, memory,
  profile, world, tasks, evolution, radar, cognition, outbox, inbox, scheduler).
  Host startup and Admin operational commands/`init` use it; old populated
  volumes are adopted by running the existing idempotent scripts once and
  recording them, without rewriting existing EF chat migrations. Checksum, name,
  unknown/newer and out-of-order state fail closed. Individual schema ApplyAsync
  methods remain for existing fixtures.
- **Retention is opt-in and dry-run by default:** `Sereinwhile.Admin retention
  [--apply]` (plus `--days` 1-3650 default 30 / `SEREINWHILE_RETENTION_DAYS`,
  `--batch-size` 1-10000 default 500 / `SEREINWHILE_RETENTION_BATCH_SIZE`,
  `--max-batches` 1-1000 default 20). Only owner/tenant-scoped processed outbox
  rows (with effects/receipts first), old cognitive events, old Read inbox items,
  stale Radar discoveries and expired opted-out Radar topics are deleted in
  bounded transactions. Unprocessed outbox, budget ledger and
  Agent/chat/memory/profile/world/task/evolution domain rows are never deleted.
  **Back up the database before any `--apply`.**
- **Option A stays selected; reconcile is explicit:** `Sereinwhile.Admin
  reconcile [--apply] [--stale-minutes 1-10080]` reports owner-scoped settled
  reservations without a completed turn, unfinalized/interrupted turns with
  reservation state/retention, and completion drafts with conflict reasons.
  `--apply` only deletes redundant drafts for matching Completed turns and marks
  stale Pending turns with Settled reservations and no draft as
  `Failed`/`Interrupted` (`reservation_retained=false`, default stale threshold
  15 minutes). It never mutates budget ledger rows, never completes drafts
  (Host startup recovery still owns that), and keeps conflict drafts plus
  settled ledger orphans report-only. Option B/C was not reopened.
- **Verification in working tree:** `node scripts/quality.mjs`, `node
  tests/contracts/SW-0056/runner.mjs`, and the existing `SW-0017`, `SW-0036`,
  `SW-0055` and isolated `SW-0032` runners all passed (SW-0032 included its
  full isolated Docker runtime smoke and removed only its own project
  resources; the existing dev stack/volume and untracked `.env` were not
  touched). Live/paid calls remain Not Run.
- **Supervisor attention:** review the new `Sereinwhile.Schema` project
  reference graph and `scripts/quality.mjs` addition (now 32 backend projects),
  compose env forwarding for retention defaults, and commit atomically after
  re-running gates. Do not touch the running dev stack's untracked `.env` or
  existing volume.

## SW-0055 owner onboarding, auth/session and production profile (2026-12-15)

Committed locally on `main`; no push, tag or release was made.

- **Product default vs dev stack:** `compose.yaml` is now the clean product
  default: owner setup/auth required, no demo seeds, loopback publication. The
  explicit `compose.dev.yaml` override sets `SEREINWHILE_DEV_NO_AUTH=1` plus the
  deterministic demo seeds and preserves the pre-SW-0055 plain-HTTP no-auth dev
  behavior. The currently running dev stack at `0.0.0.0:5217` and its untracked
  `.env` were NOT edited or restarted; if it is recreated, use
  `docker compose -f compose.yaml -f compose.dev.yaml up -d --build` and keep the
  existing `sereinwhile-postgres-data` volume. `SEREINWHILE_DEV_NO_AUTH=1` is
  local dev/test only and cannot be combined with remote exposure or
  `SEREINWHILE_ACCESS_TOKEN`.
- **Owner setup/auth:** fresh owner-auth startup prints a single one-time setup
  code once to the Host console (single-use, 15 minutes, 5 attempts); it is
  exchanged at same-origin `POST /api/setup/complete` for the owner credential
  (PBKDF2-SHA256, 600k iterations, random salt) and an HttpOnly SameSite=Strict
  session cookie (`Secure` over HTTPS; hashed SHA-256 session tokens, 7 days).
  `POST /api/auth/login|logout` and `GET /api/auth/me` are implemented; failed
  logins are rate-limited; mismatched-origin mutations return 403. Decision-B
  `SEREINWHILE_ACCESS_TOKEN` Bearer/Basic compatibility is preserved.
- **Diagnostics and first Agent:** `GET /api/setup/status` is public read-only
  and returns only setup/workspace booleans, provider/model names, route/secret/
  readiness booleans and guidance keys/text; no endpoint, key name, secret or
  paid test call. `POST /api/setup/agent` is owner-authenticated, empty-workspace
  and provider-ready gated; defaults to Lvy Ma, 100,000 user-interaction units,
  Available status and one explicit `model.completion` grant, with all autonomy
  loops off. Existing Agents preserve setup skip behavior; provider-pending
  setups complete but chat fails closed with `ConfigurationUnavailable` guidance.
- **Admin CLI:** `Sereinwhile.Admin init [--check]` checks/creates the owner
  credential from `SEREINWHILE_OWNER_CREDENTIAL` or stdin without echoing it;
  existing `create` remains for headless first Agent creation. Storage is the
  idempotent SQL-managed `owner_credential`/`owner_session` schema applied by the
  Host and Admin `init`; existing volumes keep all data.
- **UI scope:** browser setup/login/wizard/control-center UI is SW-0062 and was
  not implemented. In product mode the current Web chat has no login screen yet;
  use the API/curl or Admin CLI until SW-0062.
- **Verification:** `node scripts/quality.mjs` passed;
  `node tests/contracts/SW-0055/runner.mjs` passed (unit checks plus Admin init,
  fresh setup/auth/session/first-Agent/rate-limit/scan, existing-data
  provider-pending, decision-B token compatibility and explicit dev no-auth
  phases); SW-0017 and SW-0036 runners passed; SW-0032 passed its bind/Compose
  checks and the full isolated Docker runtime smoke through `compose.dev.yaml`.
  Full runtime smoke of the clean product-default Compose profile (definition
  checked; auth code tested in-process), real TLS handshake, browser UI and
  live/paid calls are Not Run.
- **Supervisor attention:** review the compose default/dev split, the new
  `OwnerAuthSchema` startup SQL (to be folded into SW-0056 ordered migrations
  later), and commit the atomic change after re-running gates. Do not modify the
  live dev stack's untracked `.env`; keep the existing volume.

The extended shift targeted 2026-12-13 18:00 Beijing; the host restarted and
this final wrap-up was completed on 2026-12-14. No production code changed after
the gates recorded below, and no gate was left running.

This file is the human handoff for the unattended shift. It lists what has been
decided automatically under the instruction "all approvals follow your
recommendation", what still needs your attention, and what must not be treated
as released or production-ready.

Owner decisions recorded on 2026-12-14: merge the verified integration into
local `main` (no push); implement and merge Option A (SW-0037 completion
drafts); keep the local dev stack published on `0.0.0.0` with decision B still
available; accept that vivo Sans and the Lvy Ma avatar are available for use;
and keep real model configuration in the untracked local `.env` (`AI_*` keys),
never in the repository, browser or logs.

## Backend runtime follow-up (2026-12-14)

Local `main` now includes SW-0039/0040/0041/0042/0043/0044/0045 (nothing
pushed, tagged or released):

- Compose maps the local `.env` `AI_*` provider settings into the Host
  (`<AI_BASEURL>/chat/completions`, `AI_MODEL`, host-only `AI_APIKEY`) and the
  Admin CLI is packaged at `/admin/Sereinwhile.Admin.dll` in the Host image.
  Existing demo Agents were reconfigured to `openai-compatible/deepseek-flash`;
  a real streamed chat turn returned `OK` with validated usage and settled
  hard-budget accounting. `AI_EFFORT` and image input are not supported yet.
- Host endpoints now expose owner/Agent-scoped profile persona/facts (also
  injected into chat prompts with the reviewed English catalog and default Lvy
  Ma persona), world claims, durable tasks/approvals, evolution proposals/lab
  experiments and read-only Radar discoveries. `DurableTaskService` gained
  owner/Agent-guarded overloads used by the Host routes.
- `Sereinwhile.Cognition.Postgres` stores the cognitive blackboard, deduped
  events and committed action. `GET /api/agents/{id}/cognition` reports state.
  The opt-in `SEREINWHILE_COGNITIVE_INTERVAL_SECONDS` loop runs deterministic
  rule-based workers with a motivation-gated selector, skips paused/revoked
  Agents, consolidates memory after Learn/Reflect and makes no model/tool/network
  call. Motivation snapshots are process-local. The loop is off by default.
- SW-0047 added reasoning effort (`SEREINWHILE_REASONING_EFFORT`, validated
  against `AI_EFFORT`) and inline image input (mapped from
  `AI_MODEL_IMGINPUT`); real `deepseek-flash` smoke returned `Red` for a red
  PNG with `reasoning_effort=medium`. Images are current-turn only and are not
  stored in conversation history.
- SW-0048 added durable Inbox and outbox→inbox projection for task approval
  and evolution review events. SW-0049 added an allowlisted HTTPS RSS/Atom/JSON
  Feed Radar source, durable opted-in topics, topic endpoints and an opt-in
  Radar loop (verified live with HN RSS into discoveries and Inbox). SW-0050
  added host-owned allowlisted MCP servers, reviewed skill catalog endpoints,
  durable tool grants and gated task tool execution (verified with an MCP
  stdio echo server, grant and External approval gating). SW-0051 added an
  opt-in authorized read-only World file watcher (verified file event claim).
- The fresh Compose build frontend pin issue is unchanged; the running dev
  image was rebuilt backend-only from the existing image. New backend features
  are default-off unless configured: Radar loop, cognitive loop, file watcher
  and MCP/skills. UI pages for the new endpoints are still not implemented.
  One failed invalid-PNG smoke left a 27-unit retained reservation in the dev
  ledger for operator reconciliation (`Admin recovery` reports it).

## Current integration state

- Local `main` includes the verified integration and SW-0037 Option A
  completion drafts (`c75ef46`, then SW-0039 `c361d5c`). Nothing is pushed,
  tagged or released.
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
  - `main` (receives this integration after gates pass; push is not authorized)
- Canonical local run path is the SW-0032 Compose stack at
  `http://127.0.0.1:5217/` (currently plain HTTP test mode; see below), not the
  old `8080` preview.
- Executable contracts: [HTTP/SSE](docs/architecture/API_CONTRACT.md),
  [database schema](docs/architecture/DATABASE_SCHEMA.md), and
  [Web client/UI baseline](docs/architecture/WEB_CLIENT.md).

## P0 Option A merged (owner decision)

The owner selected Option A on 2026-12-14. The completion-draft work from
`feature/SW-0037-p0-atomicity` (implementation `227db5a`, hardening `923139f`,
Admin report rename `794f0e1`) is merged into `feature/SW-0034-integration`.
It adds a durable completion draft, Host-startup recovery before the stale-turn
sweep, and an Admin draft report. The stale sweep preserves drafted turns;
recovery requires a Pending owner/Agent/conversation-matching turn, a
Settled/Released reservation when recorded, and revalidated sources. Draft-save failures are recorded and surfaced when direct finalization also
fails, covered by a new failure-injection test. Settlement and chat completion
remain separate transactions. Residual windows (settlement-to-draft crash,
startup-only recovery and conflict-draft retention) are documented in
[P0-ATOMICITY.md](P0-ATOMICITY.md).

## Product access (HTTP test mode; decision B saved)

- At the user's request for testing, the running product was switched to plain
  HTTP with no authentication and published on `0.0.0.0:5217`. The decision-B
  environment was saved in git-ignored `certs/remote-profile.env` for one-command
  restoration. Plain HTTP/no-auth is for the trusted local LAN only; restore the
  decision-B profile before any broader exposure.
- Local URL: `http://127.0.0.1:5217/`; LAN URL: `http://10.17.227.179:5217/`
  (no password in test mode). The stack is currently running on local `main`
  from `compose.yaml` and serves the real configured provider; `docker compose
  ps` showed all three services healthy after the 2026-12-14 model switch.
- Existing demo Agents were reconfigured to `openai-compatible/deepseek-flash`
  through the Admin CLI inside the Host container; the revoked seed remains
  synthetic and fail-closed. `AI_EFFORT` and image input are not wired into the
  text adapter yet.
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

- 2026-12-14 Option A recheck (Codex): `node scripts/quality.mjs`,
  `node tests/contracts/SW-0017/runner.mjs` (including the new draft-save
  failure-injection test), `node tests/contracts/SW-0017/browser.mjs` (40 matrix
  cases plus interaction and Host-restart resume), `node tests/contracts/SW-0036/runner.mjs`
  and `node tests/contracts/SW-0032/runner.mjs` (full isolated Docker smoke
  including Host startup draft recovery before serving) passed on the merged
  tree with the draft-save hardening. Not Run: a real process kill between
  settlement commit and draft write; a long-running Host recovery trigger.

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
3. **No push, tags or release.** The owner explicitly authorized merging
   `feature/SW-0034-integration` into local `main` on 2026-12-14; pushing remains
   unauthorized and no tag or release was created.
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
7. **P0 Option A selected and merged on 2026-12-14.** The owner chose the durable
   completion draft and startup recovery path (SW-0037). Integration no longer
   relies on the documented default B alone; settlement and chat completion
   remain separate transactions and the residual windows are documented in
   [P0-ATOMICITY.md](P0-ATOMICITY.md). Full atomicity (Option B/C) is deferred.

## Things you need to do or decide

1. **Docker Desktop**: currently not running after the host restart; start it
   and run `docker compose up -d --wait` if you want to use the local chat or
   rerun the SW-0032 smoke. The full isolated smoke and final HTTP UI chat
   already passed before the restart; no action is needed for the recorded
   evidence.
2. **[Resolved 2026-12-14]** The owner authorized merging into local `main`;
   pushing to the remote is still not authorized.
3. **[Resolved 2026-12-14]** The owner selected Option A; it is merged into
   integration and local `main`. Residual crash windows remain and are tracked
   in [P0-ATOMICITY.md](P0-ATOMICITY.md); full Option B/C atomicity remains
   deferred.
4. **[Answered 2026-12-14]** The owner keeps the real model configuration in
   the local untracked `.env` (`AI_BASEURL`, `AI_APIKEY`, `AI_MODEL`,
   `AI_EFFORT`, `AI_MODEL_IMGINPUT`). Never copy the key into the repository,
   browser, prompt, database row or logs; the Host reads only its configured
   secret-key environment variable at call time. Mapping these values to the
   Sereinwhile provider route is a separate setup step.
5. **[Answered 2026-12-14]** The owner states that vivo Sans and the Lvy Ma
   avatar are available and usable. License documents are not yet archived in
   the repository; record them before a public release.
6. **Native coverage**: Android WebView, iOS WKWebView, real OS IME/keyboard,
   rotation, device safe areas, screen reader, high-contrast and 200% zoom are
   Not Run. SW-0006 is a Web shell, not native validation.
7. **Network exposure**: the owner wants local development to keep publishing
   on `0.0.0.0:5217` over plain HTTP without authentication for trusted-LAN
   testing. The decision-B single-owner token/TLS profile remains available in
   `certs/remote-profile.env` and should be restored before any broader
   exposure. OIDC/roles remain unimplemented.
8. **Local API key handling**: the live-smoke key and the current `AI_APIKEY`
   live only in untracked local files. Rotate the key if it was shared outside
   the local machine; never commit `.env` or paste key values into chat, logs,
   prompts or database rows.
9. **Reasoning-model sizing**: `deepseek-flash` emits `reasoning_content`; the
   adapter streams only user-visible `content`. With the default
   `SEREINWHILE_MAX_OUTPUT_TOKENS=512`, a complex prompt can spend the cap on
   reasoning and yield a typed empty response. Raise the max-output setting and
   the Agent budget for real use, and review the provider's current limits.
10. **Provider capability fields**: `AI_EFFORT` and `AI_MODEL_IMGINPUT` are
    recorded in the owner's local `.env`, but the current adapter is text-only
    and does not send a reasoning-effort parameter or image inputs. Wiring those
    is a follow-up.

## Backend risks found by review

These are the highest-priority correctness issues, not UI polish:

1. **P0 reduced by merged Option A; residual windows accepted.** Settlement and
   chat completion remain separate transactions. A crash after settlement commit
   but before the draft write leaves a settled orphan with no draft; recovery
   runs only at Host startup; conflict drafts are retained for review. The
   read-only `recovery` report detects orphans for operator follow-up but does
   not repair them. Draft-save failures are now recorded and surfaced when
   direct finalization also fails. See [P0-ATOMICITY.md](P0-ATOMICITY.md).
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
