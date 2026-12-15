# SW-0032 local Docker application composition

This slice runs the real Sereinwhile Host, the built MobileWeb chat client,
PostgreSQL and a deterministic synthetic OpenAI-compatible provider together with
Docker Compose. A clean local start opens the real page at
`http://127.0.0.1:5217/`, not the old one-button SW-0003 preview. Since SW-0055
the clean product default requires owner setup/auth (one-time console setup code
and owner session/token); the explicit dev/demo override keeps the pre-SW-0055
plain-HTTP no-auth demo behavior. The old preview project remains a historical
probe and is not part of this start path.

The browser talks only to the Host. The Host resolves one owner, the provider
route, the integer price and the credential name from host environment. The
synthetic provider is an internal Compose dependency and never contacts an
external model endpoint. No live provider, paid call or real credential is used.

## Prerequisites

- Docker Engine or Docker Desktop with Compose v2.
- Network access for the first image build only: pinned base images, NuGet
  restore, npm install and the hash-pinned beUI vendor preparation.
- Several GB of free disk space for the first build and image cache, and roughly
  1.5 GB of memory for the running stack.

## Start

Clean product default (owner auth/setup), from the repository root:

```powershell
docker compose up -d --build --wait
docker compose ps
docker compose logs host   # prints the one-time setup code once on first start
Start-Process "http://127.0.0.1:5217/"
```

The clean default has no seeded demo Agents. Complete owner setup through the
SW-0055 API (`GET /api/setup/status` then same-origin `POST /api/setup/complete`
with the printed setup code and a chosen owner credential) or the headless Admin
`init`; browser wizard/login/control-center UI is SW-0062. After owner auth,
`POST /api/setup/agent` creates the optional first Agent (default Lvy Ma/budget/
`model.completion` grant) when the workspace is empty and the provider is ready.

Explicit dev/demo stack (preserves the pre-SW-0055 plain-HTTP no-auth behavior):

```powershell
docker compose -f compose.yaml -f compose.dev.yaml up -d --build --wait
docker compose -f compose.yaml -f compose.dev.yaml logs -f host
docker compose -f compose.yaml -f compose.dev.yaml down
```

The dev override sets `SEREINWHILE_DEV_NO_AUTH=1` and the demo bootstrap; it is
for trusted local/LAN development only, cannot be combined with remote exposure
or an access token, and must not be exposed publicly. The existing dev stack and
its untracked `.env` are intentionally not edited; recreate it with the dev
override when needed.

`Copy-Item .env.example .env` is optional because every Compose default is already
local-only. Use `.env` only when you want explicit local overrides. The named
database volume survives `docker compose down`; never run `down -v` on data you
want to keep.

The database survives `docker compose down`. Remove the named local database
volume only when you intentionally want a fresh demo database:

```powershell
docker compose down -v
```

This removes only the `sereinwhile-postgres-data` volume declared by this Compose
project. It does not run a global volume prune.

## Environment

