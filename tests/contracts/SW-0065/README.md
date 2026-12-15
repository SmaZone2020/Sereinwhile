# SW-0065 Radar, World model and Evolution/Lab owner UI

This slice adds owner-authenticated Radar topic/discovery, World model/Living
Projects claim and Evolution/Lab proposal/experiment views on top of the
SW-0060/0061/0062/0063/0064 beUI + superellipse Digital Humanism foundation.
It reuses the existing owner/Agent-scoped Radar, World and Evolution routes with
two minimal bounded list additions. No schema migration, unauth admin route,
browser-side Radar fetch, auto-apply/install or fake discovery/proposal data was
added.

## Scope

- **Minimal Host list additions:** `PostgresEvolutionStore` gains bounded
  `ListProposalsAsync`/`ListExperimentsAsync` (owner/Agent scope, 1–100 limit,
  newest `updated_at` first). New `GET /api/agents/{agentId}/evolution/proposals`
  and `GET /api/agents/{agentId}/evolution/experiments` return
  `{ proposals: EvolutionProposalDto[] }` / `{ experiments: LabExperimentDto[] }`
  with `limit` default 50 and typed 400 on out-of-range limits. Existing
  proposal create/get/review/revoke and experiment start/get/complete/abort
  routes and shapes are unchanged. `PostgresWorldStore` gains bounded
  `ListProjectsAsync` (distinct `project_id` from existing claims for owner/Agent,
  ordered by project id, up to 100); new
  `GET /api/agents/{agentId}/world/projects` returns `{ projects: string[] }`.
  Existing world remember/recall/get/supersede/delete routes are unchanged; no
  schema migration or index change was required. Radar routes already supported
  create/opt-in/list/discoveries and were reused without backend changes.
- **Radar UI (`app/RadarView.tsx`):** Agent-scoped topic list/create form
  (question ≤2000, 1–16 comma-separated source classes with localized web-feed
  hint, maxSources 1–32, maxDiscoveries 1–200, future deadline, min confidence
  0–1, optional future expiry, explicit opt-in toggle default off with
  consequence copy). Enable/pause opt-in sends only `{ optedIn: boolean }` with
  clear opted-in/paused/expired consequence copy; expired topics cannot be newly
  opted in. Selected-topic discoveries list shows title/URL/content hash/
  confidence/source class/published/observed, renders HTTPS links with
  `target="_blank" rel="noopener noreferrer nofollow"` without automatic fetch,
  and covers loading/empty/error/offline states. Browser tests seed discoveries
  directly in the disposable PostgreSQL database; no browser fake discoveries.
- **World/Living Projects UI (`app/WorldView.tsx`):** project list plus bounded
  project-id input; recall filters subject/predicate/at and active claim list
  (status/value/validity/provenance/source hash/derived-from/version/claim id/
  created); remember form matching server bounds (project id 1–128 no control
  chars, subject ≤512, predicate ≤128, value ≤4096, source kind ≤128,
  reference ≤512, source hash 32–128 hex, validity ordering, optional claimId
  UUID and up to 32 unique derived-from UUIDs). 409 claim responses render clear
  conflict (different overlapping value) and duplicate (same overlapping value)
  presentation. Get/Supersede/Delete actions include explicit confirmations and
  consequences (supersede ends validity now; delete propagates to derived
  claims). Loading/empty/error/offline/long-value wrapping states are covered.
- **Evolution/Lab UI (`app/EvolutionView.tsx`):** proposal list/detail/create
  form with Skill/Prompt/Rule/Plugin selector, title ≤256, rationale ≤4096 and
  exact 64-hex source hash validation plus browser SHA-256 helper over optional
  source text. Approve/Reject/Revoke confirmations show consequences and the
  owner reviewer; Approved proposals can start Lab experiments with hypothesis
  ≤1024; experiments list/detail/complete (metrics ≤4096)/abort work with
  confirmations, stale state conflicts reload the list, and persistent copy plus
  action notices state that nothing is auto-applied or installed. Loading/empty/
  error/offline/zh-CN states are covered.
