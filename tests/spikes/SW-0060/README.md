# SW-0060 — beUI + superellipse Digital Humanism foundation

Round 6 implements the approved-v1 design foundation on the existing product Web
shell (`src/Sereinwhile.MobileWeb`), not a showcase page. It covers tokens and
contrast, global theme overrides, superellipse shape utilities, restrained shell
effects/motion, bilingual locale resources and real rendered verification.

## Delivered foundation

- `config/design-tokens.json`: status `approved-v1` (2026-12-15), brand palette,
  light/dark semantic roles, radius/superellipse utilities, space, motion
  durations/easing, 20 contrast checks and the effect budget.
- `src/Sereinwhile.MobileWeb/style.css`: Digital Humanism light/dark mapping of
  beUI semantic tokens; `--radius-*` / motion / focus / elevation tokens;
  `.shape-*` superellipse utilities with always-present `border-radius` fallback
  and `@supports (corner-shape: squircle) { corner-shape: squircle }`; shell,
  sidebar/header surface, token focus ring, composer focus/placeholder contrast,
  single reveal and real-busy status pulse; `prefers-reduced-motion` disables
  reveal, pulse and CSS transitions. No vendored beUI file was modified.
- `src/Sereinwhile.MobileWeb/app/i18n.ts`, `locale.en.json`, `locale.zh-CN.json`:
  key- and placeholder-identical English and zh-CN resources, automatic
  `navigator.languages` detection, `?lang=en|zh-CN|zh|en-*` query override,
  unknown language fallback to English, `html[lang]` and `data-locale` sync.
  Fixture/chat UI strings, agent status labels, connection/error fallbacks and
  synthetic fixture copy live in locale resources.
- Real shell/chat surfaces updated with the foundation: shared `.workstation-shell`
  / `.workstation-sidebar` / `.workstation-header`, app-owned Base Buttons use
  `.shape-control` (secondary buttons add token `control-outline`), message
  bubbles `.shape-message`, avatars `.shape-control`, official Prompt Input form
  `.shape-input .composer-surface`, message/panel reveals and tokenized status
  dots. Fixture desktop/mobile shells use the same foundation so fixture tests
  stay representative. No new feature pages were added.
- `tests/spikes/SW-0006/verify.py`: browser contexts explicitly set
  `locale="en-US"` (matching SW-0017), so existing English fixture assertions
  stay deterministic on a zh-CN host while automatic zh-CN detection is verified
  in SW-0060.

## Component provenance re-check — 2026-12-15

Reviewed `https://beui.dev/llms.txt`, the registry index `https://beui.dev/r`,
the official component docs/detail for the two chosen components, and
`https://beui.dev/theme.css`. Full reviewed URLs, exports, variants, licenses and
44 pinned hashes remain in `config/component-registry.json`; local vendor files
still match `src/Sereinwhile.MobileWeb/registry-pins.json` and were not
refreshed or modified.

| Component | Docs / updated | Slug | Verified exports / variants | License | Pinned hash |
|---|---|---|---|---|---|
| Base Button | `https://beui.dev/r/button-base.md` (2026-11-25) | `@beui/button-base` | `Button`, `ButtonLink`; `primary/secondary/ghost/outline`, `sm/md/lg/icon` | MIT | `components/motion/button/base.tsx` `846D8B78...` (matches current official raw) |
| Prompt Input | `https://beui.dev/r/prompt-input.md` (2026-12-14) | `@beui/prompt-input` | `PromptInput`, `promptInputMessages`; `prompt-input` | MIT | `components/agents/prompt-input.tsx` `C9375D1E...` (matches current registry detail) |
| beUI theme | `https://beui.dev/docs/theme.md` / `theme.css` | — | theme tokens/utilities | MIT | `theme.css` `2F1B46DC...` (unchanged) |

