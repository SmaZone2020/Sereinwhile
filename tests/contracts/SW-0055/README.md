# SW-0055 owner onboarding, auth/session and production profile

This slice adds the backend product onboarding contract and an explicit dev/test
profile. No browser wizard or login UI is included; that is SW-0062. The clean
Compose default requires owner setup/session authentication, while
`compose.dev.yaml` preserves the pre-SW-0055 plain-HTTP no-auth demo stack.

## Contract

- **Setup state:** `GET /api/setup/status` is public and read-only. It returns
  `setupRequired`, `ownerConfigured`, `existingWorkspace`, `existingAgents`,
  `authMode` (`owner` or `dev-no-auth`) and secret-free provider readiness
  (`configured`, `routeValid`, `secretAvailable`, `ready`, provider/model names
  and guidance key/text). It never returns the endpoint, secret key name, secret
  value, prices or owner id, and performs no provider test call.
- **One-time setup code:** in owner auth mode with no persisted owner credential,
  the Host generates a 32-hex setup code at startup only, prints it once to the
  console, and keeps it only in memory. It is single-use, expires after 15
  minutes and locks after 5 failed attempts. Restarting a still-unconfigured
  Host issues a new code. The code is never stored or logged again.
- **Owner credential/session:** `POST /api/setup/complete` (same-origin) accepts
  `{ "setupCode", "credential" }`, stores the credential as a PBKDF2-SHA256 hash
  (600,000 iterations, random 16-byte salt, constant-time verify) and returns an
  HttpOnly, SameSite=Strict `sereinwhile_session` cookie (`Secure` when HTTPS is
  enabled). Session tokens are random 32-byte base64url strings stored only as
  SHA-256 hashes with a 7-day lifetime. Replays return 409
  `SetupAlreadyCompleted`; setup endpoints fail closed in dev no-auth mode.
- **Auth endpoints:** `POST /api/auth/login` (owner credential, rate-limited
  failed attempts), `POST /api/auth/logout` (owner-authenticated session
  revocation and cookie clearing) and `GET /api/auth/me` (owner-authenticated
  session summary). Mutating API requests with a mismatched `Origin` return 403
  `OriginRejected`. Decision-B `SEREINWHILE_ACCESS_TOKEN` Bearer/Basic auth
  remains compatible alongside owner sessions.
- **Route boundary:** `/api/health`, `/api/setup/status`, `POST /api/auth/login`
  and `POST /api/setup/complete` are public; every other API route requires owner
  session or token auth. Static assets stay reachable for the future setup UI.
  `SEREINWHILE_DEV_NO_AUTH=1` is explicit dev/test-only and rejected with remote
  exposure, an access token or demo bootstrap unless explicitly intended.
- **First Agent:** `POST /api/setup/agent` requires owner auth, an empty
  workspace and a ready provider. It accepts only an optional name and
  `budgetLimitUnits` (unknown fields such as owner/provider/credentials are
  rejected), defaults to `Lvy Ma`, 100,000 user-interaction units, Available
  status and one explicit `model.completion` grant, and keeps all autonomy loops
  off. Existing workspace data preserves Agents and returns 409
  `ExistingWorkspace`; owner credential setup still succeeds. A provider-pending
  workspace can finish owner setup and skip first-Agent creation; chat fails
  closed with `ConfigurationUnavailable` guidance, and first-Agent creation
  returns 409 `ProviderNotReady` with no Agent created.
- **Admin CLI:** `Sereinwhile.Admin init --check` reports owner/workspace state;
  `init` creates the owner credential from `SEREINWHILE_OWNER_CREDENTIAL` or one
  stdin line, never from a CLI option, never echoes it, and stores only the
  PBKDF2 hash. It is idempotent and preserves existing Agents. Existing `create`
  remains the headless first-Agent path after `init`.
- **Persistence:** `owner_credential` and `owner_session` are created by the
  idempotent embedded SQL `0002-owner-auth.sql` via `OwnerAuthSchema.ApplyAsync`
  at Host startup / Admin `init`. Existing EF-managed volume data is untouched.
- **Compose:** `compose.yaml` is the clean product default (owner auth/setup, no
  demo seeds, loopback port publication). `compose.dev.yaml` is the explicit dev
  override (`SEREINWHILE_DEV_NO_AUTH=1`, demo seeds, revoked seed) used by the
  SW-0032 runtime smoke and documented in the README. The existing running dev
  stack and untracked `.env` were not modified.

## Run

From the repository root with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0055/runner.mjs
```

The runner builds the Host, Admin CLI and `OnboardingChecks.csproj`, starts a
disposable loopback PostgreSQL cluster in a temp directory, exercises real Host
processes and Admin commands, and removes only its temp directory. No live/paid
provider call, real credential, Docker volume or browser is used.

## Evidence (2026-12-15, working tree)

- `node scripts/quality.mjs` — passed all repository build/format/web gates.
- `node tests/contracts/SW-0055/runner.mjs` — passed unit checks (PBKDF2, setup
  code expiry/attempt/single-use, diagnostics secret safety, limiter) and Host
  phases: Admin `init`; fresh setup/auth/login/logout/me/first-Agent/rate-limit
  and database secret scans; existing-data preservation with provider-pending
  fail-closed chat; decision-B Bearer/Basic compatibility; explicit dev no-auth
  profile with setup/auth mutations closed.
- `node tests/contracts/SW-0017/runner.mjs` — passed (dev no-auth runner env
  updated); `node tests/contracts/SW-0036/runner.mjs` — passed.
- `node tests/contracts/SW-0032/runner.mjs` — passed Host bind/bootstrap checks,
  Compose product-default/dev-override definition checks and the full isolated
  Docker runtime smoke through `compose.dev.yaml` (cleanup removed only its
  isolated project resources).
- `dotnet format ... --verify-no-changes --no-restore` — passed for Host, Admin,
  Persistence, SW-0055 OnboardingChecks and SW-0032 HostBindChecks.

Not Run: a full Docker runtime smoke of the clean product default (its Compose
definition is checked and the same image/auth code passed in-process tests), a
real TLS/HTTPS runtime handshake, live/paid provider calls, browser
setup/login/wizard UI (SW-0062), and native platforms. SW-0056 now folds the
owner-auth SQL into the tracked ordered Host/Admin migration catalog while
keeping `OwnerAuthSchema.ApplyAsync` for existing fixtures.
