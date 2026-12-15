# Web Client and UI Baseline

Status: current on local `main` after SW-0063 (owner Memory, Profile and Cognition views over the existing owner-scoped memory/profile/cognition routes and the SW-0055/SW-0057 owner auth and management contracts).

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
| `layout` | `mobile`, `desktop` | `mobile` below 768px, otherwise `desktop` |
| `theme` | `light`, `dark` | `prefers-color-scheme` |
| `view` | fixture shell view (`home`, `chat`, `discovery`, `more`) | `home` |
| `state` | fixture state (`normal`, `loading`, `error`, `empty`, `long`) | `normal` |

The real client reads `layout` and `theme` once at start. There is no in-app
theme or layout switcher. The Host serves the built client from the same origin
as the API; all API paths are relative.

## 2. Component map

| File | Responsibility |
| --- | --- |
| `app/AppRoot.tsx` | Bootstrap/auth gate (`setup/status` + `auth/me`), same-origin cookie fetches, 401 unauthorized event -> login with session-expired notice, dev-no-auth/chat routing. |
| `app/SetupWizard.tsx` | Confirmed three-step owner setup: setup code + credential/confirm, secret-free provider diagnostics with host env guidance and provider-pending finish, editable/skippable default Lvy Ma first Agent, existing-workspace preservation. |
| `app/LoginScreen.tsx` | Owner credential login with official Input + Base Button show/hide, typed errors/Retry-After feedback and session-expired notice. |
| `app/OwnerWorkspace.tsx` | Owner shell state: chat vs control center vs memory/profile/cognition vs mobile account, logout, provider-pending/no-Agent read-only guidance, desktop owner nav + sidebar logout, mobile bottom nav; shared chat workspace Agent selection. |
| `app/ControlCenter.tsx` | Owner-authenticated Agent list/detail, route-safe create, model route reset, version-guarded pause/resume/revoke with revoke confirmation, budget/grants, recent audit and stats; loading/empty/error/offline/provider-pending states. |
| `app/OwnerNav.tsx` | Official Base Button desktop nav/sidebar logout, independent mobile bottom nav (Chat/Control/Memory/Profile/Cognition/Account) and safe-area bottom padding, active `aria-current`. |
| `app/OwnerScopedShell.tsx` | Shared desktop/mobile shell and Agent selector/gate for Memory, Profile and Cognition; loading/error/empty Agent roster guidance. |
| `app/MemoryView.tsx` | Owner/Agent-scoped recall filters/results, remember fact form, explicit exclude/supersede/delete confirmations with consequences, conflict/loading/empty/error/offline states. |
| `app/ProfileView.tsx` | Style-only persona summary/edit, read-only requested permissions vs active grants explanation, profile facts list/edit/set with errors, loading and empty states. |
| `app/CognitionView.tsx` | Read-only cognition status (version/focus/pending/committed action) and read-only Host loop on/off configuration with default-off explanation; typed loading/error/offline states. |
| `app/RealChatApp.tsx` | Dev-no-auth real chat wrapper picking RealDesktopShell/RealMobileShell and mobile view state. |
| `app/useChatWorkspace.ts` | The single chat data hook: roster (with reload key after management changes), chat capabilities, conversations, selected Agent/conversation, conversation snapshot, budget, stream state, pending user, draft restoration, image/effort payload and send/stop/retry. |
| `app/api.ts` | Wire DTO types, JSON fetch wrapper with same-origin credentials and `UNAUTHORIZED_EVENT`, typed `ApiRequestError` including `retryAfterSeconds`, setup/auth/management APIs and SSE parser. |
| `app/RealDesktopShell.tsx` | Desktop chat workspace: roster/conversation rail, optional owner nav + logout, chat main area. |
| `app/RealMobileShell.tsx` | Mobile chat stack: roster -> conversations -> chat; optional owner bottom nav and composer inset handling. |
| `app/WorkspaceLists.tsx` | `AgentRoster` and `ConversationList` with loading, error, empty and populated states; create-conversation action. |
| `app/ChatView.tsx` | Conversation log, optimistic user bubble, streaming assistant bubble, persisted/optimistic image rendering, attachment previews, reasoning-effort selector, sources, failure/retry block, activity and `PromptInput` composer. |
| `app/errors.ts`, `app/fieldClasses.ts`, `app/i18n.ts` | Error-code/Retry-After mapping, documented Input classNames tokens, locale + status label + date formatting helpers. |
| `app/FixtureApp.tsx`, `app/fixtures.ts`, `app/navigation.tsx`, `app/sections.tsx` | Fixture-only shell and synthetic content. Not part of the real API path. |
| `locale.en.json`, `locale.zh-CN.json` | Runtime UI strings/error labels in both languages (parity checked by SW-0060 foundation test). |

The desktop and mobile shells share `useChatWorkspace` and the same presentational
pieces where practical. They are deliberately different layouts, not one layout
scaled down. Setup/login/control center and the SW-0063 views use the official
beUI Card, Input, Dropdown Menu (Agent selector) and Base Button components
through documented props/classNames/slots only; no vendor file or pin changed in
SW-0063.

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
   .../profile/facts/{key}`. `CognitionView` loads `GET .../cognition` and
   read-only loop flags from `GET /api/management/stats`; it never mutates
   cognition or loop configuration. All three share the Agent selected in the
   chat workspace via the official Dropdown Menu selector.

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
  updated time/committed action scope outcome time, read-only Host loop on/off
  table (Dreaming/Cognitive/Radar/WorldWatch) and default-off host-controlled
  explanation; no autonomy toggles or mutation endpoints.
- Desktop owner sidebar nav (Chat/Control center/Memory/Profile/Cognition) + sign
  out; independent mobile bottom nav (Chat/Control/Memory/Profile/Cognition/
  Account) with safe-area bottom padding and existing Account sign out.
- Shared `useChatWorkspace` Agent selection scopes memory/profile/cognition; long
  instructions/values wrap in read-only summaries while edit fields remain
  official single-line beUI Inputs (no custom textarea component).

Not implemented as UI pages:

- Recovery/health diagnostics, budget top-up, provider route/endpoint/price/
  credential setup, backup/restore. Provider keys never enter the browser.
- Conversation rename/delete, search, pagination, pinning or folders.
- Tool calls, approvals, background jobs, discovery, evolution, Radar,
  proactive notification, plugin UI or per-Agent autonomy opt-in controls
  (future SW-0064/SW-0065/SW-0070 rounds).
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
- Use only the owner-authenticated `/api/management/*` endpoints for Agent
  management and never send owner, endpoint, price, model-route or credential
  fields from the browser; route-safe create/model reset omit
  provider/model/secretKeyName so the Host trusted route applies, while explicit
  mismatches fail `ModelRouteMismatch`. Provider route/key configuration stays
  host env or Admin CLI only. Use the host-side CLI for recovery/retention.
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
reduced motion, safe area and desktop/mobile light/dark layouts. The Docker
end-to-end path is `node tests/contracts/SW-0032/runner.mjs`.

Not Run / not claimed: native MAUI/WebView, real Android WebView or iOS
WKWebView, real OS IME/keyboard, device rotation, safe-area on a physical device,
screen reader, high-contrast or 200% zoom, Docker UI smoke, live paid provider
calls or release packaging. Browser matrices are Chromium automation, not native
validation; owner auth/session/management is covered by SW-0055/SW-0057/SW-0062
and owner memory/profile/cognition is covered by SW-0063.

See [API_CONTRACT.md](API_CONTRACT.md) for the wire contract and
[DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) for persisted state.