Upstream drift recorded, not adopted: the current registry now ships a newer
`components/motion/tooltip.tsx` (`7BF1F53F...`) than the pinned SW-0017 snapshot
(`44EA2763...`). The official Prompt Input docs updated on 2026-12-14 but the
pinned `prompt-input.tsx` content still matches the current registry detail; the
official raw endpoint omits the top comment line, so the registry detail content
is authoritative. Fresh pins/vendor replacement were deliberately not done in
this foundation round.

Only already-authorized components are used; no missing component was invented.
Superellipse/theme application uses documented `className` props and approved
global tokens. **Recorded component gap:** Prompt Input's internal send/stop
`Button` hardcodes `rounded-full` and exposes no className/slot for its own
shape or the existing 32×32 target; it is left untouched per component policy.
Dialog/sheet overlays do not exist in this slice; `.shape-dialog` (28px) and
`.shape-sheet` (32px) are defined for future beUI overlays.

## Reproduce

From the repository root (Node 24.13.0, npm 11.6.2, Python 3.14.5 + Playwright
1.62.0, Chrome 158.0.8127.108 on Windows 11):

```powershell
npm --prefix src/Sereinwhile.MobileWeb run build
npm --prefix src/Sereinwhile.MobileWeb run verify
node tests/spikes/SW-0060/check-foundation.mjs
npm --prefix src/Sereinwhile.MobileWeb run preview -- --host 127.0.0.1 --port 4174 --strictPort
# second terminal:
py -3 tests/spikes/SW-0060/verify.py
py -3 tests/spikes/SW-0006/verify.py
node scripts/quality.mjs
```

The preview server must be running for the two Python browser matrices; stop it
afterwards. Both scripts block non-local requests.

## Verification results

| Check | Result |
|---|---|
| `npm --prefix src/Sereinwhile.MobileWeb run build` | Pass — strict TypeScript + Vite (only expected vendored module-directive warnings) |
| `npm --prefix src/Sereinwhile.MobileWeb run verify` | Pass — 44 pinned files and Vite entry verified |
| `node tests/spikes/SW-0060/check-foundation.mjs` | Pass — 20 contrast checks, locale key/placeholder parity, built `@supports (corner-shape: squircle)`, fallback radius, focus and reduced-motion rules |
| `py -3 tests/spikes/SW-0060/verify.py` | Pass — 0 failures; light/dark desktop+mobile, reduced-motion, i18n auto/override, focus, fallback simulation, overflow |
| `py -3 tests/spikes/SW-0006/verify.py` | Pass — 64 matrix cases, 0 failures; 67 baseline screenshots refreshed under `tests/spikes/SW-0006/screenshots/` |
| `node scripts/quality.mjs` | Pass — `[quality] all checks passed` (backend builds/formats, web probes, MobileWeb build/verify, SW-0060 foundation check) |
| Real-Host `node tests/contracts/SW-0017/browser.mjs` | Pass — 40 matrix cases plus interaction/resume checks, 0 failures after raising the default first-Agent/demo budget from 10,000 to 100,000 (Lvy Ma prompt reservation + retained cancellation holds exceeded the old demo budget). Supervisor re-ran and verified |

### SW-0060 browser checks

- Chrome 158 `CSS.supports('corner-shape', 'squircle')` is true; computed
  `corner-shape` is `superellipse(2)`. With an injected `corner-shape: round`
  override the computed value becomes `superellipse(1)` while fallback
  `border-radius` stays 12px (button), 14px (composer), 18px (message), 28px
  (dialog), 32px (sheet). Built CSS is statically checked to contain the
  `@supports` rule and every fallback utility.
- Token checks: light background `#F6F7F2` / dark `#151D19`, foreground and
  primary/sage swap, 12/14/18/28/32px radii tokens, `vivo Sans` body and
  `Source Han Serif SC` heading, placeholder color/opacity AA, composer control
  border token, no shell/composer `backdrop-filter`, ambient radial shell wash.