| Variable | Default | Purpose |
|---|---|---|
| `SEREINWHILE_PUBLISH_INTERFACE` | `127.0.0.1` | Host interface on the Docker host. Keep this loopback; broader exposure is unsupported. |
| `SEREINWHILE_PUBLISH_PORT` | `5217` | Host port on the Docker host. |
| `SEREINWHILE_OWNER_USER_ID` | `local-owner` | The single owner resolved by the Host. The browser cannot choose it. |
| `SEREINWHILE_DEV_NO_AUTH` | `0` | Explicit dev/test no-auth opt-in (also set by `compose.dev.yaml`). Must not be combined with remote exposure or the access token; never the clean-install default. Set to `1` only for trusted local development/tests. |
| `SEREINWHILE_DB_NAME` | `sereinwhile` | Local database name. |
| `SEREINWHILE_DB_USER` | `sereinwhile` | Local database user. |
| `SEREINWHILE_DB_PASSWORD` | `sereinwhile-local-dev-only` | Clearly non-secret local development password. Do not reuse it. |
| `SEREINWHILE_DEMO_PROVIDER_KEY` | `local-demo-not-a-secret` | Clearly non-secret demo bearer key shared by the Host and synthetic provider. |
| `SEREINWHILE_DEMO_GRANT_EXPIRY` | `2030-12-31T23:59:59Z` | Fixed synthetic demo grant expiry. It keeps repeated starts on the original grant. Changing it after a demo volume exists changes the idempotent create payload; reset the local volume or expect a fail-closed idempotency conflict. |
| `SEREINWHILE_DREAMING_INTERVAL_SECONDS` | empty | Opt-in Host Dreaming loop period (1-3600 seconds). Empty disables the loop; the smoke runner uses 2 seconds and explicitly opts the Analyst Agent into Dreaming via `agent_autonomy_setting` (SW-0070: Host env + per-Agent flag + Available are all required). |
| `SEREINWHILE_ALLOW_REMOTE` | `0` | `1` enables the remote single-owner profile and requires the token and TLS certificate below. It also permits a specific LAN bind address. |
| `SEREINWHILE_ACCESS_TOKEN` | empty | 32-256 non-whitespace characters. When set, API routes accept `Authorization: Bearer <token>` or the browser's native Basic prompt (`owner:<token>`) alongside owner session cookies. |
| `SEREINWHILE_TLS_CERT_PATH` | empty | TLS certificate path, usually `/certs/sereinwhile.pfx` inside Compose. Enables HTTPS. |
| `SEREINWHILE_TLS_CERT_PASSWORD` | empty | PFX password. Keep it in a local `.env` or environment, never in the repository. |
| `SEREINWHILE_CERT_DIR` | `./certs` | Host directory mounted read-only at `/certs` for the certificate. It is git-ignored. |
| `SEREINWHILE_SOAK_SECONDS` | empty | Runner-only opt-in: after the normal checks, keep the isolated stack running and poll `/api/health` every 30 seconds for this many seconds. Unset or `0` disables the phase. |
| `SEREINWHILE_VOLUME_NAME` | `sereinwhile-postgres-data` | Named PostgreSQL volume. |
| `SEREINWHILE_NETWORK_NAME` | `sereinwhile-internal` | Internal Compose network for the Host, database and provider. |
| `SEREINWHILE_EDGE_NETWORK_NAME` | `sereinwhile-edge` | Host-only bridge network used by the published loopback port. |

The Host container binds `0.0.0.0` only because Docker's port publisher is outside
the container. That requires the explicit
`SEREINWHILE_ALLOW_CONTAINER_BIND=1` opt-in. The default Host configuration still
rejects every non-loopback bind, and the opt-in permits only `0.0.0.0` or `::`,
never a specific LAN address. Compose publishes only the Host port, and its
default host interface is loopback. PostgreSQL and the provider have no host port
and stay on the internal network. The Host also joins a separate bridge used only
for the published port; the database and provider are not attached to it. That
bridge is required for Docker port publishing and is not a general egress
allowance for the dependencies.

## Demo bootstrap and restart behavior

`SEREINWHILE_BOOTSTRAP_SCENARIO=demo` is allowed only with the explicit dev
`SEREINWHILE_DEV_NO_AUTH=1` (provided by `compose.dev.yaml`). It creates four
deterministic Agents and, because the dev override sets
`SEREINWHILE_DEMO_INCLUDE_REVOKED=1`, one revoked Agent for fail-closed
inspection. The bootstrap uses stable Agent IDs and command keys. Repeated
starts reuse existing rows instead of creating duplicates.
The deterministic demo status is applied only while the Agent is still at version
1, so a crash between create and the status write is repaired on the next start,
while an operator pause/resume/revoke at a later version survives. The demo grant
expiry is fixed and configurable;
it is not a production grant. A grant that has actually expired fails closed. Use
a fresh local volume or a host-side control-plane setup for a new grant.

A Host or container restart marks any pending chat turn as interrupted without
releasing its budget reservation. Completed conversations and their messages
remain in the named PostgreSQL volume and resume after the Host restarts.

## Remote single-owner profile

