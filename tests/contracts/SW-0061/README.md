# SW-0061 chat images and reasoning-effort control

This slice adds the real chat image attachment/preview/history UX and per-turn
reasoning-effort selector with the bounded backend persistence and API they
need. It builds on the SW-0060 beUI + superellipse Digital Humanism foundation
and keeps the SW-0017 chat streaming/cancel/retry/citation/budget behavior.

## Scope

- **Image persistence:** migration `13:chat-images` (`0004-chat-images.sql`)
  adds `sereinwhile.chat_message_image` scoped by owner/Agent/conversation/
  message with ordered ordinals, PNG/JPEG/WebP/GIF allowlist, max 4 images,
  max 1,500,000 decoded bytes, parent message cascade and internal content hash.
  `ChatStore.BeginTurnAsync` stores decoded bytes atomically with the user
  message/turn; `ReadMessagesAsync` returns only bounded metadata; draft
  recovery and Host restart preserve images; idempotency binds ordered image
  payload identities (media type, byte length, SHA-256) and rejects mismatched
  replays with `IdempotencyConflict`.
- **Image API:** `MessageDto.images` exposes `{imageId, mediaType, byteLength}`;
  `GET /api/conversations/{conversationId}/messages/{messageId}/images/{imageId}`
  returns exact stored bytes with stored `Content-Type`,
  `X-Content-Type-Options: nosniff` and `Cache-Control: no-store`; missing or
  cross-owner/Agent/message ids return 404 `ImageNotFound`.
- **Capabilities/effort:** owner-authenticated `GET /api/chat/capabilities`
  returns image input flag, image bounds/allowed types, default reasoning
  effort and Host effort options (no secrets/endpoint/price/owner). Optional
  `SendMessageRequest.reasoningEffort` is normalized lowercase, validated
  before SSE start against supported values and Host `AI_EFFORT` /
  `SEREINWHILE_EFFORT_OPTIONS` options (400 when unsupported/disabled/empty;
  omitted uses Host default), and passed to `ModelChatRequest` without logging
  or persisting private reasoning.
- **UI:** real desktop/mobile composer adds an official Base Button image
  trigger opening a hidden native file input, client validation matching
  capabilities (count/types/size), removable previews using official Base
  Button, persisted user-message image rendering from metadata via the image
  endpoint with blob URLs and loading/error fallback, and an official Dropdown
  Menu + Base Button reasoning-effort selector populated from capabilities
  (default follows capabilities; hidden when image input disabled or no effort
  options). en + zh-CN copy added; fixture mode adds an `images` preview state.
  Hidden native file input is OS-owned interaction; no visible custom control,
  vendor edit or direct lucide import was added.
- **Right-button drag guard:** `app/rightDragGuard.ts` (installed at startup)
  tracks right-button pointer gestures, captures the pointer after the drag
  threshold, cancels page-level contextmenu/selectstart/dragstart/auxclick and
  pointer/mouse move defaults while right-dragging, clears state on release/
  cancel/Escape/blur/visibility change, and exposes `data-right-button-down` /
  `data-right-dragging` attributes for approved CSS styling. It prevents
  Edge/Chromium page-level right-drag side effects (selection, native drag,
  auxclick, context menu); browser-level or extension mouse gestures remain
  outside the web platform sandbox. Verified in `verify.py` matrix.

## Component provenance (rechecked 2026-12-15)

