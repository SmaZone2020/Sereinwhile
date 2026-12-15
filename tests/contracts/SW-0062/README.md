# SW-0062 setup wizard, login and control center UI

This slice implements the confirmed first-run onboarding, owner login/logout
and owner-authenticated control center UI on top of the SW-0055/SW-0057 auth,
management, audit, stats and first-Agent endpoints and the SW-0060 Digital
Humanism beUI + superellipse foundation.

## Scope

- **Bootstrap/state gate:** `app/AppRoot.tsx` calls `GET /api/setup/status` and
  (for configured owner auth) `GET /api/auth/me` with same-origin cookies before
  mounting chat or management. Explicit `dev-no-auth` renders the existing chat
  workstation directly; fresh owner setup opens the wizard; configured but
  unauthenticated visits open login; authenticated owner sessions open chat,
  provider-pending/no-Agent guidance or control center. Protected-route 401s
  dispatch `sereinwhile:unauthorized` and return to login with a session-expired
  alert without keeping stale chat/control data.
- **Setup wizard:** one-time console setup code + owner credential (12-256
  characters, confirm/match, no control characters/edge whitespace) via
  `POST /api/setup/complete`; code/credential stay only in component state and
  are cleared on success (no web storage or logs). Provider step reads the
  secret-free status booleans (`configured`, `routeValid`, `secretAvailable`,
  `ready`), provider/model names, localized guidance key text and exact host env
  guidance (`SEREINWHILE_*` + referenced credential env variable + restart);
  provider endpoint/key/secretKeyName are never collected or shown and no paid
  test call is made. Provider-pending can finish into read-only guidance. When
  provider-ready and workspace empty, the first-Agent step defaults to Lvy Ma,
  100000 user-interaction budget, editable name/budget, explicit
  `model.completion` grant + all-autonomy-off explanation, calls `POST
  /api/setup/agent`, and can be skipped; existing workspaces preserve Agents and
  skip creation with clear copy.
- **Login/logout:** official Input with show/hide Base Button in the documented
  `rightIcon` slot, client + server typed errors, `Retry-After` rate-limit
  feedback, session-expired notice, `POST /api/auth/login`, `POST
  /api/auth/logout`, `GET /api/auth/me`; logout is in the desktop sidebar and
  mobile Account/settings view.
- **Control center:** owner-authenticated Agent list/detail from
  `GET /api/management/agents` (status, version, provider/model, budget ledger
  and allocations, grants), route-safe create (`POST /api/management/agents`
  body only `commandId`, `name`, `budgetLimitUnits`; model defaults to
  `HostConfiguration.Route`; no secret key/endpoint fields), model route reset
  (`PUT .../model` body only `commandId`, `expectedVersion`), version-guarded
  pause/resume/revoke with generated command ids and idempotent network retry,
  destructive revoke confirmation with permanent consequences, recent
  owner-scoped audit events (`GET /api/management/audit`) and operational stats
  (`GET /api/management/stats`). Loading/empty/error/offline/version-conflict/
  provider-pending states are handled; provider-pending disables create and chat
  with guidance while pause/resume/revoke remain available; no autonomy toggles
  are added. Dev no-auth stays chat-only; management is already fail-closed 403
  `ManagementRequiresOwnerAuth` (verified by E2E). No backend change was needed:
  `CreateManagementAgentRequest`/`ConfigureManagementAgentModelRequest` already
  default omitted route fields to the Host trusted route and reject explicit
  mismatches (`ModelRouteMismatch`); browser responses never expose
  `secretKeyName`/endpoint/credentials.
- **UI system:** official beUI Card + Input added for superellipse panels and
  form fields; approved superellipse radius tokens (`shape-surface`/`shape-card`
  20/24px, `shape-input` 14px, `shape-control` 12px) applied through documented
  `className`/`classNames`/`Card` props; token focus/error field rings, reduced
  motion (CSS reveal/transitions disabled, beUI useReducedMotion), independent
  desktop sidebar nav/logout and mobile bottom nav Chat/Control center/Account
  with safe-area padding, right-drag guard still installed at startup, en +
  zh-CN copy with browser `navigator.languages` detection/`?lang=` override, and
  `@gravity-ui/icons` app icons.

## Component provenance (rechecked 2026-12-15)

