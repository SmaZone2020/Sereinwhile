# SW-0063 memory, profile and cognition owner UI

This slice adds owner-authenticated Memory, Profile/persona/facts and
Cognition/loop-status views on top of the SW-0060/0061/0062 beUI +
superellipse Digital Humanism foundation and the existing owner-scoped Host
memory, profile, cognition and management stats routes. SW-0070 later added
per-Agent autonomy switches and the autonomy API to the Cognition view (see
`tests/contracts/SW-0070/README.md`); this runner's Cognition assertions and
screenshots were updated for those controls and explicit per-Agent loop opt-in.

## Scope

- **Navigation and shell:** `app/OwnerNav.tsx` extends the authenticated
  desktop sidebar (Chat, Control center, Memory, Profile, Cognition, sign out)
  and the independent mobile bottom nav (Chat, Control, Memory, Profile,
  Cognition, Account with existing sign out) with active `aria-current`, safe
  area bottom padding and 44px+ touch targets. `app/OwnerScopedShell.tsx`
  provides the shared desktop/mobile shell and Agent scope selector/gate using
  the vendored official Dropdown Menu/Base Button/Card/Input components; the
  selected chat workspace Agent is shared across the three views. Missing or
  empty Agent rosters show explicit loading/error/empty guidance.
- **Memory (`app/MemoryView.tsx`):** recalls owner/Agent-scoped facts with
  query/subject/predicate/limit controls and renders bounded results (value,
  subject/predicate, status, source kind/reference/source id/observed time,
  confidence, validity, excluded-until when present, derived-from, version).
  Remember-fact form validates and submits subject/predicate/value/source kind/
  source reference/confidence/validity (server source observation time and
  client-generated source id; no owner/provider/credential fields). A 409
  overlap renders a typed conflict warning containing the existing fact.
  Exclude (future `until`), supersede and delete each require explicit
  confirmation with consequence copy, focus the confirmation, validate future
  exclude time, send only the documented request shape and refresh recall after
  mutation. Loading, empty, typed error, offline, long value/path wrapping,
  focus/error announcements and notice states are handled.
- **Profile (`app/ProfileView.tsx`):** loads persona and profile facts
  independently with typed loading/error/offline/empty states. Persona summary
  and edit cover name/tone/instructions (add/remove up to 32; each up to 8,000
  characters; total 24,000). Requested permissions are read-only, explained as
  style-only and unable to exceed active Agent grants, and unsupported existing
  requests are visibly warned and omitted on save; the UI never adds
  permissions. Saving preserves existing `personaId` and granted requested
  permissions through the existing `PUT .../profile/persona` endpoint. Profile
  facts are listed via the new bounded owner/Agent-scoped `GET
  /api/agents/{agentId}/profile/facts` endpoint and set/updated via existing
  `PUT .../profile/facts/{key}` with long values wrapping in the list. No plugin
  UI is included.
- **Cognition (`app/CognitionView.tsx`):** loads `GET /api/agents/{agentId}/
  cognition` and displays version, focus, pending reflections, updated time and
  committed action/scope/expected outcome/proposal/time/version or an explicit
  empty-committed state. Loads read-only loop on/off/interval state for
  Dreaming/Cognitive/Radar/WorldWatch from `GET /api/management/stats`, with
  concise copy that background/model-driven autonomy is off by default and
  Host-controlled. The loop table contains no toggles/checkboxes/buttons and no
  cognition or stats mutation route is called. Loading, typed error, offline,
  loop-unavailable and empty states are explicit.
- **Minimal Host addition:** `ProfileFactListDto` and
  `GET /api/agents/{agentId:guid}/profile/facts` reuse existing
  `PostgresProfileStore.ListFactsAsync` (bounded 64, ordered by key) and
  `HostAgentGuard`; existing profile fact get/put semantics are unchanged. No
  schema migration or vendor change was needed.
