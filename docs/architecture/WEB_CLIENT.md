# Web Client and UI Baseline

Status: current for software release candidate `0.1.0-rc.1` (2026-12-15) on local `main`; includes SW-0073 web accessibility, localization completeness and performance/soak hardening on the v0.1 Web surface; after SW-0072 communication/Radar/Workspace, SW-0071 plugin/studios, SW-0075 tool-calling/memory UI and SW-0070 autonomy. v0.1 supported UI surface is the Web browser only; native MAUI/WebView shells and native bridges are Not Implemented / Not Run (see `docs/platform/PLATFORM_MATRIX.md`). En/zh-CN locale completeness, 24 contrast checks and asset/browser/soak budgets are enforced by `config/locales.json`, `config/performance-budgets.json`, the SW-0060 foundation check and the SW-0073 runner; 51 pinned beUI files unchanged.

Owner: `src/Sereinwhile.MobileWeb` (React 19 + Vite + Tailwind 4). This is the
working local chat client, not a finished product design. The UI pages will be
redesigned later; this document records the current data flow, component
boundaries and constraints so a redesign does not break the backend contract.

## 1. Runtime entry and modes

`index.html` loads `main.tsx`. The client has two top-level modes:

- `?mode=chat` (default): the real Host client in `AppRoot`. On load it calls
  `GET /api/setup/status` and then (when owner auth is configured) `GET
  /api/auth/me` with same-origin cookies, so chat/management data is not
  requested or rendered before auth resolves. `dev-no-auth` opens the chat
  workstation directly; fresh owner setup opens `SetupWizard`; configured but
  unauthenticated visits open `LoginScreen`; owner sessions open `OwnerWorkspace`
  (chat, provider-pending/empty guidance and `ControlCenter`).
- `?mode=fixture`: a local-only visual fixture shell in `FixtureApp`. It uses
  synthetic data in `fixtures.ts` and makes no API calls. Do not treat fixture
  copy or components as product behavior.

Supported query parameters:

| Parameter | Values | Default |
| --- | --- | --- |
| `mode` | `chat`, `fixture` | `chat` |
| `layout` | `mobile`, `desktop` | `mobile` below 768px, otherwise `desktop`; when omitted, switches automatically on viewport/zoom media changes |
| `theme` | `light`, `dark` | `prefers-color-scheme` |
| `view` | fixture shell view (`home`, `chat`, `discovery`, `more`) | `home` |
| `state` | fixture state (`normal`, `loading`, `error`, `empty`, `long`) | `normal` |

The real client reads `theme` once at start; explicit `layout` is fixed, while
an omitted `layout` follows `matchMedia("(max-width: 767px)")` changes so
viewport zoom/resize reflows into the independent mobile layout. There is no
in-app theme or layout switcher. `html lang`/`data-locale` match the detected
`en` or `zh-CN` locale (`?lang=` override, otherwise `navigator.languages`).
The Host serves the built client from the same origin as the API; all API paths
are relative. Skip-to-main was not added because beUI documents no Skip Link
component and a custom focus-visible anchor would require policy approval.

## 2. Component map