The clean product stack stays loopback-only and requires owner setup/session
auth over HTTP (session cookie not Secure when TLS is off). The remote profile is
opt-in: set `SEREINWHILE_ALLOW_REMOTE=1`, a 32+ character
`SEREINWHILE_ACCESS_TOKEN`, a PFX `SEREINWHILE_TLS_CERT_PATH`, its
`SEREINWHILE_TLS_CERT_PASSWORD`, and publish on the desired interface (for
example `SEREINWHILE_PUBLISH_INTERFACE=0.0.0.0`). A self-signed certificate
produces a browser warning that must be accepted; do not reuse the demo password
or token for anything public. Owner session cookies are `Secure` over HTTPS; the
decision-B Bearer/Basic token remains compatible for API clients and the native
Basic prompt. `/api/health`, `/api/setup/status`, `/api/auth/login` and
`/api/setup/complete` are public; all other API routes require credentials,
cross-origin mutations get 403, and repeated failures get 429. The Host still
has one owner and no multi-user authorization; keep the token private.

The EF migration history table is pinned to `public.__EFMigrationsHistory`. This
keeps a second start from moving the history table into the `sereinwhile` schema
when the PostgreSQL user also happens to be named `sereinwhile`.

## Verification

Run the deterministic configuration and Compose smoke checks from the repository
root:

```powershell
node tests/contracts/SW-0032/runner.mjs
```

The runner first checks the fail-closed Host bind policy and validates the Compose
definition without starting a container. If the Docker daemon is available it
starts an isolated Compose project with a unique name, volume, network and free
loopback port. It verifies the real Web page, roster, memory write/recall,
exclusion, deletion, supersession and restart persistence, the opt-in Dreaming
loop summary, a streamed synthetic reply with a typed source and usage, budget
settlement, conversation resume after a Host restart, paused/revoked Agent
failures and the browser request boundary. It removes only that project's
containers, images, networks and named volume. If Docker is unavailable, it
prints a clear `Not Run` message and does not claim a pass. Setting
`SEREINWHILE_SOAK_SECONDS` keeps the stack alive after the checks and repeatedly
verifies `/api/health`; the Dreaming loop and all services remain active during
the soak.

Host bind checks alone:

```powershell
dotnet run --project tests/contracts/SW-0032/HostBindChecks.csproj -c Release
```

## Verification results — 2026-12-13

Environment: Windows, Docker Engine 29.7.2, Docker Compose v5.5.0, .NET SDK
11.0.101 targeting net10.0, Node 24.13.0, npm 11.6.2, PostgreSQL 18.6 container.

| Command | Result |
|---|---|
| `node tests/contracts/SW-0032/runner.mjs` | Passed all non-Docker and Docker checks: fail-closed bind policy, Compose definition, clean startup health, real Web page, roster boundary, memory write/recall/exclusion/deletion/supersession and restart persistence, the opt-in Dreaming loop derived summary, streamed text/source/usage, persisted conversation, budget settlement, Host-container restart resume, paused/revoked fail-closed behavior, version-1 demo status repair with an operator-pause preservation control, browser request-field rejection and isolated cleanup. |
| `$env:SEREINWHILE_SOAK_SECONDS='300'; node tests/contracts/SW-0032/runner.mjs` | All checks passed, then the isolated stack stayed healthy for 300 seconds with the 2-second Dreaming loop enabled; the project resources were removed. |
| `$env:SEREINWHILE_SOAK_SECONDS='1800'; node tests/contracts/SW-0032/runner.mjs` | All checks passed, then the isolated stack stayed healthy for 1,800 seconds with the 2-second Dreaming loop enabled; the project resources were removed. |
| `$env:SEREINWHILE_SOAK_SECONDS='7200'; node tests/contracts/SW-0032/runner.mjs` | All checks passed, then the isolated stack stayed healthy for 7,200 seconds with the 2-second Dreaming loop enabled; five chat turns during the soak passed with validated usage; the project resources were removed. |
| Remote-profile product probe (2026-12-13) | HTTPS with a self-signed PFX and a local access token: `/api/health` returned 200 without credentials, `/api/roster` returned 401 without credentials, the same route returned 200 with the token, the LAN address served the health route, and an authenticated chat turn completed with usage 12/8 and 28 units. The real Web page loaded with the native Basic credentials and showed the Analyst roster. |
| `dotnet run --project tests/contracts/SW-0032/HostBindChecks.csproj -c Release` | 22 checks passed, including the remote token/TLS configuration and access-control checks. |
| `docker compose up -d --build --wait` | The default stack served `/api/health` with `{"status":"ok"}` and the real page with title `Sereinwhile` at `http://127.0.0.1:5217/`. The roster contained the four demo Agents and the revoked seed. |
| `dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release` | Passed with 0 warnings and 0 errors; Persistence and dependencies built transitively. |
| `dotnet format ... --verify-no-changes --no-restore` | Passed for Host, Persistence and the SW-0032 fixture. |
| `node scripts/quality.mjs` | All repository quality gates passed. |
| `npm --prefix src/Sereinwhile.MobileWeb audit --audit-level=high` | `found 0 vulnerabilities`. |
| NuGet `--vulnerable --include-transitive` | No vulnerable packages for Host, Persistence or the SW-0032 fixture. |
| `node tests/contracts/SW-0017/runner.mjs` | Passed all seed and restart groups as a regression check. |
| `node tests/contracts/SW-0017/browser.mjs` | 40 browser cases plus interaction checks passed, including the request boundary and resume after Host restart. |
| `$env:DOCKER_HOST='npipe:////./pipe/sw0032-missing-daemon'; node tests/contracts/SW-0032/runner.mjs` (temporary invalid Docker host, PowerShell) | Non-Docker checks passed; the runtime smoke printed `NOT RUN` and exited 0 without claiming a pass. |
| `git diff --check` | Passed. |

