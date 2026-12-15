# Web Client and UI Baseline

Status: current on `feature/SW-0034-integration` after merging SW-0037; the completion draft is backend-internal and did not change the client contract.

Owner: `src/Sereinwhile.MobileWeb` (React 19 + Vite + Tailwind 4). This is the
working local chat client, not a finished product design. The UI pages will be
redesigned later; this document records the current data flow, component
boundaries and constraints so a redesign does not break the backend contract.

## 1. Runtime entry and modes

`index.html` loads `main.tsx`. The client has two top-level modes:

- `?mode=chat` (default): the real Host client in `RealChatApp`.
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
| `app/RealChatApp.tsx` | Picks the desktop or mobile shell, owns mobile view state, sets `data-layout`/`data-theme`/`data-mobile-view`. |
| `app/useChatWorkspace.ts` | The single data hook: roster, chat capabilities, conversations, selected Agent/conversation, conversation snapshot, budget, stream state, pending user, draft restoration, image/effort send payload and send/stop/retry. |
| `app/api.ts` | Wire DTO types, JSON fetch wrapper, typed `ApiRequestError`, SSE parser. |
| `app/RealDesktopShell.tsx` | Desktop three-pane workspace: roster/conversation rail, chat, session inspector, header/footer. |
| `app/RealMobileShell.tsx` | Mobile stack: roster -> conversations -> chat, plus a host panel; safe-area-aware header and bottom navigation. |
| `app/WorkspaceLists.tsx` | `AgentRoster` and `ConversationList` with loading, error, empty and populated states; create-conversation action. |
| `app/ChatView.tsx` | Conversation log, optimistic user bubble, streaming assistant bubble, persisted/optimistic image rendering, attachment previews, reasoning-effort selector, sources, failure/retry block, activity and `PromptInput` composer. |
| `app/SessionInspector.tsx` | Desktop inspector for status, model, budget, last turn, usage and grants. |
| `app/navigation.tsx`, `app/sections.tsx`, `app/FixtureApp.tsx`, `app/fixtures.ts` | Fixture-only shell and synthetic content. Not part of the real API path. |
| `locale.en.json` | English UI strings and error-code labels. Runtime strings should stay in locale resources. |

The desktop and mobile shells share `useChatWorkspace` and the same presentational
pieces where practical. They are deliberately different layouts, not one layout
scaled down.

## 3. Data flow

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
- Desktop session inspector: status, model, budget (available/limit, settled/
  reserved), last turn, usage, grants.
- Mobile host panel: local mode, authentication boundary, Agent count, budget.
- Desktop and mobile layouts are independent; both share the same hook and wire
  contract.

Not implemented as UI pages (this is the gap the next design should address):

- Agent create/edit/configure/pause/resume/revoke. This is the host-side
  `Sereinwhile.Admin` CLI only; there is no browser admin surface.
- Recovery/health diagnostics, budget top-up, provider/route/price/credential
  setup, backup/restore.
- Conversation rename/delete, search, pagination, pinning or folders.
- Tool calls, approvals, background jobs, discovery, memory or proactive
  notifications. Image attachments are limited to the chat composer and
  persisted user-message history described above.
- Sign-in, multi-user/tenant switching, roles or per-route authorization. The
  Host is single-owner and loopback-only.
- A production theme/settings surface. Theme and layout are URL parameters.

The real mobile shell has only `Agents` and `Host` bottom navigation. `Home`,
`Discovery` and `More` exist only in the fixture shell and must not be presented
as implemented product pages.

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
- Do not invent REST endpoints for Agent management or recovery. Use the
  host-side CLI until an authenticated admin surface is designed.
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
The Docker end-to-end path is `node tests/contracts/SW-0032/runner.mjs`.

Not Run / not claimed: native MAUI/WebView, real Android WebView or iOS
WKWebView, real OS IME/keyboard, device rotation, safe-area on a physical device,
screen reader, high-contrast or 200% zoom, a live provider through the browser
matrix and production authentication. The browser matrix is Chromium automation,
not native validation; the API-level live provider smoke is opt-in and separate.

See [API_CONTRACT.md](API_CONTRACT.md) for the wire contract and
[DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) for persisted state.