| File | Responsibility |
| --- | --- |
| `app/AppRoot.tsx` | Bootstrap/auth gate (`setup/status` + `auth/me`), same-origin cookie fetches, 401 unauthorized event -> login with session-expired notice, dev-no-auth/chat routing. |
| `app/SetupWizard.tsx` | Confirmed three-step owner setup: setup code + credential/confirm, secret-free provider diagnostics with host env guidance and provider-pending finish, editable/skippable default Lvy Ma first Agent, existing-workspace preservation. |
| `app/LoginScreen.tsx` | Owner credential login with official Input + Base Button show/hide, typed errors/Retry-After feedback and session-expired notice. |
| `app/OwnerWorkspace.tsx` | Owner shell state: chat vs control center vs tasks/tools/inbox/memory/profile/cognition/radar/world/evolution/workspace/studios vs mobile account, logout, provider-pending/no-Agent read-only guidance, desktop owner nav + sidebar logout, mobile bottom nav + section overflow menu; shared chat workspace Agent selection. |
| `app/ControlCenter.tsx` | Owner-authenticated Agent list/detail, route-safe create, model route reset, version-guarded pause/resume/revoke with revoke confirmation, budget/grants, recent audit and stats; loading/empty/error/offline/provider-pending states. |
| `app/OwnerNav.tsx` | Official Base Button desktop nav/sidebar logout (Chat/Control/Memory/Profile/Cognition/Mind/Prompt Studio/Skill Studio/Plugins/Radar/World model/Evolution/Tasks/Tools/Inbox/Workspace), independent six-item mobile bottom nav (Chat/Control/Memory/Profile/Cognition/Account) with safe-area padding/active `aria-current`, and official Dropdown Menu `MobileSectionMenu` for Tasks/Tools/Inbox/Radar/World model/Evolution/Mind/Prompt Studio/Skill Studio/Plugins/Workspace on mobile. |
| `app/OwnerScopedShell.tsx` | Shared desktop/mobile shell, mobile section menu and Agent selector/gate for Tasks, Tools, Inbox, Memory, Profile, Cognition, Mind, Prompt Studio, Skill Studio, Radar, World model, Evolution and Workspace; loading/error/empty Agent roster guidance; Plugins is owner-scoped without an Agent selector. |
| `app/MindView.tsx` | Owner/Agent-scoped durable mind state (version, values, optimistic save/conflict) and journal list/add/filter kind/source/evidence/visibility/time with cursor Load more, loading/empty/error/offline states. |
| `app/PromptStudioView.tsx` | Owner/Agent-scoped reviewed prompt templates, prompt version create/review/activate/rollback with confirmations, content/diff preview, typed unsafe-content/error/states and default-chat-unchanged copy. |
| `app/PluginsView.tsx` | Owner-scoped metadata-only plugin manifest registration, quarantine/review/enable/disable/revoke lifecycle with inline confirmations, no-code note, validation and loading/empty/error/offline states. |
| `app/SkillStudioView.tsx` | Owner/Agent-scoped text-only Skill Studio (register/review/activate/disable/revoke/view body) and deterministic Lab evaluator (Prompt/Skill/Proposal/Inline target, checks, hashes, recent runs, denied/failed states, explicit no-auto-apply copy). |
| `app/MemoryView.tsx` | Owner/Agent-scoped recall filters/results, remember fact form, explicit exclude/supersede/delete confirmations with consequences, conflict/loading/empty/error/offline states; pending memory candidate review panel with chat/cycle/model provenance, confidence, accept/dismiss/delete confirmation, loading/empty/error/offline/conflict states (SW-0075). |
| `app/ProfileView.tsx` | Style-only persona summary/edit, read-only requested permissions vs active grants explanation, profile facts list/edit/set with errors, loading and empty states. |
| `app/CognitionView.tsx` | Cognition status (version/focus/pending/committed action), per-Agent autonomy switches for Dreaming/Cognitive/ModelCognition/Radar/WorldWatch/ToolCalling/MemoryExtraction (official Switch; all default off) with model prerequisite readiness/tool-calling-requires-model guidance, explicit optimistic Save/version/conflict/error/loading/paused/revoked/provider-pending states, and read-only Host loop opt-in info; typed loading/error/offline states. |
| `app/TasksView.tsx` | Agent-scoped task list/detail, create plan validation, start/cancel confirmation, sequential checkpoint form, exact-scope approval request/cards with Approve/Reject/Revoke confirmations, conflict/expired states, and tool execution preflight + explicit confirmation with content/`isError` display. |
| `app/ToolsView.tsx` | Read-only MCP tool catalog and reviewed-skill metadata/body viewer, tool grant list/issue/revoke with confirmation and explicit empty/disabled states; links to task-detail execution. |
| `app/InboxView.tsx` | Durable Inbox list with message fields/receipts and Delivered-only Mark read without focus theft; loading/empty/error/offline states; plus `CommunicationPanel` communication policy/notifications. |
| `app/CommunicationPanel.tsx` | Owner/Agent-scoped communication policy form (default-off local-only copy, official Switch, timezone/quiet hours/daily limit/interval/value/channels/muted topics validation, inline confirmation, optimistic version/conflict/error states) and durable local notifications list with receipt/mark-read and loading/empty/error/offline states. |
| `app/RadarView.tsx` | Owner/Agent-scoped richer Radar: reviewed Host source catalog, topic list/create/edit (question, source classes/source ids/search terms, budgets, deadline, confidence, optional expiry, opt-in default off, optimistic versioned edit and opt-in confirmations/conflicts), explicit no-browser-fetch copy, expired state, selected-topic discoveries with safe HTTPS links and hash/provenance fields, loading/empty/error/offline states. |
| `app/WorkspaceView.tsx` | Owner/Agent-scoped workspace roots/grant registration/list/revoke with confirmations, file browser list/stat/read preview, bounded UTF-8 write with SHA-256/confirm, explicit allowlisted command execution with confirm/unavailable state, typed permission/escape/denial errors, loading/empty/error/offline states. |
| `app/WorldView.tsx` | Owner/Agent-scoped World project list + bounded project id input, recall filters/list (status/value/validity/provenance/hash/derived-from/version), remember form matching server bounds, conflict/duplicate presentation, Get/Supersede/Delete confirmations with consequences, long-value wrapping and loading/empty/error/offline states. |
| `app/EvolutionView.tsx` | Owner/Agent-scoped Evolution proposal list/create/detail (kind/title/rationale/64-hex source hash + optional browser SHA-256 helper), Approve/Reject/Revoke confirmations recording owner reviewer, Lab experiment start/list/detail/complete/abort with metrics, typed state conflicts and explicit no-auto-apply/install copy. |
| `app/scopeValidation.ts` | Client-side relative resource path/prefix and resource-within-prefix validation matching the Host task/grant rules; local datetime input formatting. |
| `app/RealChatApp.tsx` | Dev-no-auth real chat wrapper picking RealDesktopShell/RealMobileShell and mobile view state. |
| `app/useChatWorkspace.ts` | The single chat data hook: roster (with reload key after management changes), chat capabilities, conversations, selected Agent/conversation, conversation snapshot, budget, stream state, pending user, draft restoration, image/effort payload and send/stop/retry. |
| `app/api.ts` | Wire DTO types, JSON fetch wrapper with same-origin credentials and `UNAUTHORIZED_EVENT`, typed `ApiRequestError` including `retryAfterSeconds`, setup/auth/management APIs and SSE parser. |
| `app/RealDesktopShell.tsx` | Desktop chat workspace: roster/conversation rail, optional owner nav + logout, chat main area. |
| `app/RealMobileShell.tsx` | Mobile chat stack: roster -> conversations -> chat; optional owner bottom nav and composer inset handling. |
| `app/WorkspaceLists.tsx` | `AgentRoster` and `ConversationList` with loading, error, empty and populated states; create-conversation action. |
| `app/ChatView.tsx` | Conversation log, optimistic user bubble, streaming assistant bubble, persisted/optimistic image rendering, attachment previews, reasoning-effort selector, sources, failure/retry block, activity and `PromptInput` composer. |
| `app/errors.ts`, `app/fieldClasses.ts`, `app/i18n.ts` | Error-code/Retry-After mapping, documented Input classNames tokens, locale + status label + date formatting helpers; supported locales metadata in `config/locales.json`. |
| `app/useConfirmationKeys.ts` | Shared Escape-to-cancel and focus-on-open hooks for inline app-owned confirmations (no modal overlay, no custom controls). |
| `app/FixtureApp.tsx`, `app/fixtures.ts`, `app/navigation.tsx`, `app/sections.tsx` | Fixture-only shell and synthetic content. Not part of the real API path. |
| `locale.en.json`, `locale.zh-CN.json` | Runtime UI strings/error labels in both languages (missing/extra/empty/placeholder/duplicate-key and static `locale.*` reference checks by SW-0060/SW-0073 foundation check). |