Not Run: live provider or paid call, host authentication/TLS/origin-CSRF or
multi-user authorization, native MAUI/WebView, real OS IME/keyboard, screen
reader, high-contrast or 200% zoom, multi-node budget coordination, native/device
soak or benchmark. A 7,200-second container soak passed; it is not a substitute
for a device or multi-node soak. Manual visual browser inspection was not performed by the agent; the
default stack was started for user inspection at `http://127.0.0.1:5217/`. Stop
it with `docker compose down`.

## Troubleshooting

- **Port already in use**: set `SEREINWHILE_PUBLISH_PORT` to another free port and
  run `docker compose up -d` again.
- **Build fails while pulling images or packages**: confirm registry, NuGet and
  npm access. The first build requires network access; later builds reuse layers.
- **Host unhealthy**: inspect `docker compose logs db provider host`. The Host
  waits for both dependencies to become healthy before it starts.
- **`libgssapi_krb5.so.2` message**: the official ASP.NET runtime image does not
  include the optional GSS/Kerberos library. The message comes from the Npgsql
  native probe; the PostgreSQL connection and the smoke checks still pass. It is
  not a credential or connectivity failure.
- **Login/credential-shaped data appears in logs**: not expected. The demo key is
  non-secret and the Host never logs the credential value, prompt body, provider
  URL or raw provider response.
- **Reset the demo**: `docker compose down -v` removes only this project's named
  volume. Changing `SEREINWHILE_DEMO_GRANT_EXPIRY` after a demo volume exists
  changes the idempotent create payload; the next start fails closed with an
  actionable idempotency conflict. Reset the volume or restore the previous
  expiry.
- **Database password change**: update `SEREINWHILE_DB_PASSWORD` in `.env` and
  remove the old local volume before starting; the connection string uses the
  same value. Avoid semicolons in the local password because the ADO.NET
  connection string is semicolon-delimited.

## Current limitations

- Single-owner owner setup/session auth, rate limiting, origin/CSRF checks and
  optional token/TLS are implemented (SW-0055); multi-user/OIDC/roles and the
  browser setup/login/control-center UI (SW-0062) are not. The explicit dev
  no-auth profile is only for trusted local development/tests.
- The provider is synthetic and deterministic by default. There is no live
  provider, paid call, production price or real credential path in this
  composition; provider readiness diagnostics are secret-free and perform no
  paid test call. Real provider settings remain host-side env/Admin CLI only.
- The browser still cannot create Agents, pause/resume/revoke an Agent, select an
  owner, or choose a provider endpoint, price or credential. The paused and
  revoked seeds are host-side demo fixtures.
- The revoked Agent is a local inspection fixture; it is not a general browser
  control workflow.
- Native MAUI/WebView, real OS IME/keyboard, screen-reader, high-contrast and
  200% zoom behavior are outside this Docker slice and remain Not Run.
- The synthetic source URL is a deterministic citation fixture and is not a real
  web source.