- Focus: Tab reaches desktop nav buttons with `:focus-visible`, computed 2px
  solid ring `rgb(107, 81, 32)` (light) at 2px offset; Tab reaches the mobile
  composer and the form shows the 2px ring + ring border on `:focus-within`.
- Motion budget: normal context reports `sw-reveal` on messages and
  `sw-status-pulse` on the status probe, composer transitions 180ms; reduced
  context reports `animation-name: none` and `0s` transitions.
- i18n: en-US browser default gives English copy and existing submit status;
  zh-CN browser locale gives `首页/对话/发现/更多`, localized fixture copy and
  `未连接提供方。2 字符的草稿未发送。`; `?lang=zh-CN` overrides en-US and
  `?lang=en` overrides zh-CN; unknown `?lang=fr` falls back to the browser
  language; `html[lang]`/`data-locale` match.
- Overflow/long content: 320×640 and 1024×768, light/dark, en and zh-CN long
  fixture chat states have no document/message horizontal overflow and the
  composer stays inside the viewport; app-owned mobile Back and bottom-nav
  targets are ≥44×44 CSS px.

### Resolved verification note / Not Run

- **Resolved:** the initial `node tests/contracts/SW-0017/browser.mjs` run hit
  `BudgetDenied` because the Lvy Ma prompt reservation (~5,400 units) plus
  retained cancellation reservations exceeded the old 10,000-unit demo budget.
  The supervisor raised the default first-Agent/demo budget to 100,000 units
  (SW-0055 assertions/docs updated) and re-ran the full real-Host browser matrix:
  40 matrix cases plus resume-after-restart passed with 0 failures.
- Not Run: native Android WebView/iOS WKWebView/Windows WebView2/MAUI shells,
- Not Run: native Android WebView/iOS WKWebView/Windows WebView2/MAUI shells,
  real OS keyboard/IME, real device safe-area insets, screen reader,
  high-contrast/200% zoom, Docker/runtime UI, live/paid requests, release
  packaging. Chrome headless reduced-motion emulation is not a native device
  test.

## Screenshots (`tests/spikes/SW-0060/screenshots/`)

| File | Viewport / theme / context |
|---|---|
| `desktop-1440x900-light-chat.png` | Desktop light chat shell (normal motion) |
| `desktop-1440x900-dark-chat.png` | Desktop dark chat shell |
| `mobile-390x844-light-chat.png` | Mobile light chat shell |
| `mobile-390x844-dark-chat.png` | Mobile dark chat shell |
| `desktop-1440x900-light-chat-reduced-motion.png` | Desktop light, `prefers-reduced-motion: reduce` |
| `mobile-390x844-dark-chat-reduced-motion.png` | Mobile dark, reduced motion |
| `desktop-1440x900-light-chat-focus.png` | Desktop keyboard focus ring on Chat nav button |
| `mobile-390x844-light-chat-focus.png` | Mobile keyboard focus ring on composer form |
| `desktop-1440x900-light-chat-fallback-shape.png` | Simulated `corner-shape: round` fallback (radius tokens retained) |
| `desktop-1440x900-light-chat-zh-CN-override.png` | Desktop `?lang=zh-CN` override on en-US browser |
| `mobile-390x844-dark-chat-zh-CN-browser.png` | Mobile auto zh-CN from browser locale, dark |

All screenshots use local synthetic fixture data; no private data, provider calls
or external requests are involved. The refreshed 64-case SW-0006 baseline lives
in `tests/spikes/SW-0006/screenshots/` (marked as local fixture in each UI).

## Withdrawal

Revert the changed `config/design-tokens.json`, `src/Sereinwhile.MobileWeb`
theme/locale/app files, SW-0060 spike scripts/screenshots, SW-0006 test locale
and screenshot baseline, `scripts/quality.mjs` SW-0060 step, and design-system
doc/changelog/TODO/USER_ATTENTION updates. No vendor files or backend files are
part of the change.