The desktop and mobile shells share `useChatWorkspace` and the same presentational
pieces where practical. They are deliberately different layouts, not one layout
scaled down. Setup/login/control center and the SW-0063/SW-0064/SW-0065 views use
the official beUI Card, Input, Dropdown Menu (Agent/tool/class/proposal-kind/
mobile-section selectors) and Base Button components through documented
props/classNames/slots only; no vendor file or pin changed in SW-0065 (51 pinned
files unchanged).

## 3. Data flow

### Bootstrap, setup and auth

1. `AppRoot` calls `GET /api/setup/status`. In `dev-no-auth` it calls `GET
   /api/auth/me` and renders `RealChatApp` (no owner nav; management stays
   fail-closed 403 on the Host). In owner mode with `setupRequired` it renders
   `SetupWizard`; otherwise it calls `GET /api/auth/me` and renders
   `OwnerWorkspace` on 200 or `LoginScreen` on 401 without requesting chat data.
2. `SetupWizard` exchanges the one-time setup code and credential via `POST
   /api/setup/complete`, clears code/credential component state, shows the
   read-only provider booleans/provider/model and env guidance (`GET
   /api/setup/status`), and either creates the first Agent via `POST
   /api/setup/agent` or skips; existing workspaces skip creation. Provider-pending
   finishes into read-only guidance.
3. `LoginScreen` posts `POST /api/auth/login`, maps `InvalidCredentials`,
   `TooManyRequests` (`Retry-After`) and other typed codes, and `OwnerWorkspace`
   signs out with `POST /api/auth/logout`; protected-route 401 responses dispatch
   `sereinwhile:unauthorized`, returning to login with a session-expired notice.
4. `ControlCenter` loads `GET /api/management/agents`, `GET
   /api/management/audit?limit=20` and `GET /api/management/stats`; mutations use
   generated command ids + `expectedVersion`, omit route fields so the Host
   trusted route applies, refresh audit/stats and trigger a roster reload in the
   shared chat hook.
5. `MemoryView` loads `GET /api/agents/{id}/memory` with query/subject/predicate/
   limit params, posts remember/exclude/supersede/delete mutations and refreshes
   recall after each mutation; conflict 409 responses render the existing fact.
   `ProfileView` loads `GET .../profile/persona` and `GET .../profile/facts`,
   replaces persona via `PUT .../profile/persona` preserving `personaId` and
   granted requested permissions only, and upserts facts via `PUT
   .../profile/facts/{key}`. `CognitionView` loads `GET .../cognition`,
   read-only Host loop flags from `GET /api/management/stats`, and per-Agent
   autonomy flags/prerequisites from `GET .../autonomy`; toggling the seven
   official Switch controls and pressing Save sends `PUT .../autonomy` with only
   `{ expectedVersion, settings }`, displays typed conflict/prerequisite/error/
   loading states and never fakes success. All three share the Agent selected in
   the chat workspace via the official Dropdown Menu selector.
6. `TasksView` loads `GET /api/agents/{id}/tasks` (bounded newest 50 full task
   details) and selected `GET .../tasks/{taskId}`, plus `GET /api/tools` and
   `GET .../tool-grants` for execution preflight; mutations use the existing
   create/start/cancel/checkpoint/approvals/decision routes and never include
   owner or Agent body fields. `ToolsView` loads the read-only tool/skill
   catalog and grants, views skill bodies via `GET /api/skills/{name}`, and
   issues/revokes grants. `InboxView` loads `GET .../inbox` and posts Mark read
   only for Delivered items. Tool execution calls
   `POST .../tasks/{taskId}/tools/execute` only after running/grant/approval
   preflight and an explicit confirmation; results are rendered locally and
   never logged to console.
