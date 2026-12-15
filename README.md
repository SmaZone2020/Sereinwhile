# Sereinwhile — v0.1.0-rc.1

Sereinwhile is a self-hosted, single-owner cognitive agent platform: a persistent, human-governed assistant with long-term memory, editable persona/profile, bounded workspace access and opt-in background cognition. This repository is the **v0.1.0-rc.1 release candidate** for the web-first v0.1 product. The [design specification archive v0.3.0](DESIGN.md) documents the broader long-term vision and is versioned independently from software releases.

[中文 README](README.zh-CN.md) · [Release notes](docs/releases/v0.1.0-rc.1.md) · [Changelog](CHANGELOG.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [License](LICENSE) · [Notice](NOTICE.md)

**Release status:** local release candidate. Git tag, push, image publishing and public release are pending explicit owner authorization.

## What v0.1 includes

- **Owner setup, login and control center:** clean install prints a one-time setup code once to the Host console; the browser wizard sets the owner credential (PBKDF2-SHA256) and starts an HttpOnly, SameSite=Strict session; later visits use login/logout. The owner control center manages Agents, model-route reset, budgets, grants, audit and operational stats. Provider endpoints/keys are host-side configuration only, never collected or stored in the browser.
- **Chat:** streaming replies with citations/sources, persisted user images (PNG/JPEG/WebP/GIF, max 4 / 1.5 MB each), reasoning-effort selection from host capabilities, stop/retry, usage and budget visibility.
- **Memory, profile and cognition:** lexical recall, remember/exclude/supersede/delete, profile facts, style-only persona editing, cognition state and per-Agent autonomy switches.
- **Tasks, approvals, tools, MCP and skills:** bounded task plans/checkpoints, exact-scope approval cards, allowlisted MCP tool catalog, reviewed skill catalog, expiring tool grants and explicit tool execution.
- **Inbox, Radar, World, Evolution/Lab:** durable Inbox, communication policy with local-inbox notifications only, Radar topics/discoveries with reviewed source/search controls, World project claims/recall, Evolution proposals and Lab experiments.
- **Mind, Journal, Prompt Studio, Skill Studio/Lab and Plugins:** durable Mind/Journal, reviewed versioned supplemental prompts with activation/diff/rollback, text-only Skill Studio and deterministic Lab (no auto-apply), metadata-only plugin manifests (no code loading/execution).
- **Workspace:** owner-registered roots and owner/Agent grants; bounded UTF-8 read/list/stat/write (atomic write, SHA-256 guard, 64 KiB) and allowlisted host-configured command execution without a shell.
- **Opt-in autonomy:** Dreaming, deterministic Cognitive, ModelCognition, Radar, WorldWatch, ToolCalling and MemoryExtraction are all **default off**. Enabling requires Host env opt-in, per-Agent opt-in and an Available Agent. Tool calling executes only allowlisted, actively granted, scoped ReadOnly tools automatically; Mutating/External actions require an exact-scope owner approval. Memory extraction writes only Pending candidates with provenance for owner review; nothing is auto-committed.
- **Web client:** English/zh-CN locales, light/dark themes, independent desktop and mobile layouts, reduced-motion and forced-colors support, keyboard/reflow/touch-target checks and bounded asset/performance budgets.

## Supported UI surface

The only supported and validated v0.1 UI surface is the **Web browser** loading the Host-served production build over same-origin HTTP/HTTPS. Browser automation (Playwright/Chromium or system Chrome) is used for verification. Native MAUI/WebView shells and native bridges for Windows, macOS, Android and iOS are **Not Implemented / Not Run** in this web-first slice; real OS keyboard/IME, screen readers, OS high-contrast, native 200% zoom and physical touch/safe-area/rotation are also **Not Run**. See [Platform matrix](docs/platform/PLATFORM_MATRIX.md) and [Visual testing](docs/design-system/VISUAL_TESTING.md).

## Quickstart (clean install, owner authentication)

Prerequisites: Docker Engine/Compose v2, network access for the first image build, and roughly 1.5 GB memory for the stack.

```sh
docker compose up -d --build --wait
docker compose logs host   # prints the one-time setup code once on first start
```

Open `http://127.0.0.1:5217/`. In the setup wizard paste the console setup code (single-use, 15-minute lifetime, 5 attempts), choose an owner credential (12–256 characters), review the read-only provider diagnostics and host-side guidance, and create the default Lvy Ma first Agent (editable name/budget) or skip it. Existing workspace data is preserved and skips Agent creation. Later visits use the owner login screen. If no provider is configured, setup can finish into a clear read-only provider-pending state; chat fails closed until host provider configuration is supplied.

Headless owner bootstrap is available through the Admin CLI published in the Host image at `/admin`:

```sh
docker compose exec host dotnet /admin/Sereinwhile.Admin.dll init --check
docker compose exec host dotnet /admin/Sereinwhile.Admin.dll init
```

`init` reads the credential from `SEREINWHILE_OWNER_CREDENTIAL` or stdin and never echoes it; it never accepts a credential on the command line.

### Explicit dev/demo stack (no authentication — local testing only)

```sh
docker compose -f compose.yaml -f compose.dev.yaml up -d --build --wait
```

This sets `SEREINWHILE_DEV_NO_AUTH=1` with deterministic demo seeds. It is for trusted local development/tests only, cannot be combined with remote exposure or `SEREINWHILE_ACCESS_TOKEN`, and must never be exposed.

### Local container image

```sh
docker build --build-arg VERSION=0.1.0-rc.1 -t sereinwhile-host:0.1.0-rc.1 .
```

The Host image contains the real .NET Host, the Admin CLI at `/admin`, the built Web client at `/app/wwwroot` and the `prompts/` tree; it runs as a non-root user with a read-only root filesystem in Compose. `compose.yaml` defaults to the local image tag `sereinwhile-host:0.1.0-rc.1` (`SEREINWHILE_HOST_IMAGE` / `SEREINWHILE_VERSION` override it).

## Configuration and security model

- Provider endpoint, model, key and prices are configured only through Host environment variables or the Admin CLI. `AI_*` values are mapped by Compose (`AI_BASEURL`, `AI_MODEL`, `AI_APIKEY`, `AI_MODEL_IMGINPUT`, `AI_EFFORT`); native overrides use `SEREINWHILE_*`. See [.env.example](.env.example). Never commit `.env`, certificates, keys or real credentials. The browser cannot read or select owner identity, provider endpoints, prices or credentials.
- The default Compose publication is loopback `127.0.0.1:5217`; PostgreSQL and the synthetic provider publish no host ports and stay on an internal network. `/api/health` and `/api/readiness` are public; all other API routes require the owner session or the optional access token. Management and autonomy routes fail closed under explicit dev no-auth mode.
- The optional remote single-owner profile requires `SEREINWHILE_ALLOW_REMOTE=1`, a 32+ character `SEREINWHILE_ACCESS_TOKEN` and a TLS PFX (`SEREINWHILE_TLS_CERT_PATH` / `SEREINWHILE_TLS_CERT_PASSWORD`). Owner session cookies become `Secure`; Bearer/Basic token compatibility remains. This is not a multi-user, OIDC or public-exposure solution.
- Autonomous loops/tools/memory extraction are default off and opt-in per Agent with visible budget, grants and pause/revoke state. Workspace path checks revalidate resolved paths before open/rename but are not an OS handle-relative race-free primitive (residual TOCTOU risk); see the release notes for remaining caveats.

## Upgrade, backup and restore

- Keep the named PostgreSQL volume; never run `docker compose down -v` against data you want to keep.
- Back up before upgrades or destructive Admin commands:

  ```sh
  docker compose exec -T db pg_dump -U "${SEREINWHILE_DB_USER:-sereinwhile}" -d "${SEREINWHILE_DB_NAME:-sereinwhile}" > backup.sql
  ```

  Restore into a fresh database/volume before starting the rebuilt Host; rehearse restore first.
- Schema migrations 1–18 are additive and ordered (EF history preserved, existing idempotent scripts adopted safely); existing Agents, conversations, memories and other data are preserved.
- **Upgrade note (SW-0070/SW-0075):** per-Agent autonomy is now default off. Host env flags alone no longer start background loops; each Agent must be explicitly opted in through `GET/PUT /api/agents/{agentId}/autonomy` or the Cognition UI, and must be `Available`. Model-backed features additionally require a ready provider route, an active matching model grant and a positive hard `UserInteraction` budget.
- Admin CLI `retention` and `reconcile` are dry-run by default (`--apply` required), and `recovery` reports Option A drafts; see [Deployment](docs/platform/DEPLOYMENT.md) and [Database schema](docs/architecture/DATABASE_SCHEMA.md).

## Documentation

- [Release notes v0.1.0-rc.1](docs/releases/v0.1.0-rc.1.md), [CHANGELOG](CHANGELOG.md), [TODO](TODO.md), [User attention](USER_ATTENTION.md).
- [Architecture index](ARCHITECTURE.md), [decisions](DECISIONS.md), [roadmap](ROADMAP.md).
- [HTTP/SSE API contract](docs/architecture/API_CONTRACT.md), [database schema](docs/architecture/DATABASE_SCHEMA.md), [Web client and UI baseline](docs/architecture/WEB_CLIENT.md).
- [Security policy](SECURITY.md), [contributing](CONTRIBUTING.md), [engineering gates](docs/engineering/DEFINITION_OF_DONE.md), [testing](docs/engineering/TESTING.md).
- [English/Chinese prompt library](prompts/README.md), [Lvy Ma profile](profiles/lvy-ma/README.md), [development skills](SKILLS.md).
- [License](LICENSE) and [third-party notices](NOTICE.md); [asset license review](docs/design-system/ASSET_LICENSES.md).

## License and notice

Original project materials are licensed under the Apache License 2.0 (`LICENSE`). Vendored/third-party components, icons, fonts and the avatar keep their own terms; see `NOTICE.md` for the summary: beUI components (MIT, 51 pinned files), `@gravity-ui/icons` (MIT), `lucide-react` (ISC, scoped internal icon exception `EX-0006-ICON-001` for official Prompt Input/Dropdown Menu), Source Han Serif SC (SIL OFL 1.1, no binary bundled), vivo Sans (referenced by family name only; no binary bundled; owner confirmed availability for repository/public release use on 2026-12-15) and `profiles/lvy-ma/avatar.jpg` (user-provided; owner confirmed open-source repository/release use on 2026-12-15; copyright holder remains the owner/user as provided).
