# SW-0008 — Database ownership spike

Phase 0 spike proving that PostgreSQL 18 can own authoritative state, a durable
outbox, and consumer dedupe in a single store. The runner provisions its own
disposable PostgreSQL cluster from scratch, applies synthetic SQL fixtures, and
asserts the behaviors that the architecture proposal depends on:

> one durable transaction for authoritative state and outbox … consumers
> record eventId for dedupe … per-user/agent authorization in every access
> path, optimistic version, UTC timestamps, immutable IDs, typed failure.

No application, ORM (EF Core / Marten), or third-party package is used. The
fixtures and runner use only PostgreSQL 18 SQL and Node.js 24 builtins.

## What it proves

| # | Behavior | Mechanism |
|---|---|---|
| 01 | Single-transaction state + outbox roll back together on error | A subtransaction writes `agent_state` + `outbox`, then injects a `unique_violation`; both writes are asserted absent. |
| 02 | Rollback on session death before commit | A background `psql` session holds an uncommitted state+outbox write; the runner calls `pg_terminate_backend`, then asserts neither write is visible. |
| 03 | Resume after commit survives a real restart | State+outbox are committed, the cluster is stopped and started with `pg_ctl`, then re-asserted. |
| 03b | Logical restore | A custom-format dump is restored into a separate database and checked for committed state and its pending event. |
| 04 | Consumer interruption before acknowledgement | Commit the receipt and projection together. Simulate interruption by omitting the acknowledgement. Redelivery produces no second effect. Verify a second consumer, reject foreign tenant receipts and confirm acknowledgement. |
| 05 | Tenant scope | Two tenants own state for the same `agent_id`; composite key and tenant-scoped reads isolate them. |
| 06 | Optimistic concurrency / version | Two real sessions interleave; the stale `UPDATE … WHERE version = 1` affects zero rows after the winner bumps to version 2. |
| 07 | Event uniqueness | A duplicate `event_id` is rejected by the outbox primary key. |

## Schema

The [migration](../../../src/Sereinwhile.Persistence/Sql/0001-state-and-outbox.sql) creates the `sereinwhile` schema. It is applied twice on the fresh cluster. This checks repeatability on a matching schema, not repair of arbitrary schema drift.

- `tenant` — tenancy root.
- `agent_state` — authoritative state, composite key `(tenant_id, agent_id)`,
  `version` guard.
- `outbox` — durable events, globally unique `event_id`, `processed` flag.
- `consumer_receipt` — durable receipt keyed by tenant, event and consumer.
- `projection_effect` — scoped record of the consumer effect.

Identifiers are synthetic and deterministic (e.g.
`20000000-0000-4000-8000-000000000004`), so runs are reproducible and never
touch real data.

## Isolation and safety

- The runner creates a **new** cluster with `initdb --locale=C --encoding=UTF8
  --auth=scram-sha-256` in a fresh temp directory.
- The superuser password is **random**, written to a temporary `--pwfile` that
  is deleted immediately after `initdb`, and passed to client tools only through the
  `PGPASSWORD` environment variable — never in a command argument or log. The
  server itself is started without the password in its environment.
- `pg_ctl start` listens on **loopback only** (`listen_addresses=127.0.0.1`) on
  a random high port.
- `psql` runs with `-X` and `ON_ERROR_STOP=1` (`-v ON_ERROR_STOP=1`).
- All children are spawned with `shell: false`; inherited `PG*` environment
  variables are stripped before every spawn.
- Cleanup runs in a `finally` block: the cluster is stopped, and the temp
  directory is removed **only** if the runner created it and the cluster is
  stopped. A failed stop leaves the directory in place for inspection.
- No connection is ever made to an existing service or database; no persistent
  change is made outside the disposable temp directory.

## Prerequisites

- Node.js 24 (ESM + `node:*` builtins only; no `npm install`).
- PostgreSQL 18 tools (`initdb`, `pg_ctl`, `psql`, `postgres`, `pg_dump`, `pg_restore`).
- `PG_BIN` environment variable set to the **absolute** directory containing
  those binaries (e.g. `C:\PostgreSQL\18\bin`).

## Run

From this directory, with `PG_BIN` exported:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node runner.mjs
```

Each scenario prints a `PASS` line with the assertion notice emitted by the
fixture. A nonzero exit means a scenario assertion failed; the failing
scenario's stderr is included.

## Evidence

Windows, PostgreSQL 18.6, Node 24.13.0, 2026-12-12. The initial Windows startup waited for inherited output pipes. The runner now uses the server log during startup. The repaired run passed through verified shutdown and removal. The tenant tests exercise scoped predicates and constraints, not application authorization or row-level security. Logical restore uses synthetic local data only. No production backup policy or ORM integration was exercised. See [ADR-0006](../../../docs/adr/0006-relational-state-and-outbox.md).