Official [beUI index](https://beui.dev/llms.txt), Base Button, Prompt Input and
Dropdown Menu docs were read before implementation. Only the already-vendored
44-file snapshot was used through documented exports/props/slots/className:

| Component | Slug | Used for | Source | License |
| --- | --- | --- | --- | --- |
| Base Button | `button-base` | image trigger, preview remove, effort trigger | `https://beui.dev/components/motion/button/base.md` | MIT |
| Prompt Input | `prompt-input` | documented `leadingAction` composer slot | `https://beui.dev/components/agents/prompt-input.md` | MIT |
| Dropdown Menu | `dropdown-menu` | documented radio menu for effort with `shape-card` panel className | `https://beui.dev/components/motion/dropdown-menu.md` | MIT |

No vendor file was modified; `registry-pins.json` was unchanged and `verify.mjs`
still verifies 44 pinned files. Dropdown Menu's built-in check icon renders
internally under the recorded `EX-0006-ICON-001` exception scope update; app
icons are `@gravity-ui/icons`. Superellipse shapes use approved `shape-control`,
`shape-card` and `shape-small` tokens via documented className props.

## Verification commands

From the repository root, with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = 'C:\Program Files\PostgreSQL\18\bin'
dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release
node tests/contracts/SW-0017/runner.mjs
node tests/contracts/SW-0058/runner.mjs
node tests/contracts/SW-0061/runner.mjs
node scripts/quality.mjs
node scripts/backend-contracts.mjs
```

`SW-0061/runner.mjs` builds the Host and Web client, creates a disposable
PostgreSQL cluster, starts a loopback synthetic provider and the real Host with
`SEREINWHILE_IMAGE_INPUT=1`, `SEREINWHILE_REASONING_EFFORT=medium` and
`SEREINWHILE_EFFORT_OPTIONS=low,medium,high`, verifies capabilities, runs the
Chrome matrix, restarts only the Host and verifies persisted image history
resume, then removes only its temp resources. It makes no external or paid
call.

## Browser coverage and screenshots

`verify.py --phase matrix` covers desktop 1440×900 and mobile 390×844 in light
and dark with upload, preview, effort selection (`High`), send, persisted image
render and metadata API assertions; image validation (type/1.5 MB/5-image
limit/removal); effort menu keyboard (Tab focus ring, Enter/Arrow/Enter, Escape
focus return, checked item); reduced-motion mobile; image endpoint 404 fallback;
320×640 narrow attachments and 390×430 keyboard viewport; 390×844 safe-area
insets; capabilities-disabled hidden controls with plain chat still working;
and zh-CN copy. `--phase resume` verifies desktop light and mobile dark after
Host restart: image metadata, bytes endpoint, blob image render, assistant text
and citation survive.

Screenshots are tracked in `screenshots/` (17 captures): desktop/mobile
light/dark persisted-image turns, attachment preview, effort menu/focus,
image-error fallback, reduced-motion, narrow/keyboard/safe-area, disabled
controls, zh-CN and desktop/mobile resume. Any failure captures `DEBUG-*.png`;
delete debug captures before committing.

## Evidence (2026-12-15; supervisor verified quality and SW-0061 runner)

- `node tests/contracts/SW-0017/runner.mjs` — migration, seed (including image
  persistence/validation/replay/recovery/effort) and restart phases passed.
- `node tests/contracts/SW-0058/runner.mjs` — offline checks plus disposable-PG
  contract suite passed, including capabilities auth/secret-free checks, stored
  image metadata/bytes endpoint headers/isolation, and per-request effort
  forwarding/rejection.
- `node tests/contracts/SW-0061/runner.mjs` — capabilities check, matrix (0
  failures), provider capture (5 high-effort image requests, no secrets),
  Host-restart resume passed.
- `node scripts/quality.mjs` — all checks passed (all backend builds/formats,
  web strict build/vendor verify, SW-0060 foundation check).
- `node scripts/backend-contracts.mjs` — SW-0058, SW-0057, SW-0056 and SW-0055
  runners all passed (312.8s; SW-0056/SW-0057 expectations updated to the
  13-row migration chain).
- `node tests/contracts/SW-0017/browser.mjs` — 40 matrix cases plus interaction
  checks, request boundary and Host-restart resume passed; existing tracked
  screenshots were unchanged after restoring unintentional nondeterministic
  capture diffs.
- `py -3 tests/spikes/SW-0006/verify.py` — 64 fixture matrix cases, 0 failures;
  `py -3 tests/spikes/SW-0060/verify.py` — 0 failures. Existing fixture
  baselines were unchanged.
- Not Run: native MAUI/WebView, real OS file-picker dialog/IME/keyboard,
  physical device safe areas/rotation, screen reader/high-contrast/200% zoom,
  Docker UI smoke, live/paid provider calls, release packaging.

## Withdrawal

Stop any Host or browser test processes. Remove `tests/contracts/SW-0061`, the
`SW-0061` additions in MobileWeb real chat/fixture state/locales/registry and the
SQL migration `0004-chat-images.sql` plus migration catalog entry, and revert
the additive Host/Chat/Persistence API fields, tests and docs. Existing
SW-0017/SW-0058/SW-0060 data and behavior remain otherwise intact.
