# Contributing

Read [AGENTS.md](AGENTS.md), [TODO.md](TODO.md), [ARCHITECTURE.md](ARCHITECTURE.md)
and applicable ADRs/specifications before changing files. Pick one scoped task
with acceptance criteria; do not widen scope, add dependencies without review, or
commit unrelated work. Preserve existing user edits.

## Workflow

1. Check `git status` and the current branch. Use a short-lived branch:
   `feature/SW-0042-motivation-engine`, `fix/...`, `docs/...`, `refactor/...` or
   an approved `release/...` branch. Do not commit directly to `main` unless the
   owner/project policy explicitly authorizes it for that task.
2. Update the task in `TODO.md` with status and later evidence. Record
   reproducible commands, environment, outcomes and `Not Run` items honestly.
3. Keep runtime prompts in paired English/Chinese files with manifest/hash/tests;
   runtime loads only English. Localized UI strings live in locale resources.
4. Test with synthetic fixtures, disposable PostgreSQL, virtual clocks, mock
   models and local authorized data by default. No live/paid provider calls,
   real credentials or external side effects by default.
5. Update docs, schemas, tests, `CHANGELOG.md` and `TODO.md` with evidence.
   Validate links, syntax and consistency.
6. Review the diff (`git diff --check`), run relevant gates, then make an atomic
   local commit when authorized. Push, merge to main, tags, image publishing and
   releases require explicit owner authorization.

## Branches, commits and hooks

Follow [Git conventions](docs/engineering/GIT_CONVENTIONS.md). Commit messages
use `type(scope): imperative English summary` (recommended <=72 characters) and
a required `Refs: SW-####` footer. Use the repository hooks without bypassing
them:

```sh
git -c core.hooksPath=.githooks commit
node scripts/validate-commit.mjs <message-file>
```

Never change Git identity, rewrite shared history, force push or create/move
tags without explicit authorization.

## Local gates

From the repository root:

```powershell
npm --prefix tests/spikes/SW-0001/web ci --ignore-scripts --no-fund --no-audit
npm --prefix src/Sereinwhile.MobileWeb ci --ignore-scripts --no-fund --no-audit
node scripts/quality.mjs
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node scripts/backend-contracts.mjs
node tests/contracts/SW-0074/release-check.mjs
```

`quality.mjs` covers commit-message tests, whitespace, locked .NET builds/format,
offline contract checks, strict TypeScript/Vite builds, 51 pinned beUI files,
locale/contrast checks and asset budgets. `backend-contracts.mjs` runs the
SW-0058/SW-0057/SW-0056/SW-0055 disposable-PostgreSQL runners (use
`--allow-missing-postgres` in CI to report them Not Run). Browser suites build
the Host/Web and require PostgreSQL 18 tools plus Python Playwright/Chrome; see
[Web client verification](docs/architecture/WEB_CLIENT.md), `tests/contracts/*/README.md`
and the release notes for exact commands and Not Run boundaries. Docker runtime
smoke (`tests/contracts/SW-0032/runner.mjs`) requires a Docker daemon.

## UI, accessibility and localization

- Read <https://beui.dev/llms.txt> and the actual official component docs before
  UI work. Only documented beUI components are authorized by default.
- Do **not** create replacement or new visible controls with raw HTML/CSS/
  Tailwind/SVG/React or another library, modify vendored component internals, or
  bypass the rule with wrappers. CSS/Tailwind are for structural layout,
  responsive sizing, scrolling and approved global tokens. Missing components
  stop that component and require explicit approval; record alternatives.
- Use Source Han Serif SC for semantic headings, vivo Sans for general UI, and
  `@gravity-ui/icons` for app icons. The only icon exception is
  `EX-0006-ICON-001` for Lucide icons rendered internally by official beUI
  components; no direct Lucide imports.
- Use approved superellipse tokens; do not invent custom visible controls or
  edit official component internals.
- Design desktop and mobile independently and share data/business logic.
  Preserve keyboard/focus/IME/reduced-motion/contrast/zoom behavior; keep locale
  resources complete and functional (no marketing copy or decorative subtitles).
- Capture real rendered screenshots for changed desktop/mobile views (light/dark,
  long/empty/error/loading, reduced motion) and record untested native platforms
  honestly. Browser checks are not native device validation.

## Assets, licensing and third-party material

- Original project material is Apache-2.0. Third-party code, icons, fonts,
  content and images require documented provenance and compatible terms.
- beUI vendor files are hash-pinned in `registry-pins.json` and recorded in
  `config/component-registry.json`; do not edit vendored bytes or refresh pins
  without review. Scoped exceptions live in `config/component-exceptions.json`.
- Source Han Serif SC is conditional under SIL OFL 1.1; no font binary is
  bundled. vivo Sans is referenced by family name only and no binary is bundled;
  the owner confirmed repository/public release availability on 2026-12-15.
  Do not add font binaries or convert/subset fonts without reviewing exact
  package terms and updating `NOTICE.md` / `docs/design-system/ASSET_LICENSES.md`.
- `profiles/lvy-ma/avatar.jpg` is user-provided with owner confirmation for
  open-source repository/release use (2026-12-15); copyright remains with the
  owner/user as provided. New third-party avatars/assets need their own rights.
- Do not fabricate licenses, citations, measurements, screenshots or test
  results. Update `NOTICE.md` and `ASSET_LICENSES.md` when assets change.

## Secrets, privacy and security

Never commit `.env`, certificates/keys, session tokens, provider secrets, private
records or detailed model reasoning. Use only owned/synthetic environments.
Report vulnerabilities privately per [SECURITY.md](SECURITY.md); do not post
secrets, private data or exploit details in public issues or pull requests.

There is no code of conduct contact or public security email address yet; do not
invent one. Contributions are reviewed against [Definition of Done](docs/engineering/DEFINITION_OF_DONE.md)
and [Testing](docs/engineering/TESTING.md).
