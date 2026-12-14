# SW-0036 host-side Agent admin CLI

This fixture exercises `Sereinwhile.Admin`, the host-side setup/control CLI for
the single-owner local MVP. It creates a disposable PostgreSQL cluster, applies
the real EF migrations, and runs the real CLI. No model provider, network
service, browser or credential value is used.

## Commands covered

- `init [--check]` for the SW-0055 single-owner credential: checks state without
  reading a credential, or reads `SEREINWHILE_OWNER_CREDENTIAL`/stdin, stores a
  PBKDF2-SHA256 hash and never echoes or prints the credential; idempotent when
  already configured. The SW-0055 runner also covers `init`.
- `list` on an empty and populated roster
- `recovery` diagnostic report (active reservations, non-completed turns with
  a reservation id, settled reservations without a completed chat turn) on an
  empty database and against a populated SQL fixture, including a completed
  control row that must not be reported, a completed turn whose assistant
  message is missing that must still be reported, a second owner whose
  reservations and turns must not leak, and an unmigrated database that must
  fail closed with a typed JSON error before any migration runs
- `create` with a grant and hard budget allocation
- `show` and `export`
- `configure` model
- `resume`, `pause`, idempotent `pause` replay and `revoke`
- `dreaming --agent <guid>` applies the embedded memory/scheduler schemas,
  configures the scheduler budget, enqueues one durable Dreaming task, runs the
  one-pass worker and prints the task id, counts and checkpoint; the fixture
  proves empty, created and idempotent repeat runs
- `audit`
- stale-version rejection

## Run

From the repository root with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0036/runner.mjs
```

The runner builds `src/Sereinwhile.Admin`, starts a random loopback PostgreSQL
cluster in a temporary directory, runs the CLI with a synthetic host environment
and removes only the cluster directory it created. The temporary database user
password reaches the CLI through the generated connection string and is never
printed.

## CLI

```powershell
$env:SEREINWHILE_DATABASE = "Host=127.0.0.1;Port=5432;Database=sereinwhile;Username=...;Password=..."
$env:SEREINWHILE_OWNER_USER_ID = "local-owner"
dotnet run --project src/Sereinwhile.Admin/Sereinwhile.Admin.csproj -c Release -- list

dotnet run --project src/Sereinwhile.Admin/Sereinwhile.Admin.csproj -c Release -- create `
  --name "Analyst" --provider "synthetic" --model "local-model" `
  --secret-key-name "SEREINWHILE_OPENAI_API_KEY" --budget-limit 10000
```

`--secret-key-name` is an environment-variable name. The CLI never accepts or
prints a credential value and never calls a model provider. For a headless owner
bootstrap, `init --check` reports owner/workspace state and `init` creates the
owner credential from `SEREINWHILE_OWNER_CREDENTIAL` or one stdin line (never a
CLI option). The HTTP Host exposes only the SW-0055 setup first-Agent endpoint
and no general Agent-management endpoints; this is a deliberate host-side
boundary.
