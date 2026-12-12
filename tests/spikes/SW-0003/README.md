# SW-0003 · beUI and Gravity compatibility

The [web source](../../../src/Sereinwhile.Web/main.tsx) is a single-component compatibility probe. It does not establish a desktop or mobile shell. A user action toggles local state only. The five labels and states are synthetic. No user data, model, server account or OS bridge is involved.

## Source review · 2026-12-12

Checked the official [index](https://beui.dev/llms.txt), [base button guide](https://beui.dev/components/motion/button/base.md), [registry entry](https://beui.dev/r/button-base) and [theme](https://beui.dev/theme.css). The install slug is `@beui/button-base`. The base module exports `Button` and `ButtonLink`. Its variants are primary, secondary, ghost and outline. Sizes are sm, md, lg and icon. The documented child composition accepts a [Gravity](https://github.com/gravity-ui/icons) Plus. The icon has no independent accessibility role. The empty-label case uses a localized accessible name. Touch uses lg even without a text label.

The [hash list](../../../src/Sereinwhile.Web/registry-pins.json) covers the unchanged base module, six helpers and theme. The registry also lists lucide-react for demos and other variants. Neither those files nor Lucide enter this dependency closure. Keep the official round shape. No shape override, new control, custom icon or component exception was used. Other components require their own review.

The [beUI source](https://github.com/starc007/ui-components/blob/main/LICENSE) and [Gravity icons](https://github.com/gravity-ui/icons) use MIT terms. Retain the respective copyright and license notices with any distributed copies. This test does not ship vendor source, built assets or fonts. It requires locally installed vivo Sans. No semantic headings or text input appear.

## Reproduce

On a fresh checkout use Node 24.13.0, npm 11.6.2, local Chrome and Python Playwright 1.62.0. Review the pinned content before building. Preparation requires network access and refuses an existing vendor directory. A registry change requires a fresh source and license review before changing pins.

```powershell
Set-Location src/Sereinwhile.Web
npm ci --ignore-scripts --no-fund --no-audit
node prepare.mjs
npm audit --audit-level=high
npm run build
npm run preview -- --host 127.0.0.1 --port 4173 --strictPort
```

From the repository root in a second terminal run `py tests/spikes/SW-0003/verify.py` with Python assertions enabled. Stop the local preview afterwards. Screenshots go to the adjacent screenshots directory. Revert the isolated probe to withdraw these dependencies.

## Dependency decisions

The [lockfile](../../../src/Sereinwhile.Web/package-lock.json) pins the React/Vite toolchain and npm transitives. The official implementation uses Motion 15.0.2, clsx 2.1.1 and tailwind-merge 3.7.3. Tailwind and its Vite plugin 4.3.5 compile the supplied styles. Gravity 2.24.1 supplies the required icon. These additions use MIT licenses. The newer csstype 3.2.4 collided with Motion's pathLength declaration during strict type checking. Pinning MIT-licensed csstype 3.2.2 within React's declared range resolves this without suppressing type checks. Re-evaluate on Motion upgrades. The web bundle includes motion support even for a single control. Review cost and transitive notices before distribution.

Native MAUI input, OS safe areas and IME are outside this web component test. The build reports module-level use-client directive warnings for a client-only bundle. No server rendering is asserted.