7. `RadarView` loads `GET .../radar/topics`, `GET .../radar/sources` (reviewed
   Host catalog, host-only) and selected-topic
   `GET .../radar/discoveries?topicId=...`, creates topics via `POST .../radar/topics`
   with source ids/search terms (explicit opt-in default off), edits via
   `PUT .../radar/topics/{topicId}` with `expectedVersion` and toggles opt-in via
   versioned `POST .../opted-in`; `InboxView` loads durable inbox plus
   `GET .../communication/policy` and `GET .../communication/notifications`,
   reviews/confirms policy `PUT` with `expectedVersion`, marks local
   notifications read via `POST .../read` and never sends external messages or
   opens OS popups. `WorkspaceView` loads `GET /api/workspace/roots`,
   `GET .../workspace/grants`, `GET /api/workspace/commands`, registers roots/
   grants (confirmations for revoke/write/execute) and posts bounded
   `POST .../workspace/operations` read/list/stat/write/execute requests with
   explicit write/execute confirmation and typed denial/error display.
   `WorldView` loads `GET .../world/projects` (new bounded distinct project list),
   recalls claims via `GET .../world/claims?projectId=...` and uses existing
   remember/get/supersede/delete routes with only documented body fields.
   `EvolutionView` loads `GET .../evolution/proposals` and `/experiments` (new
   bounded newest-first lists), views detail via existing GET routes, creates/
   reviews/revokes proposals and starts/gets/completes/aborts Lab experiments;
   hash helper computes SHA-256 in the browser from optional source text and
   nothing is auto-applied or installed. All three views use the shared Agent
   scope, map typed errors/conflicts, render loading/empty/error/offline states
   and never send owner/provider/credential/endpoint fields.
8. `MindView` loads `GET .../mind` and `GET .../mind/journal` with filters/cursor,
   saves working state via `PUT .../mind` with `{ expectedVersion, values }` and
   adds journal entries via `POST .../mind/journal`. `PromptStudioView` loads
   `GET .../prompts/templates`, `GET .../prompts` and version detail/diff, and
   uses `{ content }` create, review, activate and `{ targetVersion }` rollback
   routes. `PluginsView` loads `GET /api/plugins` and registers reviewed manifest
   metadata via `POST /api/plugins`; review takes `{ approve }` and lifecycle
   actions use the enable/disable/revoke routes. `SkillStudioView` uses the skill
   version routes plus `GET/POST .../lab/evaluations`; all new views block/confirm
   per required mutation, surface typed errors/conflicts/denials, never send
   owner/provider/credential fields and never claim plugin execution or automatic
   activation/application.

### Load

1. `useChatWorkspace(true)` (desktop) or `useChatWorkspace(false)` (mobile) calls
   `GET /api/roster` and `GET /api/chat/capabilities`; optional image/effort
   controls fail closed hidden when capabilities are unavailable.
2. Selecting an Agent loads `GET /api/agents/{agentId}/conversations`. Desktop
   auto-selects the first conversation; mobile waits for a user selection.
3. Selecting a conversation loads `GET /api/conversations/{id}` and
   `GET /api/agents/{agentId}/budget`.
4. `ConversationDto.messages` is the committed transcript. `lastTurn` carries
   status, error, reservation retention and final usage.

### Create

`createConversation` sends a client-generated UUID and an optional title. The
server defaults a null/blank title to `New conversation`. Repeated creates with
the same id are idempotent; a different Agent for the same id is a conflict.

### Send

`send(text, options)` where `options` can carry bounded `images` (max 4 PNG/
JPEG/WebP/GIF, validated client-side against capabilities) and the selected
`reasoningEffort`:

1. Generates a fresh `messageId` and `idempotencyKey` (both UUIDs) per call.
2. Adds an optimistic user bubble keyed by `messageId` with local previews for
   attached images.
3. Streams `POST /api/conversations/{id}/messages` with the `Fetch` abort signal.
4. Handles SSE frames:
   - `accepted`: clears the optimistic pending bubble and appends the committed
     user message.
   - `started`: records reservation id, grant id and reserved units.
   - `delta`: appends to the streaming assistant text.
   - `source`: appends a validated source reference.
   - `completed`: records usage/units and refreshes the conversation snapshot.
   - `failed`: stores the failure, keeps the draft/retry state, and refreshes.
5. `stop` aborts the fetch; the server finalizes the turn as cancelled.

`retry()` currently calls `send(lastSentText)`, which generates a **new**
message id and idempotency key. That is a deliberate "new send" semantic, not a
replay of the failed request. A UI redesign must choose one of:

- replay the original key/message id when the failure is retryable and the user
  message is already persisted; or
- keep "retry" as a new send and make the copy/charge implication explicit.

Do not silently reuse a new key for the same logical send while the original may
still complete: the server serializes one pending turn per conversation, and a
new key after a terminal failure can start a second provider call.

### Draft and failure behavior

