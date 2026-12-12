# SW-0006 — Mobile UX and WebView spike

This spike builds two independent web shells over the same synthetic fixtures:

- a touch-first mobile shell with four destinations, a stable composer and safe-area padding;
- a desktop workstation shell with its own navigation, main region, inspector and status bar.

The desktop shell is not a widened mobile shell, and the mobile shell is not a compressed desktop dashboard. They share fixture data and copy only. There is no backend, conversation persistence, agent-selection logic, provider call, Host, Docker, native bridge or OS integration.

## Scope and non-goals

Implemented:

- Mobile Home, Chat, Discovery and More destinations.
- Desktop Home, Chat, Discovery and More destinations with an inspector and status bar.
- Official beUI Prompt Input as the chat composer, with local-only submission feedback.
- Empty, long, error and loading fixture states.
- Light and dark themes.
- Safe-area padding, visual-viewport height handling and a reduced-height keyboard simulation.
- IME composition handling through the official component's `isComposing` guard.
- Touch-target, overflow, focus, navigation and state interaction checks.

Not implemented or not claimed:

- No provider, model, transport or message persistence.
- No agent or model selection; `models` is not supplied, so the model menu stays hidden.
- No slash commands or add/attachment menu; `commands` and `actions` are not supplied.
- No native Android WebView, iOS WKWebView, Windows WebView2 or MAUI shell.
- No real OS keyboard, real Chinese IME session, device notch or rotation test.
- No production conversation UI, approval flow or settings behavior.

## Source review — 2026-12-12

