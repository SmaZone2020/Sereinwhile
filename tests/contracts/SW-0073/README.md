# SW-0073 — Browser accessibility, localization and performance/soak hardening

v0.1's supported and validated UI surface is the **Web browser** served by the
Host. Native MAUI/WebView shells (Windows/macOS/Android/iOS), native bridges,
real OS IME/keyboard, physical safe areas/touch devices, real screen readers, OS
high-contrast settings and native/WebView 200% zoom are **Not Implemented /
Not Run** and are not claimed. Browser automation/emulation is not native
validation.

## Scope delivered

- **Accessibility (web):** added `main`/`h1` semantics to boot loading/error
  states; `aria-busy` on setup/login/chat surfaces; `role=alert`/`aria-invalid`
  behavior verified on setup/login errors; accessible names/landmarks verified
  across every owner view; keyboard focus-visible navigation and confirmation
  focus/Escape behavior via shared `app/useConfirmationKeys.ts` (Control center
  revoke, Workspace write/revoke/execute, Communication policy, Memory, World,
  Evolution, Tools, Tasks, Plugins, Prompt Studio, Skill Studio); 44px touch
  targets for navigation and app-owned actions on mobile; dynamic desktop/mobile
  layout switch from the 767px media query when no explicit `layout` query is
  given (supports zoom/resize reflow); global `@media (forced-colors: active)`
  rules (ambient background off, system Highlight focus, token borders kept);
  existing reduced-motion rules verified. No vendor edits, no new visible
  controls, 51 pinned beUI files unchanged, no new icon library/exception.
  Skip-to-main was not added: beUI has no documented Skip Link component and a
  custom focus-visible anchor would violate the beUI-only component policy.
- **Localization:** `config/locales.json` declares `en`/`zh-CN`; every
  user-facing string in the web client (including setup/login/owner views and
  SW-0070–SW-0072 views) is in `locale.en.json`/`locale.zh-CN.json` with key,
  empty-value, placeholder and duplicate-key checks in
  `tests/spikes/SW-0060/check-foundation.mjs`, plus static validation of source
  `locale.*` references. Fixed untranslated strings: Plugins "yes"/runtime
  value and confirmation dialog accessible names (raw action ids), Prompt/Skill
  hardcoded `v` version prefix, Workspace raw root states/operations/stat kind/
  timeout/truncated booleans, and localized confirm action labels. `html lang`
  and `data-locale` follow browser-language detection and `?lang=en|zh-CN`
  overrides.
- **Performance/soak budgets:** `config/performance-budgets.json` defines asset
  size ceilings (checked against the actual built `dist` by the SW-0060
  foundation check), browser initial-load/API/DOM/view-switch/DOM-growth/
  listener/interval budgets and bounded soak limits. `runner.mjs` runs a 30
  iteration API read/write soak on a disposable Host and verifies response-time
  caps, p95 and stable `profile_fact` row count. `verify.py` runs initial-load
  measurements, all owner view switches with API request/DOM bounds, 8 view
  cycles with DOM/listener/interval growth checks, and asserts no console
  errors/pageerrors/external requests.
- **Evidence/docs:** updated `docs/platform/PLATFORM_MATRIX.md`,
  `NATIVE_BRIDGE.md`, `WORKSPACE_SPEC.md`, `docs/13-ui-ux.md`,
  `docs/design-system/VISUAL_TESTING.md`, `DESIGN_TOKENS.md`,
  `docs/engineering/TESTING.md`, `docs/architecture/WEB_CLIENT.md`,
  `config/component-registry.json`, `TODO.md`, `USER_ATTENTION.md` and
  `CHANGELOG.md`.

## What was actually tested vs simulated

Verified through Playwright Chromium automation against the real Host-served
production build, disposable PostgreSQL and loopback synthetic provider:

- browser-language detection (`zh-CN` context), `?lang=en`/`?lang=zh-CN`
  overrides, `html[lang]`/`data-locale`, localized setup/owner/workspace text;
- landmarks (`main`, nav, `h1`), accessible names for visible controls,
  accessibility-tree `aria_snapshot()` on chat/control, alert/`aria-invalid`
  and focus return on login/setup validation;
- keyboard Tab focus-visible ring tokens, Enter activation, Control center
  revoke confirmation focusing Cancel and Escape cancelling, Workspace write
  confirmation focusing Cancel and Escape cancelling;
- `reduced-motion` emulation disabling reveal/transition CSS;
- `forced-colors: active` emulation + CSS contract (ambient background none,
  visible focus outline, token borders);
- 200% viewport-derived zoom simulation (1440x900 resized to 640x512 switches
  from desktop to mobile layout) and 400%/320 CSS px reflow (320x640), no
  horizontal overflow or clipped primary actions, touch targets >=44px;
- initial load ~96 ms, 7 initial API requests, 125 initial DOM nodes, peak 275
  nodes, max 3 API requests per view switch, 0 listener/interval growth (final
  observed DOM cycle growth 25 nodes, under the 150-node budget; seen in runner
  output and bounded by config budgets);
- local API soak 30 iterations/120 requests, p95 ~344 ms, max ~396 ms, one
  stable `profile_fact` row.

Simulated/emulated, not real: keyboard events, reduced motion, forced colors,
viewport-derived zoom/reflow, touch-size measurement, accessibility-tree
queries. **Not Run:** native MAUI/WebView shells and bridges, real OS IME/
keyboard, physical safe areas/rotation/touch devices, real screen readers,
OS high-contrast settings, native 200% zoom, Firefox/WebKit/Safari, multi-tab,
Docker/SW-0032 UI smoke, real multi-hour soak, live/paid calls, SW-0074 release
packaging/versioning.

Component gaps left unchanged (no exception/vendor edit): official Prompt Input
internal send/stop 32x32 target and official Switch 28px track height. Skip
link omitted per component policy. No DEBUG captures; 11 bounded screenshots
are stored in `screenshots/` (desktop/mobile light/dark, zh-CN setup/workspace,
confirm focus, forced colors, reduced motion, 320px reflow, 640x512 zoom-200).

## Reproduce

```powershell
$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0073/runner.mjs
```

The runner builds Host/Web, creates and removes its own disposable PostgreSQL
cluster and bounded workspace temp directory, uses loopback only, and prints
the observed performance metrics. Local verification results are recorded in
`TODO.md` / `USER_ATTENTION.md` after the supervisor review; this round left
changes uncommitted. Existing suites also verified: `scripts/quality.mjs`,
SW-0072 runner (19 baselines refreshed), SW-0017 runner + browser matrix (45
baselines refreshed; browser passed on rerun after the documented resume flake),
SW-0060 browser verify (stale approved-v1 token expectations aligned; 11
baselines refreshed) and SW-0006 fixture matrix (64 cases; 67 baselines
refreshed). Other browser suites remain for SW-0074 refresh.