- `userMessagePersisted` controls whether the client keeps the user bubble or
  restores the composer draft.
- `reservationRetained` is shown as a warning; it is not a refund or a promise of
  a later reply.
- A failed/cancelled last turn is shown as a note even after a reload.
- The client does not currently implement a stream cursor, reconnect or
  server-side replay. Reload the conversation instead.

## 4. Current surfaces

Implemented in the real client:

- Bootstrap/auth gate with same-origin cookie fetches, dev-no-auth direct chat,
  owner setup wizard (one-time console setup code, credential/confirm, secret-free
  provider diagnostics + host env guidance, provider-pending read-only finish),
  existing-workspace skip, editable/skippable Lvy Ma first Agent, login/logout,
  session-expiry notice and no chat-data flicker before auth resolution.
- Owner-authenticated control center with Agent list/detail (status, version,
  provider/model, budget ledger/allocations, grants), route-safe create
  (name/budget; model defaults to Host trusted route; no secret key fields),
  model route reset, expectedVersion/commandId pause/resume/revoke with explicit
  revoke confirmation, recent owner-scoped audit events, operational stats,
  loading/empty/error/offline states and provider-pending disabled create/chat
  guidance; dev no-auth remains chat-only.
- Owner-scoped Agent roster with status, provider/model and grant count.
- Conversation list with create, select, empty/loading/error states.
- Chat transcript with user/assistant roles, persisted image metadata rendered
  through the owner-scoped image endpoint (loading/error fallback), typed
  sources, streaming text, activity phase, live/final usage and auto-scroll.
- Composer with `PromptInput`, `leadingAction` attachment trigger (official Base
  Button opening the hidden native file picker) with removable previews and an
  official Dropdown Menu/Base Button reasoning-effort selector populated from
  capabilities, stop/send, IME/safe-area handling in the mobile shell, retry
  block, restored draft and error-code copy.
- Owner Memory view: Agent-scoped recall search/filters, bounded results with
  provenance/confidence/validity/derived-from/status, remember fact form,
  exclude-until/supersede/delete confirmations with consequences, refresh after
  mutation, conflict/loading/empty/error/offline/long-content states.
- Owner Profile view: style-only persona display/edit, requested-permission and
  active-grant boundary explanation (no permission grants; unsupported requests
  omitted), profile facts list/create/update with long value wrapping and typed
  states; plugin UI is not included.
- Owner Cognition view: Agent-scoped status version/focus/pending reflections/
  updated time/committed action scope outcome time; per-Agent autonomy switches
  for Dreaming/Cognitive/ModelCognition/Radar/WorldWatch using the already-
  vendored official beUI Switch (controlled props only, no vendor edits), all
  default off with explicit Host-opt-in/Agent-available copy, ModelCognition
  provider-route/model-grant/budget prerequisite rows and provider-pending
  guidance, optimistic version Save with loading/conflict/typed error and
  paused/revoked notices while settings remain storable, read-only Host loop
  opt-in table and default-off explanation.
- Owner Tasks/approvals view: Agent-scoped task list/detail, create plan
  validation (1–16 steps/deadline/maxCheckpoints), start, cancel confirmation,
  sequential checkpoint validation, approval request form, exact-scope approval
  cards with Approve/Reject/Revoke confirmations/consequences, loading/empty/
  error/offline/expired/stale-conflict states, and running/grant/approval
  preflighted tool execution with explicit confirmation and result/`isError`
  display; no automatic execution or console result logging.
- Owner Tools view: read-only configured MCP tool catalog, reviewed-skill
  metadata and body viewer, tool grant list/issue/revoke (catalog-only tool,
  safe relative prefix, class, future expiry <=365 days) and explicit empty/
  disabled states when no tools/skills are configured.
- Owner Inbox view: durable items with kind/title/body/evidence/topic/status/
  reason/times/receipt, Delivered-only Mark read without focus theft and
  loading/empty/error/offline states.
- Owner Radar view: topic list/create validated within backend bounds (question,
  source classes, max sources/discoveries, future deadline, min confidence,
  optional future expiry, explicit opt-in default off), opt-in enable/pause with
  clear no-network-when-off/opted-in consequence copy, expired state disabling new
  opt-in, selected-topic discovery list (URL/title/hash/confidence/source class/
  published/observed) with safe HTTPS external links rendered without automatic
  fetch, and loading/empty/error/offline states.
- Owner World model view: project list from the new bounded `GET .../world/projects`
  plus bounded project-id input, recall filters (subject/predicate/at), claim
  list with status/value/validity/provenance/source hash/derived-from/version,
  remember form with server-matching validation, clear conflict (different
  value) vs duplicate (identical value) presentation, Get/Supersede/Delete
  confirmations with consequences, long-value wrapping and all typed states.
- Owner Evolution/Lab view: proposal list/detail/create (Skill/Prompt/Rule/
  Plugin, title/rationale, exact 64-hex source hash plus optional browser
  SHA-256 helper), Approve/Reject/Revoke confirmations recording the owner
  reviewer, Lab experiment start (hypothesis)/list/detail/complete (metrics)/
  abort, typed state-conflict display, persistent no-auto-apply/install copy and
  all typed states.