Official [beUI index](https://beui.dev/llms.txt), Input and Card docs, registry
detail JSON and theme.css were read before implementation:

| Component | Slug | Used for | Source | License |
| --- | --- | --- | --- | --- |
| Base Button | `button-base` | all actions/nav/password toggle/logout | `https://beui.dev/components/motion/button/base.md` | MIT |
| Prompt Input | `prompt-input` | existing real/dev-no-auth chat composer | `https://beui.dev/components/agents/prompt-input.md` | MIT |
| Dropdown Menu | `dropdown-menu` | existing chat effort selector | `https://beui.dev/components/motion/dropdown-menu.md` | MIT |
| Input | `input` | setup/login/control-center form fields | `https://beui.dev/components/motion/input.md` | MIT |
| Card | `card` | setup/login/guidance/control-center panels | `https://beui.dev/components/motion/card.md` | MIT |

Input docs updated 2026-11-24, Card docs updated 2026-11-25. Seven new registry
files were vendored verbatim from the current registry detail:
`components/motion/input.tsx`, `components/previews/motion/input.preview.tsx`,
`components/motion/card.tsx`, `components/previews/motion/card.preview.tsx`,
`components/motion/checkbox.tsx`, `components/motion/switch.tsx` and
`lib/sounds/toggle.ts` (checkbox/switch/toggle are part of the Card registry
file set and are vendored/pinned but not rendered). The original 44 pins and
vendor files were re-verified unchanged; `registry-pins.json` now has 51 pins.
`prepare.mjs` fetches/verifies the prompt-input, input and card registries (and
theme) for clean vendor builds; `verify.mjs` reports 51 pinned files. No vendor
file was modified. Input source imports no lucide-react icons; app icons use
`@gravity-ui/icons` through documented slots. Input's optional internal success
check SVG is not rendered (`success` prop unused), so no new icon exception was
needed; Prompt Input/Dropdown Menu remain under `EX-0006-ICON-001`.
`config/component-registry.json` records the new components/pins/usage and
`sw0062Review`.

## Verification commands

From the repository root with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = 'C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0062/runner.mjs
node scripts/quality.mjs
node scripts/backend-contracts.mjs
node tests/contracts/SW-0061/runner.mjs
node tests/contracts/SW-0017/browser.mjs
```

`SW-0062/runner.mjs` builds Host, Admin CLI and Web, creates one disposable
PostgreSQL cluster with isolated databases, starts a loopback synthetic provider
and real Host processes, obtains each one-time setup code from the isolated Host
stdout (passed to the browser phase by env only, never printed), runs the
Playwright phases and removes only its own temp resources. No live/paid call,
real secret or Docker volume is used.

## Browser coverage and screenshots

`verify.py` runs five phases against real Host processes and 34 tracked captures:

- **pending:** pre-setup access captures (no chat/management requests before
  auth resolution), validation/wrong-code errors, setup success, secret-free
  provider-pending diagnostics + env guidance + pending finish, read-only
  provider-pending workspace guidance, control-center create disabled, logout ->
  login wrong-credential error, session expiry -> login alert with no stale data,
  re-login, mobile light pending workspace with safe-area bottom nav and mobile
  Account logout, mobile dark control pending, zh-CN browser auto-detection,
  login keyboard focus/show-hide (Input field ring token + Button focus-visible),
  mocked 429 Retry-After feedback and unauth management/setup-agent 401 checks.
- **ready (provider ready + synthetic provider):** setup code -> provider ready
  diagnostics (no secret/endpoint/key name leak), first-Agent step default Lvy
  Ma/100000, validation, edited budget creation, workspace chat completion
  against the synthetic provider, control center list/detail budget/grants/audit,
  create second Agent with body omitting route/secret fields, model route reset
  with only commandId/expectedVersion, pause/resume/revoke bodies + revoke
  confirmation consequences, revoked grant/action state, stale-version conflict
  error + refresh/resume, desktop dark control center, zh-CN control center,
  1024×768 compact desktop, mobile light list/create/detail/Account logout,
  320×640 narrow overflow, mobile dark detail, reduced motion, loading/error/
  offline states, right-drag guard on the pending workspace and control center,
  and secret/storage scans.
- **skip:** first-Agent skip -> empty workspace guidance -> empty control center
  -> create Agent from control center with default Lvy Ma/100000 -> chat roster.
- **existing:** workspace seeded by Admin CLI before owner setup -> wizard skips
  Agent creation with preservation message -> exactly one existing Agent remains.
- **dev-noauth:** direct chat workstation (no setup/login/logout/owner nav) and
  management 403 `ManagementRequiresOwnerAuth`, setup 409 `SetupDisabled`, login
  409 `AuthDisabled`.

Screenshots are tracked in `screenshots/` (34 captures): setup access desktop
light / mobile dark reduced-motion / zh-CN; provider pending/ready; agent step;
skipped/existing complete; pending workspace desktop/mobile; mobile control
pending; login focus/error/session-expired/rate-limit; control center desktop
light/dark/zh-CN/compact/pending/revoke-confirm/version-conflict/loading/error/
offline; owner chat; control empty; dev no-auth; mobile light control center/
create/detail/pending workspace; mobile narrow; mobile dark detail; mobile dark
reduced-motion. Any failure captures `DEBUG-*.png`; delete debug captures before
committing.

## Evidence (2026-12-15; working tree, supervisor verification pending)

- `node scripts/quality.mjs` — all checks passed (backend builds/formats, Web and
  MobileWeb strict build, vendor verification 51 pins, SW-0060 foundation 20
  contrast checks + locale parity).
- `node tests/contracts/SW-0062/runner.mjs` — pending, ready, skip, existing and
  dev-noauth phases passed; disposable cluster stopped and removed.
- `node scripts/backend-contracts.mjs` — SW-0058, SW-0057, SW-0056 and SW-0055
  runners passed (347.1s).
- `node tests/contracts/SW-0061/runner.mjs` — matrix (0 failures), provider
  capture and Host-restart resume passed.
- `node tests/contracts/SW-0017/browser.mjs` — 40 matrix cases + interaction/
  boundary/restart resume passed; existing SW-0017/SW-0061 screenshot baselines
  restored unchanged after deterministic capture diffs.
- Not Run: native MAUI/WebView, real OS keyboard/IME, physical device safe-area/
  rotation, screen reader/high-contrast/200% zoom, Docker UI smoke, live/paid
  provider calls, release packaging, 2FA/multi-user.

## Withdrawal

Stop any Host/browser/provider processes. Remove
`tests/contracts/SW-0062`, the SW-0062 MobileWeb app files
(`AppRoot`, `SetupWizard`, `LoginScreen`, `OwnerWorkspace`, `ControlCenter`,
`OwnerNav`, `errors`, `fieldClasses` and their locale/style/owner-nav wiring),
and the 7 new pinned vendor files plus their `registry-pins.json` entries and
`prepare.mjs` multi-registry handling; revert component-registry/docs changes.
Existing SW-0006/SW-0017/SW-0060/SW-0061 vendor pins and behavior remain intact.
