# SW-0056 ordered migrations, retention and Option A reconciliation

This slice adds a tracked ordered migration path for Host-required SQL schemas,
bounded opt-in retention, and the Admin `reconcile` operator command for Option A
residuals. No UI, plugin/auth redesign, Option B/C transaction redesign, paid
call or Docker volume change is included.

## Contract

- **Tracked ordered migrations:** the new `Sereinwhile.Schema` project runs
  existing EF Core migrations first (`public."__EFMigrationsHistory"` is not
  rewritten), then applies the ordered SQL catalog and records
  `sereinwhile.schema_migration(version, name, checksum, applied_at)` (versions
  1-11: owner-auth, memory, profile, world, tasks, evolution, radar, cognition,
  outbox, inbox, scheduler). Host startup and Admin migration commands including
  `init` use it. Already populated volumes without `schema_migration` are
  adopted by running the existing idempotent scripts once and recording them;
  existing data is preserved. Applied rows are verified by name and normalized
  LF SQL SHA-256 checksum; unknown/newer rows, checksum/name mismatch, missing
  lower versions before a recorded later version, invalid plans and script
  failures fail closed without writing a migration record. Individual schema
  `ApplyAsync` methods remain usable by existing fixtures/tests. SW-0057 later
  appends migration `12:host-audit`, SW-0061 appends `13:chat-images`, SW-0070
  appends `14:autonomy-settings`/`15:cognitive-motivation`, SW-0075 appends
  `16:tool-memory-autonomy` and SW-0071 appends `17:plugins-studios`; the
  SW-0056 runner expects the 17-row catalog.
- **Retention (dry-run default):** `Admin retention [--apply]` deletes only
  owner/tenant-scoped rows in bounded transactional batches:
  - processed `outbox` rows for the owner tenant older than the cutoff, with
    their `projection_effect` and `consumer_receipt` rows deleted first;
  - `cognitive_event` rows for the owner older than the cutoff;
  - `inbox_item` rows for the owner with `status = 'Read'` older than the cutoff;
  - `radar_discovery` rows for the owner older than the cutoff unless the topic
    exists and is opted in or unexpired; `radar_topic` rows for the owner with
    `opted_in = false` and `expires_at` older than the cutoff.
  Unprocessed outbox, budget ledger and Agent/chat/memory/profile/world/task/
  evolution domain rows are never deleted. Options/env (validated):
  `--days` 1-3650 default 30 (`SEREINWHILE_RETENTION_DAYS`), `--batch-size`
  1-10000 default 500 (`SEREINWHILE_RETENTION_BATCH_SIZE`), `--max-batches`
  1-1000 default 20. Output is JSON counts/criteria only; idempotent on a fixed
  cutoff. Back up the database before `--apply`.
- **Option A reconciliation (dry-run default):** `Admin reconcile [--apply]
  [--stale-minutes 1-10080]` reports owner-scoped settled reservations without a
  completed chat turn, non-completed/interrupted turns with reservation state
  and retention, and completion drafts with conflict reason/disposition,
  tolerating a missing draft table and older schemas. `--apply` only:
  1. deletes redundant `chat_completion_draft` rows whose turn is Completed with
     the same assistant message id;
  2. marks stale Pending turns (default older than 15 minutes) with a Settled
     reservation and no draft as `Failed`/`Interrupted` with
     `reservation_retained=false` (the existing typed terminal state).
  It never mutates budget ledger rows, never completes drafts (Host startup
  recovery owns that), keeps conflict drafts and settled ledger orphans
  report-only, and is idempotent. Owner scope is enforced on every query/repair.
- **Schema tolerance/errors:** reconcile tolerates a pre-draft schema and
  retention skips absent optional target tables; unmigrated databases fail
  closed with typed `StoreUnavailable`.

## Run

From the repository root with PostgreSQL 18 tools installed:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0056/runner.mjs
```

The runner builds the Host and Admin CLI, starts a disposable loopback
PostgreSQL cluster in a temp directory, runs the real Admin CLI/Host binaries
against synthetic fixtures, and removes only its temp directory. No live/paid
provider call, real secret or Docker volume is used.

## Evidence (2026-12-15, working tree)

- `node tests/contracts/SW-0056/runner.mjs` — passed all phases: tracked
  migration adoption/upgrade of a populated pre-migration volume with Host
  startup, Admin `init` catalog application, checksum/order fail-closed checks;
  retention dry-run/bounded apply/full apply/idempotence/FK-integrity/domain
  preservation/owner-tenant isolation/validation; reconcile dry-run/apply/
  idempotence/owner isolation/unchanged ledger/schema tolerance/unmigrated
  fail-closed.
- `node scripts/quality.mjs` — passed all 32 backend build/format projects,
  probes and Web/MobileWeb checks.
- Existing regression runners: `node tests/contracts/SW-0017/runner.mjs`,
  `node tests/contracts/SW-0036/runner.mjs`, `node tests/contracts/SW-0055/runner.mjs`
  and `node tests/contracts/SW-0032/runner.mjs` (non-Docker checks plus its full
  isolated Docker runtime smoke; only its own project resources were removed)
  passed. Live/paid calls remain Not Run in this round.