- Desktop owner sidebar nav (Chat/Control center/Memory/Profile/Cognition/Mind/
  Prompt Studio/Skill Studio/Plugins/Radar/World model/Evolution/Tasks/Tools/
  Inbox) + sign out; independent six-item mobile bottom nav (Chat/Control/Memory/
  Profile/Cognition/Account) with safe-area bottom padding and existing Account
  sign out, plus official Dropdown Menu overflow menu for Tasks/Tools/Inbox/
  Radar/World model/Evolution/Mind/Prompt Studio/Skill Studio/Plugins in owner
  mobile headers.
- Shared `useChatWorkspace` Agent selection scopes tasks/tools/inbox/memory/
  profile/cognition/mind/prompts/skills/radar/world/evolution (Plugins is
  owner-scoped); long instructions/values wrap in read-only summaries while edit
  fields remain official single-line beUI Inputs (no custom textarea component).

Not implemented as UI pages:

- Recovery/health diagnostics, budget top-up, provider route/endpoint/price/
  credential setup, backup/restore. Provider keys never enter the browser.
- Conversation rename/delete, search, pagination, pinning or folders.
- Plugin runtime installation/execution/sandbox or capability authorization UI,
  Skill runtime routing/execution, autonomous background tool-calling runs or
  automatic memory commit, background jobs, OS/external notification channels.
  SW-0071 adds metadata-only plugin lifecycle, durable Mind/Journal/Prompt
  Studio, Skill Studio and deterministic Lab UI (no code execution, no
  auto-apply). Tasks, manual approvals, tool grants, MCP/skill read-only catalog,
  explicit tool execution and durable Inbox are implemented in SW-0064;
  Radar/World/Evolution/Lab owner UI is implemented in SW-0065; per-Agent
  autonomy settings and the opt-in bounded model-driven cognitive cycle are
  implemented in SW-0070; SW-0075 adds the seven autonomy switches, owner-
  triggered bounded tool-call runs (ReadOnly auto-execution / Mutating+External
  approval-only) and memory candidate review UI; SW-0072 adds communication
  policy/local-inbox notifications, richer Radar controls and Workspace UI.
  The browser never runs a background loop, tool-call cycle or evolution
  auto-apply/install.
- Multi-user/tenant switching, roles, OIDC or per-route authorization. The Host
  is single-owner; remote single-owner TLS/token remains a host profile.
- A production theme/settings surface. Theme and layout are URL parameters.

`Home`, `Discovery` and `More` exist only in the fixture shell and must not be
presented as implemented product pages. Fixture mode remains synthetic and makes
no API calls.

## 5. Design-system constraints

These are repository rules, not suggestions:

- Read <https://beui.dev/llms.txt> and the actual official component docs before
  implementing UI. Only components documented by beUI are authorized by default.
- Do not build visible controls from raw HTML/CSS/Tailwind/SVG or another library.
  Do not modify official component internals or bypass the rule with wrappers.
  CSS/Tailwind are for structural layout, responsive sizing, scrolling and
  approved global tokens. Native platform controls are for OS-owned
  interactions; custom visible native/HTML controls need approval.
- Use Source Han Serif SC for semantic headings, vivo Sans for general UI, and
  `@gravity-ui/icons` for icons. No other icon library or hand-drawn icon set
  without approval.
- Use approved superellipse tokens with the declared compatibility fallback.
- Treat desktop and mobile as independent designs sharing data/business logic.
  Desktop is a workstation; mobile is touch-first. Avoid redundant cards, nested
  decorative containers, double padding, arbitrary absolute positioning and
  overflow masking.
- Define scroll ownership and responsive collapse priorities. Preserve essential
  help, error and permission copy; avoid default subtitles, eyebrow labels,
  marketing copy, duplicate descriptions and decorative heading icons.
- Runtime UI strings belong in locale resources; source identifiers and comments
  are English.

## 6. Wire-contract rules for a redesign

A UI redesign may change layout, navigation and component composition. It must
not change these without a backend contract review:

- The owner is never selectable in the browser; do not add owner, endpoint,
  price, model-route or credential fields to a request.
- Agent selection is per owner; a conversation selects its Agent on the server.
  Do not send an Agent id on `POST /messages`.
- Keep `messageId` stable for one logical user message. Use one idempotency key
  per logical send and decide retry semantics explicitly.
- Treat `accepted` -> `started` -> `delta`/`source` -> `completed`/`failed` as
  an unordered-optional prefix plus one terminal event. Do not assume deltas or
  sources exist; do not wait for `accepted` if a replay returns `completed`.
- Stop at the first terminal event. Do not render a completed assistant message
  from deltas alone; use the committed `completed.message` or a conversation
  reload.
- Preserve `userMessagePersisted` and `reservationRetained` semantics in failure
  UI. Do not describe retained budget as a refund.
