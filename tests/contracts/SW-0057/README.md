# SW-0057 auth-consistent management, audit, limits and health

This slice adds the owner-authenticated management API consumed by the future
control-center UI, durable owner-scoped host audit, bounded per-route rate limits,
dependency-aware readiness, and owner-authenticated operational stats. No UI,
browser setup/login screen, release packaging or unauthenticated admin route is
included.

## Contract

- **Migration catalog note:** the SW-0071 slice appends version 17
  `plugins-studios`; the SW-0057 runner expects 17 tracked rows.
- **Management auth:** every `/api/management/*` route is under the existing
  owner auth middleware (owner session cookie or decision-B token). There is no
  unauthenticated admin route. In explicit `SEREINWHILE_DEV_NO_AUTH=1` mode chat
  remains open, but management reads/mutations fail closed with 403
  `ManagementRequiresOwnerAuth` unless a valid owner session happens to exist.
- **Management API:**
  - `GET /api/management/agents` and `GET /api/management/agents/{agentId}` —
    owner-scoped Agent snapshot (`status`, `version`, grants, budget allocations,
    optional ledger budget state); never returns endpoint, secret key name or
    secret value.
  - `POST /api/management/agents` — bounded `name` (default `Lvy Ma`),
    `budgetLimitUnits` (required user-interaction hard limit), `commandId`
    (required idempotent), optional `agentId` (deterministic per owner/command
    when omitted), optional `provider`/`model`/`secretKeyName` that must either
    be omitted or exactly match the host trusted route (`ModelRouteMismatch`
    otherwise). Creates one explicit basic model grant from host configuration,
    all autonomy loops stay default off, and the new Agent is Available.
  - `PUT /api/management/agents/{agentId}/model` — model within the trusted route
    with `commandId` + `expectedVersion`.
  - `POST /api/management/agents/{agentId}/pause|resume|revoke` —
    `commandId` + `expectedVersion`; typed `VersionConflict`, `AgentRevoked`,
    `AgentNotFound` errors and idempotent replays.
  - `GET /api/management/audit?category=&limit=&cursor=` — owner-scoped bounded
    audit trail pages (limit 1-200) with opaque cursor.
  - `GET /api/management/stats` — owner-scoped operational stats: outbox
    pending/processed/receipts/effects, Inbox status counts, cognition
    agents/events/commits and loop enable/interval summary. No endpoint, key
    name, secret or connection detail is exposed.
- **Audit:** migration `12:host-audit` adds `sereinwhile.host_audit_event`
  (`category` in management/tool/radar/auth, bounded action/target/resource
  prefix/tool class/outcome/error code, UTC timestamp, owner scope). Records
  management mutations, first-Agent setup, tool execution effective name/scope/
  class/outcome, Radar topic create/opt-in, and auth setup/login/logout
  success/failure. Never stores credentials, tokens, cookies, provider secrets,
  prompts, reasoning, tool arguments or tool results. Management mutations
  pre-write an audit row so an unavailable audit store fails closed with 503
  `AuditUnavailable` before mutation; a final outcome update failure is typed
  503 and the pending row remains. Best-effort auth/tool/radar audit failures
  are logged as generic warnings without breaking the primary path.
- **Rate limits:** in-process singleton fixed windows (60s, injected
  `TimeProvider` for tests) with typed 429 `TooManyRequests` and numeric
  `Retry-After`, keyed by route class + client address. Defaults per minute:
  chat send 60 (`SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE`), tool execution 30
  (`SEREINWHILE_RATE_LIMIT_TOOL_PER_MINUTE`), management mutations 60
  (`SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE`), Radar topic writes 60
  (`SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE`). Auth/login limiters already exist
  and now also set `Retry-After`.
- **Health and readiness:** `GET /api/health` stays the public liveness contract
  `{ "status": "ok" }`. New public `GET /api/readiness` returns 200
  `{ "status": "ready", "checks": ... }` or 503 `degraded`/`unavailable` with
  database, migration catalog, provider route/secret readiness, outbox table and
  default-off loop booleans; no secrets or connection details.

## Run

From the repository root with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0057/runner.mjs
```

The runner builds the unit checks, Host and Admin CLI, starts a disposable
loopback PostgreSQL cluster in a temp directory, exercises the real Host binary
(synthetic provider route only, local mock MCP stdio fixture), and removes only
its own temp directories/project resources. No live/paid provider call, real
secret or Docker volume is used.

## Evidence (2026-12-15, working tree; supervisor re-run/commit pending)

- `node scripts/quality.mjs` — passed all backend build/format checks, probes
  and Web/MobileWeb checks (`[quality] all checks passed`).
- `node tests/contracts/SW-0057/runner.mjs` (with `PG_BIN=C:\Program Files\PostgreSQL\18\bin`)
  — passed unit checks (rate limiter virtual clock/per-class windows, auth
  limiter clock/retry-after, rate-limit env defaults/validation, audit cursor
  validation, readiness unavailable with unreachable DB and secret-free output)
  and disposable-PostgreSQL Host phases: migration 12 host-audit, readiness
  ready/degraded, unauthenticated management 401, owner session create/lifecycle/
  version/idempotency/model-route errors, tool execution success+denied audit
  through local mock MCP stdio fixture, Radar topic create/opt-in audit, auth
  setup/login/logout audit, owner-scoped audit pagination/filter/secret scan,
  audit-unavailable fail-closed mutation, stats counts, dev no-auth management
  403 while chat remains, and management rate-limit 429+Retry-After. Disposable
  cluster/temp dirs removed; no live/paid call or Docker volume touched.
- Regression runners passed on the same working tree:
  `node tests/contracts/SW-0056/runner.mjs` (12-migration catalog updated),
  `node tests/contracts/SW-0055/runner.mjs`,
  `node tests/contracts/SW-0017/runner.mjs`,
  `node tests/contracts/SW-0036/runner.mjs`, and
  `node tests/contracts/SW-0032/runner.mjs` (bind/Compose checks plus isolated
  Docker runtime smoke; only its own project resources removed; existing dev
  stack/volume untouched).
- Not Run: browser control-center UI (SW-0062), full test matrix (SW-0058),
  live/paid provider calls, release packaging, push/tag/release.