- **i18n/a11y/visual:** `locale.en.json` and `locale.zh-CN.json` add parity keys
  for every new string (en + zh-CN browser detection verified by SW-0060
  foundation check and SW-0063 zh captures). Approved superellipse shape classes
  and frontend tokens are applied through documented component props; reveals
  are restrained and disabled under reduced motion; keyboard nav/focus rings,
  confirmation focus, error/status roles, safe area, 320/390 widths, long
  content wrapping and light/dark are covered. No marketing copy, eyebrows,
  fake stats, custom visible controls, vendor edits or direct lucide imports.

## Component provenance (rechecked 2026-12-15)

Official [beUI index](https://beui.dev/llms.txt) and the already-reviewed docs
for Base Button, Card, Input and Dropdown Menu were used. No new component was
added, no pin was refreshed or added (51 pins unchanged) and no exception
changed. The beUI index has no generic Textarea component, so long persona
instructions/fact values use official single-line Input fields for editing and
wrap in read-only summaries rather than a custom visible control.

| Component | Slug | Used for | Source | License |
| --- | --- | --- | --- | --- |
| Base Button | `button-base` | navigation, actions, confirmations, retry/refresh | `https://beui.dev/components/motion/button/base.md` | MIT |
| Card | `card` | Memory/Profile/Cognition panels and empty Agent guidance | `https://beui.dev/components/motion/card.md` | MIT |
| Input | `input` | recall/write/profile/persona/fact/exclude-until fields | `https://beui.dev/components/motion/input.md` | MIT |
| Dropdown Menu | `dropdown-menu` | Agent scope selector radio items | `https://beui.dev/components/motion/dropdown-menu.md` | MIT |

## Verification commands and outcomes (2026-12-15, working tree)

From the repository root with PostgreSQL 18 tools (`PG_BIN` set):

```powershell
$env:PG_BIN = 'C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0063/runner.mjs
node scripts/quality.mjs
node tests/contracts/SW-0058/runner.mjs
node tests/contracts/SW-0062/runner.mjs
node tests/contracts/SW-0061/runner.mjs
node tests/contracts/SW-0017/browser.mjs
```

- `node tests/contracts/SW-0063/runner.mjs` — passed both phases (`main` and
  `loops`); disposable cluster stopped and removed; 27 screenshots under
  `screenshots/`; no live/paid call, real secret, Docker volume or `.env`/TLS
  file touched.
- `node scripts/quality.mjs` — `[quality] all checks passed` (backend
  builds/formats including Host/Admin/32 projects, Web + MobileWeb strict builds,
  51 pinned vendor files verified, SW-0060 foundation: 20 contrast checks, 24
  locale sections/parity and built superellipse/focus/reduced-motion rules).
- `node tests/contracts/SW-0058/runner.mjs` — passed offline contract checks and
  real-Host phases, including updated profile facts list/scope assertions
  (`GET .../profile/facts` returns stored facts for the owning Agent, empty for a
  second Agent and 404 for unknown Agent).
- `node tests/contracts/SW-0062/runner.mjs` — passed pending/ready/skip/existing/
  dev-no-auth phases after updating its mobile-nav count assertion from 3 to 6
  items; 21 owner-shell screenshots were refreshed intentionally because the
  desktop sidebar/mobile bottom nav now include the new views.
- `node tests/contracts/SW-0061/runner.mjs` — passed matrix, provider and
  Host-restart resume checks on rerun (first run hit a pre-existing flaky
  `desktop-effort-keyboard` menu-open timeout unrelated to owner nav; rerun
  passed 0 failures); its screenshots were restored unchanged.
- `node tests/contracts/SW-0017/browser.mjs` — passed 40 matrix cases plus
  interaction/boundary/restart-resume checks; screenshots restored unchanged.
- SW-0060 and SW-0006 fixture browser checks through the local preview server:
  `py -3 tests/spikes/SW-0060/verify.py` 0 failures and `py -3
  tests/spikes/SW-0006/verify.py` 64 cases 0 failures; screenshots restored
  unchanged.

## Browser coverage and screenshots

`verify.py` starts in `runner.mjs` with fresh Host processes and disposable
PostgreSQL databases for two phases. It blocks non-local requests and prints no
setup code/credential/secret.

- **main:** setup wizard owner credential + Agent creation and keyboard
  navigation into Memory with focus-visible ring; recall validation and input
  focus ring; remember validation, timezone fact with validity (request body
  shape checked), long value/source path fact, overlapping conflict display,
  query/subject/predicate/limit recall; exclude confirmation/cancel/invalid-time/
  future-time/mutation/refresh, supersede confirmation/history copy/refresh,
  delete confirmation/cancel/derived-deletion copy/refresh; remaining active fact;
  Control center second Agent creation and Agent-selector scope isolation in
  Memory/Profile; Profile empty states and style-only copy, persona create
  validation/request body, requestedPermissions `[]`; direct API denied 403 for
  unowned `tool.execute`; granted requested permission + long instruction seeded
  through real API, refresh, tone edit preserving personaId/requestedPermissions/
  long instruction; profile fact validation/create/edit long value and API list
  cross-Agent isolation; Cognition version/focus/pending/updated empty committed
  state and default-off per-Agent autonomy Switches with prerequisites ready,
  Save disabled until dirty, Host loop info; request boundary/secret scan;
  storage secret scan.
- **main secondary contexts:** desktop dark Memory/Profile/Cognition; desktop
  zh-CN browser detection Memory/Profile/Cognition; mobile 390 light nav 6
  targets/44px/safe-area/active state/confirmation focus + Account logout
  visibility; mobile 320 narrow all three views; mobile 390 dark all three
  views; mobile 390 dark reduced-motion reveal none; desktop 1024 loading +
  StoreFailure + offline states for Memory, Profile and Cognition (including
  loop configuration unavailable without hiding status).
- **loops:** Host started with `SEREINWHILE_COGNITIVE_INTERVAL_SECONDS=1` on a
  second disposable database; the Agent is explicitly opted into deterministic
  Cognitive via the owner autonomy API (default-off requirement), real cognitive
  loop commits an action, Cognition view displays committed action fields and
  Cognitive loop row On (1s interval) plus the cognitive Switch checked while
  Dreaming/Model cognition/Radar/World watch switches stay off; Host loop info
  remains read-only.

Screenshots (27, tracked under `screenshots/`): desktop 1440×900 light Memory/
confirm/Profile/Cognition, dark Memory/Profile/Cognition, zh-CN Memory/Profile/
Cognition and cognitive-loop-on; desktop 1024×768 loading/error Memory/Profile/
Cognition; mobile 390×844 light Memory/confirm/Profile/Cognition, dark Memory/
Profile/Cognition, dark reduced-motion Memory; mobile 320×640 light Memory/
Profile/Cognition. No `DEBUG-*` captures are kept.

## Not Run / limitations

Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
reader/high-contrast/200% zoom, Docker UI smoke, live/paid provider calls,
release packaging, 2FA/multi-user, Tasks/Tools/Inbox UI (SW-0064),
Radar/World/Evolution UI (SW-0065), plugin UI and per-Agent autonomy controls
(SW-0070 was implemented in a later round; this runner's Cognition assertions
and screen baselines were updated for it). Recall shows active facts only because
the existing Host recall endpoint filters non-active/excluded/expired facts;
displayed status/conflict values come from the real response shape.

## Withdrawal

Stop any Host/browser/provider processes. Remove `tests/contracts/SW-0063`, the
SW-0063 MobileWeb files (`OwnerScopedShell`, `MemoryView`, `ProfileView`,
`CognitionView`, nav/shell/API/locale/style wiring), the `ProfileFactListDto`/
`GET .../profile/facts` Host addition, SW-0058 list-fact assertions, SW-0062
verify count/nav screenshot baseline updates, and revert documentation/registry
usedBy changes. Existing SW-0006/SW-0017/SW-0060/SW-0061/SW-0062 vendor pins and
behavior remain intact.