- Use only the owner-authenticated `/api/management/*` and
  `/api/agents/{agentId}/autonomy` endpoints for Agent management/autonomy and
  never send owner, endpoint, price, model-route or credential fields from the
  browser; route-safe create/model reset omit provider/model/secretKeyName so
  the Host trusted route applies, while explicit mismatches fail
  `ModelRouteMismatch`. Autonomy PUT bodies carry only `{ expectedVersion,
  settings: { dreaming, cognitive, modelCognition, radar, worldWatch, toolCalling,
  memoryExtraction } }`; never claim success without the returned
  version/settings. Memory candidate review writes use only
  `/api/agents/{agentId}/memory/candidates` owner-authenticated routes with no
  owner/provider/secret body fields and show server conflict/error codes without
  fake success. Provider route/key
  configuration stays host env or Admin CLI only. Use the host-side CLI for
  recovery/retention.
- Keep the API DTO field names and casing; the client types in `api.ts` mirror
  the Host DTOs. Additive server fields should be backward-compatible, but no
  formal versioning is claimed.

## 7. Build and verification

```sh
npm --prefix src/Sereinwhile.MobileWeb run build
npm --prefix src/Sereinwhile.MobileWeb run verify
```

The full browser contract matrix (disposable PostgreSQL + synthetic provider +
Chrome) is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0017/browser.mjs
```

It covers 40 layout/state cases, the request boundary, Host-restart resume and
desktop/mobile light/dark screenshots under
`tests/contracts/SW-0017/screenshots/`. The browser runner modifies those
screenshots; restore them after a run unless the visual change is intentional.
The owner setup/login/control-center browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0062/runner.mjs
```

It builds Host/Admin/Web, starts a disposable PostgreSQL cluster, a loopback
synthetic provider and real Host processes for pending/ready/skip/existing/
dev-no-auth phases, and writes 34 screenshots under
`tests/contracts/SW-0062/screenshots/`. The SW-0063 Memory/Profile/Cognition
browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0063/runner.mjs
```

It runs main and cognitive-loop phases against disposable PostgreSQL and real
Host processes, writes bounded screenshots under `tests/contracts/SW-0063/
screenshots/`, and covers memory lifecycle/conflicts, permission-safe persona/
facts, cognition/loop status, error/loading/offline, zh-CN, keyboard/focus,
reduced motion, safe area and desktop/mobile light/dark layouts. The SW-0064
Tasks/Tools/Inbox browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0064/runner.mjs
```

It starts disposable PostgreSQL, a loopback synthetic provider, a local mock MCP
stdio fixture and a reviewed-skill fixture for `main` and `empty` Host phases,
writes 37 screenshots under `tests/contracts/SW-0064/screenshots/`, and covers
task plans/checkpoints, exact-scope approval request/decisions, grant issue/
revoke, read-only skills, ReadOnly and External approval-gated tool execution +
`isError`, Inbox list/read, error/loading/empty/offline/conflict/expired, zh-CN,
dark/light, reduced motion, keyboard/focus, safe area and 320/390 mobile layouts.
The SW-0065 Radar/World/Evolution browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0065/runner.mjs
```

It starts disposable PostgreSQL and a loopback synthetic provider against a real
Host, seeds Radar discoveries directly in the disposable database, writes 31
screenshots under `tests/contracts/SW-0065/screenshots/`, and covers Radar topic
create/opt-in/pause/expired/discovery fields+safe links, World project list/
remember/conflict/duplicate/derived/recall/get/supersede/delete/long values,
Evolution proposal create/hash-helper/detail/review/reject/revoke/conflict and
Lab experiment start/detail/complete/abort/list, plus loading/empty/error/
offline, zh-CN, dark/light, reduced motion, keyboard/focus, safe area and
320/390 mobile layouts. The SW-0070 Cognition autonomy browser/backend contract
is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0070/runner.mjs
```

It runs disposable-PostgreSQL real-Host autonomy API, provider-not-ready,
dev-no-auth, all-loop opt-in/restart, model-cognition/ledger/motivation/restart,
fail-closed and secret-scan phases, then Playwright desktop/mobile light/dark/
reduced-motion/zh-CN cognition states and writes screenshots under
`tests/contracts/SW-0070/screenshots/`. The SW-0075 tool-calling and reviewed
memory extraction contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0075/runner.mjs
```

It uses disposable PostgreSQL, a loopback synthetic provider and a local mock
MCP stdio fixture to cover migration 16/autonomy flags/auth/dev-no-auth denial,
Host env gating, read-only grant execution with ledger/audit, approval-only
mutating/external proposals and explicit owner approval through the existing
execution endpoint, paused/revoked/revoked-grant/budget-denied/malformed
fail-closed paths, pending memory extraction provenance/accept/conflict/
reject/delete/disable/restart, secret/private-reasoning scans, and Playwright
desktop/mobile light/dark/reduced-motion/zh-CN Cognition switches and Memory
review controls with 22 screenshots under `tests/contracts/SW-0075/screenshots/`.
The SW-0071 Plugins/Mind/Prompt Studio/Skill Studio/Lab browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0071/runner.mjs
```

