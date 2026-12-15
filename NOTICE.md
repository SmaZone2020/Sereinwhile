# NOTICE and licensing notes

Sereinwhile v0.1.0-rc.1 is licensed under the Apache License, Version 2.0. The
full license text is in [LICENSE](LICENSE). Copyright 2026 the Sereinwhile
project owner and contributors.

This repository is a local release candidate; it is not yet tagged, published or
released. Original project materials are provided under Apache-2.0, and the
third-party components, fonts and user-provided assets listed below keep their
own terms. This file is a summary; the detailed engineering/license review is in
[ASSET_LICENSES.md](docs/design-system/ASSET_LICENSES.md).

## Third-party components and dependencies

- **beUI components** (`https://beui.dev`, source
  `https://github.com/starc007/ui-components`): MIT license. The reviewed
  51-file vendor snapshot in `src/Sereinwhile.MobileWeb/vendor/` (with pins in
  `src/Sereinwhile.MobileWeb/registry-pins.json` and provenance in
  `config/component-registry.json`) remains under the MIT license. No vendored
  source file was modified.
- **`@gravity-ui/icons`** 2.24.1: MIT license, app-owned icons.
- **`lucide-react`** 1.91.0: ISC license. Used only internally by the official
  beUI Prompt Input and Dropdown Menu components under the scoped approval
  `EX-0006-ICON-001` in `config/component-exceptions.json`; app code does not
  import Lucide icons directly.
- **Other npm and NuGet dependencies** (React, Vite, Tailwind CSS, Motion,
  Floating UI, .NET runtime libraries and packages): retain their respective
  licenses as pinned in the lockfiles and package metadata. This notice does not
  replace those upstream license files when distributing dependency artifacts.

## Fonts

- **Source Han Serif SC** (思源宋体) is referenced by font family name with
  declared fallback (`"Songti SC", serif`) and is conditionally distributable
  under SIL Open Font License 1.1. No font binary is included in this
  repository. The upstream `LICENSE.txt` permits use, modification, embedding,
  bundling and redistribution when its conditions are met:
  https://github.com/adobe-fonts/source-han-serif/blob/master/LICENSE.txt. Any
  distribution of font files must include the copyright and license text and
  comply with the Reserved Font Name clause. OFL FAQ:
  https://openfontlicense.org/ofl-faq/.
- **vivo Sans** is referenced by font family name only (`"vivo Sans", "Segoe UI",
  sans-serif`); no font binary is bundled, converted, subsetted, embedded or
  redistributed in this repository. On 2026-12-15 the project owner confirmed
  that vivo Sans is available for repository/public release use (recorded in
  `TODO.md` owner decisions and `ASSET_LICENSES.md`). The official vivo developer
  article notes commercial use: https://developers.vivo.com/doc/d/314fa33cbaec4a93be351cd44757d9d9.
  No package-specific binary redistribution license is fabricated here; archive
  and review the exact package terms before adding any vivo Sans binary or
  webfont asset in the future.

## Avatar

- **`profiles/lvy-ma/avatar.jpg`** is user-provided and depicts the default Lvy
  Ma persona. On 2026-12-15 the project owner confirmed its availability for
  open-source repository and public release use (recorded in `TODO.md` owner
  decisions and `ASSET_LICENSES.md`). Copyright remains with the owner/user as
  provided; no third-party license is asserted. The avatar is a replaceable
  display asset, not a product logo, authentication credential or claim of real
  identity.

No third-party skill source is bundled. Review this notice and copyright holders
before any public release; tag, push, image publishing and public release remain
subject to explicit owner authorization.