The official [beUI index](https://beui.dev/llms.txt) lists the component. The [Prompt Input guide](https://beui.dev/components/agents/prompt-input.md) was read in full, together with the [registry detail](https://beui.dev/r/prompt-input) and [raw source](https://beui.dev/r/prompt-input/raw).

| Item | Verified value |
|---|---|
| Install slug | `@beui/prompt-input` |
| Registry detail | `https://beui.dev/r/prompt-input` |
| Docs | `https://beui.dev/components/agents/prompt-input.md` |
| Source page | `https://beui.dev/components/agents/prompt-input` |
| License | MIT, `https://github.com/starc007/ui-components/blob/main/LICENSE` |
| Published / updated | 2026-08-02 / 2026-12-08 |
| Exports used | `PromptInput` |
| Props used | `aria-label`, `defaultValue`, `minRows`, `maxRows`, `loading`, `labels`, `onStop`, `onSubmit` |
| Registry files | 43 plus the shared theme, 44 pinned files |
| Key source hash | `components/agents/prompt-input.tsx` = `C9375D1E77C332173F616E0D99C182B0026D916778FC2571F8C9D7F091788286` |
| Base Button hash | `components/motion/button/base.tsx` = `100830BD4FDE93789CFD291C2E62A31EE8C4AECF83627272CD2D96618088071D` |
| Theme hash | `theme.css` = `2F1B46DC7AA2E09B060F3F83F0AC513E54CEEC2A1F8FDE6C5177CC84E4612A84` |

Every file hash, source URL and dependency is recorded in [config/component-registry.json](../../../config/component-registry.json). The build-time pins are in [registry-pins.json](../../../src/Sereinwhile.MobileWeb/registry-pins.json). The existing verified Base Button from SW-0003 is reused for navigation, back and Retry actions.

The official Prompt Input renders Lucide icons for send, stop, plus and chevron. The user explicitly approved the official component with its built-in icons for this chat UI. The scoped approval is recorded as `EX-0006-ICON-001` in [config/component-exceptions.json](../../../config/component-exceptions.json). App-owned icons remain `@gravity-ui/icons`; no other Lucide icons are imported. No official component source was modified: the vendor presence check rejects any byte-level drift from the pins.

No undocumented visible control was created. Navigation, Back and Retry use the documented Base Button. Static fixture rows and headings use semantic content HTML only. No cards, custom inputs, custom dropdowns, custom SVGs or CSS-drawn controls were added. No custom visible surface or radius override was introduced, so the official Button and Prompt Input shapes are retained; no superellipse token override was needed in this slice.

## Layout and interaction

Mobile:

- Bottom navigation is present on Home, Discovery and More.
- Chat hides the bottom navigation, shows a Back button, and keeps the composer at the bottom.
- The composer sits above `env(safe-area-inset-bottom)`; the header respects `env(safe-area-inset-top)`; the shell respects left and right insets.
- `interactive-widget=resizes-content` and a `visualViewport` height hook keep the shell inside the visible area when the keyboard reduces the viewport.
- Controls have visible labels. App-owned touch targets are at least 44×44 CSS px.

Desktop:

- Independent sidebar, main region, inspector and status bar.
- Sidebar, main and inspector have explicit scroll ownership.
- The composer remains in the main region; the inspector shows fixture state only.
- No mobile bottom navigation is rendered.

The chat composer reports only local behavior. A submission says that the draft was not sent because no provider is connected. The error Retry and loading Stop actions change local UI state only.

## Fixture states

All content is synthetic and lives in [fixtures.ts](../../../src/Sereinwhile.MobileWeb/app/fixtures.ts). No fixture calls a model or network.

| State | Behavior |
|---|---|
| `normal` | Four short fixture messages and the composer. |
| `long` | Long URL, long paragraph and long unbroken token; a long draft fills the bounded composer. |
| `empty` | No messages, with next-step help and the composer. |
| `error` | Announced local error with a Retry action. |
| `loading` | Announced local loading row and the component's Stop control. |

## Dependency decisions

All versions are exact and locked in [package-lock.json](../../../src/Sereinwhile.MobileWeb/package-lock.json). Licenses were checked with `npm view` before installation.

| Package | Version | License | Purpose |
|---|---|---|---|
| `@beui/prompt-input` (vendored source) | updated 2026-12-08 | MIT | Official composer |
| `@gravity-ui/icons` | 2.24.1 | MIT | App-owned icons |
| `@floating-ui/dom` | 1.8.0 | MIT | Official Prompt Input tooltip/dropdown positioning |
| `clsx` | 2.1.1 | MIT | Official component helper |
| `lucide-react` | 1.91.0 | ISC | Official Prompt Input built-in icons only |
| `motion` | 15.0.2 | MIT | Official component motion |
| `react` / `react-dom` | 19.3.1 | MIT | UI runtime |
| `tailwind-merge` | 3.7.3 | MIT | Official component helper |
| `tailwindcss` / `@tailwindcss/vite` | 4.3.5 | MIT | Compile the official theme and utility classes |
| `typescript` | 6.0.3 | Apache-2.0 | Strict type checking |
| `vite` | 8.4.2 | MIT | Build and preview |
| `@types/react` / `@types/react-dom` | 19.3.3 / 19.3.0 | MIT | React types |
| `csstype` | 3.2.2 | MIT | Pin the range that Motion 15.0.2 type-checks against |

`csstype` 3.2.4 collides with Motion's `pathLength` declaration under strict TypeScript, as it did in SW-0003. The MIT-licensed 3.2.2 pin is within React's declared range. Re-evaluate on a Motion upgrade.

No Node typings were added. The official tooltip reads `process.env.NODE_ENV` for a development-only warning, so [env.d.ts](../../../src/Sereinwhile.MobileWeb/env.d.ts) declares the minimal browser-build shape. Vite replaces the value in the bundle.

The production bundle is about 465 kB JavaScript (154 kB gzip) and 27 kB CSS (6.4 kB gzip). Most of the cost is Motion, the dropdown/tooltip closure and tree-shaken Lucide icons. Review that cost before production adoption.

## Reproduce

From `src/Sereinwhile.MobileWeb`:

```powershell
npm ci --ignore-scripts --no-fund --no-audit
node prepare.mjs
npm audit --audit-level=high
npm run build
npm run verify
npm run preview -- --host 127.0.0.1 --port 4174 --strictPort
```

`prepare.mjs` fetches the official registry and theme only when `vendor/` is absent. It verifies every pin and refuses a mismatched file. When `vendor/` already exists, it re-verifies the local files against the pins without network access.

In a second terminal run the browser matrix with Python 3.14.5 and Playwright 1.62.0:

```powershell
py tests/spikes/SW-0006/verify.py
```

Use `C:\Users\SmaZo\AppData\Local\Python\bin\python.exe` if the Windows Store `py` alias is unavailable. Stop the preview afterwards. The script blocks every non-local request and fails if one is attempted.

Withdrawal: delete `src/Sereinwhile.MobileWeb`, `tests/spikes/SW-0006`, revert the two config registries and the quality-gate additions. No committed vendor source, built assets, fonts or screenshots outside the spike directory are involved.

## Verification results — 2026-12-12

Environment: Windows, Node 24.13.0, npm 11.6.2, Chrome 158.0.8127.108, Python 3.14.5, Playwright 1.62.0.

| Command | Result |
|---|---|
| `npm ci --ignore-scripts --no-fund --no-audit` | 51 packages installed |
| `node prepare.mjs` | Verified 44 pinned files; fresh fetch and existing-vendor paths both passed |
| `npm audit --audit-level=high` | `found 0 vulnerabilities` |
| `npm run build` | Strict TypeScript and Vite passed; 465.36 kB JS / 154.07 kB gzip |
| `npm run verify` | 44 pinned files and Vite entry verified |
| `py tests/spikes/SW-0006/verify.py` | 64 matrix cases, 0 failures; 67 screenshots |
| `node scripts/quality.mjs` | Passed after adding the mobile web vendor, build and verify steps |
| `git diff --check` | Passed; Git only advised that config JSON will use CRLF on the next Windows checkout |
| Prettier / ESLint | Not Run; the repository has no configured formatter or linter. Strict `tsc --noEmit` and the browser matrix are the available checks. |

Browser checks cover:

- desktop 1024×768 and 1440×900; mobile 320×640 and 390×844;
- light and dark themes;
- Home, Discovery and More in the normal state;
- Chat in normal, long, empty, error and loading states;
- body and heading font availability, reduced motion, theme class, no horizontal overflow, no page errors and no external requests;
- mobile touch targets, hidden bottom navigation in Chat, composer bounds and safe-area simulation;
- desktop navigation, inspector, status bar and absence of mobile navigation;
- navigation, Back, composer submission, Shift+Enter, CJK text input, IME composition guard, Retry, Stop and desktop keyboard activation;
- a 390×430 reduced viewport to simulate the keyboard taking space.

The 44 pinned files are listed with SHA-256 values in [config/component-registry.json](../../../config/component-registry.json). The screenshot matrix is in [screenshots](screenshots). Interaction-only captures:

- `mobile-390x844-light-chat-safe-area.png`
- `mobile-390x430-light-chat-keyboard.png`
- `mobile-390x844-light-chat-ime-composition.png`

## Known limitations and Not Run

- The official Prompt Input send button measures 32×32 CSS px. It is below the repository's 44×44 touch-target recommendation. Changing it would require modifying official component internals, which is forbidden. This is a recorded limitation, not a pass. App-owned navigation, Back and Retry targets are at least 44×44.
- Real Android WebView, iOS WKWebView, Windows WebView2 and MAUI shells were not available. Native keyboard resize/overlay, system back, rotation, notch values and WebView safe-area behavior are Not Run.
- The keyboard check resizes the browser viewport; it does not prove a native keyboard or `visualViewport` behavior on a device.
- Safe areas were simulated by overriding the CSS custom properties in Playwright. Real device insets are Not Run.
- IME composition was simulated with Chrome DevTools Protocol `Input.imeSetComposition`. Enter during composition did not submit and focus stayed in the textarea. A real Chinese/Japanese IME session, candidate window and commit path are Not Run. CJK text insertion and submission were checked separately.
- No screen-reader session, OS high-contrast mode or 200% text-zoom run was performed. Focus and accessible names are checked in the DOM.
- npm audit reports zero known vulnerabilities at the recorded lockfile state; it is not a security guarantee.
- The Vite build emits module-level `"use client"` directive warnings from the official client-only components. No server rendering is asserted.
- No live provider, paid model, Host, Docker or persistence behavior is claimed.