- **Navigation/responsive:** desktop sidebar adds Radar, World model and
  Evolution after Cognition (Chat/Control/Memory/Profile/Cognition/Radar/World
  model/Evolution/Tasks/Tools/Inbox stay reachable). Mobile keeps six 44px
  bottom-nav targets (Chat/Control/Memory/Profile/Cognition/Account) and extends
  the official Dropdown Menu overflow menu to Tasks/Tools/Inbox/Radar/World
  model/Evolution. All views use the shared `OwnerScopedShell` Agent selector,
  approved superellipse tokens, focus rings, reduced-motion behavior, safe-area
  padding and en/zh-CN copy.

## Component provenance (rechecked 2026-12-15)

Official [beUI index](https://beui.dev/llms.txt) and already-reviewed docs for
Base Button, Card, Input and Dropdown Menu were reused; no new component, pin,
vendor file or exception was added (51 pinned files unchanged). The beUI index
has no generic Textarea or Dialog component, so long rationale/claim values use
the official single-line Input and confirmations remain inline. Radar discovery
links are semantic content anchors with safe HTTPS/rel attributes, not controls.

| Component | Slug | Used for | Source | License |
| --- | --- | --- | --- | --- |
| Base Button | `button-base` | navigation, actions, opt-in toggles, inline confirmations | `https://beui.dev/components/motion/button/base.md` | MIT |
| Card | `card` | Radar/World/Evolution panels | `https://beui.dev/components/motion/card.md` | MIT |
| Input | `input` | topic/claim/proposal/experiment/filter form fields | `https://beui.dev/components/motion/input.md` | MIT |
| Dropdown Menu | `dropdown-menu` | Agent selector, mobile section overflow, proposal kind selector | `https://beui.dev/components/motion/dropdown-menu.md` | MIT |

## Verification commands and outcomes (2026-12-15, working tree)

From the repository root with PostgreSQL 18 tools (`PG_BIN` set):

```powershell
$env:PG_BIN = 'C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0065/runner.mjs
node scripts/quality.mjs
node tests/contracts/SW-0058/runner.mjs
node tests/contracts/SW-0062/runner.mjs
node tests/contracts/SW-0063/runner.mjs
node tests/contracts/SW-0064/runner.mjs
node tests/contracts/SW-0061/runner.mjs
node tests/contracts/SW-0017/browser.mjs
```

- `node tests/contracts/SW-0065/runner.mjs` — passed `main` phase with
  disposable PostgreSQL + loopback synthetic provider + real Host; disposable
  cluster stopped/removed; 31 screenshots under `screenshots/`; no live/paid
  call, real secret, Docker volume or `.env`/TLS file touched; no `DEBUG-*`
  captures.
- `node scripts/quality.mjs` — `[quality] all checks passed` (backend
  builds/formats, Web + MobileWeb strict builds, 51 pinned vendor files
  verified, SW-0060 foundation: 20 contrast checks, 30 locale sections/parity,
  built superellipse/focus/reduced-motion rules).
- `node tests/contracts/SW-0058/runner.mjs` — passed offline contract checks and
  real-Host phases including updated world projects list/scope and evolution
  proposal/experiment list/scope/limit assertions.
- `node tests/contracts/SW-0062/runner.mjs`, `node
  tests/contracts/SW-0063/runner.mjs`, `node tests/contracts/SW-0064/runner.mjs`
  — passed all phases; owner-shell screenshots intentionally refreshed for the
  new desktop sidebar/mobile overflow navigation.
- `node tests/contracts/SW-0061/runner.mjs` — passed matrix + provider + restart
  resume; browser screenshots restored unchanged.
- `node tests/contracts/SW-0017/browser.mjs` — passed 40 matrix cases +
  interaction/boundary/restart-resume on rerun after the documented
  nondeterministic chat-resume timing timeout; browser screenshots restored
  unchanged.

## Browser coverage and screenshots

`verify.py` runs in `runner.mjs` with a fresh real Host process and disposable
PostgreSQL database, blocks non-local requests, prints no setup code/credential/
secret, and seeds two synthetic Radar discoveries via `psql` for the topic
created in the UI.

- **primary (desktop 1440 light):** local setup + Agent creation, keyboard Tab
  navigation/focus ring to Radar, empty Radar/World/Evolution states, Radar
  question/budget validation, default-off opt-in copy, topic create request body,
  seeded discovery fields + safe external link attributes, opt-in enable/disable
  requests and consequence notices, create with explicit opt-in, expired topic
  disabled opt-in, World empty/project validation, remember request body,
  project list, claim fields, conflict + duplicate presentation, derived claim
  claimId/derivedFrom, recall filters + historical `at` empty state, Get claim,
  Supersede confirmation/cancel/confirm, Delete derived claim confirmation and
  empty state, long-value wrapping, Evolution empty state/no-auto-apply copy,
  proposal validation + browser SHA-256 hash helper + kind selector + create
  request body, detail GET, Approve confirmation/cancel/confirm + owner reviewer,
  experiment start validation/request, experiment detail GET, complete metrics
  validation/request, second experiment abort confirmation/cancel/confirm,
  rejected proposal, stale-state review conflict + reload, revoke approved
  proposal with retained experiments, request-body/secret/console boundaries.
- **secondary contexts:** desktop 1440 dark Radar/World/Evolution; desktop
  1440 zh-CN Radar/World/Evolution; mobile 390 light overflow-menu labels/active
  item/keyboard Escape/Radar/World/Evolution, six bottom-nav targets >=44px,
  overflow trigger >=44px, injected safe-area bottom inset and Account reach;
  mobile 320 narrow all three views; mobile 390 dark all three views; mobile 390
  dark reduced-motion Radar; desktop 1024 loading/error/offline states for
  Radar (including discoveries error recovery), World (projects/claims) and
  Evolution (proposals/experiments).

Screenshots (31, tracked under `screenshots/`): desktop 1440 light Radar empty/
populated/zh-CN, World empty/long/zh-CN, Evolution empty/populated/zh-CN; desktop
1440 dark Radar/World/Evolution; desktop 1024 loading/error/offline for Radar,
World and Evolution; mobile 390 light Radar/World/Evolution; mobile 320 light
Radar/World/Evolution; mobile 390 dark Radar/World/Evolution and dark
reduced-motion Radar. No `DEBUG-*` captures are kept.

## SW-0074 baseline refresh (2026-12-15)

During release-candidate verification the runner was re-run and its 31 tracked
screenshots refreshed after intentional SW-0070–SW-0073 visual changes. Two
stale verify assertions were updated to the SW-0072 richer Radar payloads: topic
creation now includes `allowedSourceIds`/`searchTerms` (empty arrays in the
form flow) and opt-in/pause sends `expectedVersion` with `optedIn`. With those
assertions updated the `main` phase passes; see `docs/releases/v0.1.0-rc.1.md`
and `TODO.md` SW-0074.

## Not Run / limitations

Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
reader/high-contrast/200% zoom, Docker UI smoke, live/paid provider calls,
release packaging, browser-side Radar fetching/loop controls (Host-configured
and default off), model-driven autonomy/tool-calling/memory-extraction loops and
per-Agent autonomy controls (SW-0070), plugin/Skill Studio UI (SW-0071),
proactive notification channel UI (SW-0072) and native shells are not part of
this round. Radar discoveries in the browser test are seeded directly into the
disposable database instead of invoking a live feed; the UI renders a safe link
without automatically fetching it. Evolution execution is record-only: no
proposal is applied, installed or activated.

## Withdrawal

Stop any Host/browser/provider processes. Remove `tests/contracts/SW-0065`, the
SW-0065 MobileWeb files (`RadarView`, `WorldView`, `EvolutionView`, nav/shell/
workspace/API/locale wiring), the bounded World projects / Evolution list store/
DTO/endpoint additions, SW-0058 list assertions, the intentional SW-0062/
SW-0063/SW-0064 owner-shell nav screenshot baseline updates, and revert
documentation/registry usedBy changes. Existing SW-0006/SW-0017/SW-0060/SW-0061/
SW-0062/SW-0063/SW-0064 vendor pins and behavior remain intact.