It uses disposable PostgreSQL, a loopback synthetic provider and real Host
processes to cover migration 17, plugin manifest lifecycle/validation/audit/
restart, Mind/Journal filters/cursor/restart, Prompt Studio create/review/
activate/diff/rollback with the active prompt observed in the synthetic chat
system prompt and restored after rollback, Skill Studio lifecycle denials,
deterministic Lab checks/repeatability/no-auto-apply, dev-no-auth 403 denials,
secret scans and Playwright desktop/mobile light/dark/reduced-motion/zh-CN plus
loading/error/offline/conflict/denied states with 36 screenshots under
`tests/contracts/SW-0071/screenshots/`. The SW-0072 communication/Radar/
workspace browser contract is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0072/runner.mjs
```

It covers migration 18, owner-authenticated communication policy/local delivery/
notification read/limits/quiet hours/gating/audit fail-closed, workspace roots/
grants/real filesystem/escape/junction/hash/execute/allowlist/audit, richer
Radar source/search/version/loopback-fetch/autonomy/opt-in/pause/env gating,
restart persistence, secret/body scans, and Playwright desktop/mobile light/dark/
reduced-motion/zh-CN/320/390 with 19 screenshots under
`tests/contracts/SW-0072/screenshots/`. SW-0063 and SW-0070 screenshot
baselines are intentionally refreshed for the new review panel and switches.
The SW-0073 browser accessibility, localization and performance/soak runner is:

```sh
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0073/runner.mjs
```

It builds Host/Web, starts a disposable PostgreSQL cluster and real Host with
the loopback synthetic provider for a bounded API soak (30 read/write
iterations, response-time caps, stable `profile_fact` row count), then runs
Playwright/Chromium browser checks for language detection/override and
`html lang`, landmarks/accessible names/aria snapshot/live errors, keyboard
focus, Escape-cancelled confirmations, reduced motion, forced-colors emulation,
200% viewport-derived zoom and 320px reflow, >=44px touch targets, localized
SW-0072 workspace values, initial load/API/DOM/listener budgets and bounded
view-cycle soak. Budgets live in `config/performance-budgets.json` and are
checked against the built dist by `tests/spikes/SW-0060/check-foundation.mjs`
together with strict locale completeness (`config/locales.json`). 11 bounded
screenshots are written under `tests/contracts/SW-0073/screenshots/`.
The Docker end-to-end path is `node tests/contracts/SW-0032/runner.mjs`.

SW-0074 release-candidate `0.1.0-rc.1` verification re-ran the complete local
browser matrix against real disposable Host/PostgreSQL/synthetic provider
environments: SW-0017 browser (40 matrix cases + interaction + resume after Host
restart), SW-0061 (images/effort + restart persistence), SW-0062 (5 setup/auth/
control phases), SW-0063 (main + loops), SW-0064 (main + empty), SW-0065
(main), SW-0070, SW-0071, SW-0072, SW-0073 (API/browser budgets) and SW-0075,
plus SW-0060 (11 fixture screenshots) and SW-0006 (64 fixture cases/67
screenshots). Intentional baseline refreshes updated the stored screenshots
(SW-0017 8, SW-0061 17, SW-0062 34, SW-0063 27, SW-0064 37, SW-0065 31,
SW-0070 16, SW-0071 36, SW-0072 15, SW-0073 10, SW-0075 22 changed PNGs; all
tracked baselines re-verified), with no DEBUG captures or build artifacts
committed. SW-0073's bounded run observed API soak p95 572.4 ms/max 690.0 ms
(30 iterations/120 requests, stable `profile_fact` row count 1) and initial load
241.3 ms/7 API requests/125 initial-275 peak DOM nodes/0 listener-interval-DOM
growth, all within `config/performance-budgets.json`. SW-0017 browser (matrix
timeout/resume timing) and SW-0061 (effort-menu/attachment timing) required
isolated retries documented in `docs/releases/v0.1.0-rc.1.md`; SW-0065 verify
assertions were updated to match SW-0072's versioned rich Radar payloads.
Docker image build/runtime smoke and live/paid calls remain Not Run. See
`docs/releases/v0.1.0-rc.1.md` and `TODO.md` SW-0074.

Not Run / not claimed: native MAUI/WebView (Windows/macOS/Android/iOS shells and
native bridge are not implemented in v0.1), real OS IME/keyboard, physical
safe-area/rotation/touch devices, real screen reader (VoiceOver/Narrator/
TalkBack), OS high-contrast settings, native WebView 200% zoom, multi-tab/
multi-user, Firefox/WebKit/Safari, Docker image build/runtime smoke (daemon
unavailable this round), live paid provider calls, real multi-hour soak and
release tag/push/publish (tag/push/publish pending explicit owner
authorization; local `0.1.0-rc.1` packaging prepared). Playwright
reduced-motion/forced-colors/keyboard/touch/viewport-zoom and accessibility-tree
checks are browser automation/emulation, not native validation; the SW-0073
runner does not claim real device or screen-reader coverage. Owner
auth/session/management is covered by SW-0055/SW-0057/SW-0062, owner
memory/profile/cognition by SW-0063, owner tasks/tools/inbox by SW-0064, owner
Radar/World/Evolution by SW-0065, per-Agent autonomy/Cognition controls plus the
opt-in model cycle by SW-0070, tool-calling/memory-review controls by SW-0075
and Plugins/Mind/Prompt Studio/Skill Studio/Lab views by SW-0071.

See [API_CONTRACT.md](API_CONTRACT.md) for the wire contract and
[DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) for persisted state.
