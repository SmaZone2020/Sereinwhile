// SW-0008 database ownership spike runner.
// Creates a disposable PostgreSQL cluster, applies the real persistence
// migration, and proves the required behaviors:
//   1. single-transaction state+outbox rollback on error
//   2. rollback on session death before commit
//   3. durability across a real PostgreSQL restart (resume after commit)
//   3b. custom-format dump restored into a separate fresh database
//   4. consumer crash between durable receipt and ack, then dedupe
//   5. tenant scope
//   6. optimistic concurrency / version guard
//   7. event uniqueness
// Node builtins only. No shell, no network beyond loopback, no persistent
// changes. Cleanup stops the cluster, verifies `pg_ctl status` reports
// "not running" (exit code 3), and only then removes the temp directory.

import { mkdtemp, rm, stat } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  resolvePgBin,
  assertTools,
  assertDisposableDir,
  sleep,
  PG_CTL_STATUS_STOPPED,
} from "./lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const SQL = join(HERE, "sql");

// The schema fixture lives in the persistence project; the spike applies that
// real file so the migration itself is exercised rather than a copy.
const MIGRATION = resolve(
  HERE,
  "..",
  "..",
  "..",
  "src",
  "Sereinwhile.Persistence",
  "Sql",
  "0001-state-and-outbox.sql",
);
const RESTORED_DATABASE = "sw0008_restore";

function report(name, detail) {
  console.log(`PASS  ${name}${detail ? ` — ${detail}` : ""}`);
}

async function runFixture(cluster, file, label) {
  const res = await cluster.psqlFile(join(SQL, file));
  const notices = res.stderr
    .split(/\r?\n/)
    .filter((line) => line.includes("SW-0008-"))
    .join("; ");
  report(label, notices || "ok");
}

// Wait until a backend with the given application_name is running a query
// that contains `fragment` (used to confirm a holder is past its writes).
async function waitForQuery(cluster, appName, fragment, timeoutMs = 20000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    const res = await cluster.psql(
      `SELECT pid FROM pg_stat_activity WHERE application_name = '${appName}' AND query LIKE '%${fragment}%' AND pid <> pg_backend_pid() ORDER BY pid LIMIT 1`,
      { quiet: true },
    );
    const pid = res.stdout.trim();
    if (pid) return pid;
    await sleep(100);
  }
  throw new Error(`SW-0008: timed out waiting for backend "${appName}" running "${fragment}".`);
}

async function assertMigrationPresent() {
  let info;
  try {
    info = await stat(MIGRATION);
  } catch (err) {
    throw new Error(`SW-0008: migration file not found at ${MIGRATION} (${err.code ?? err.message}).`);
  }
  if (!info.isFile()) {
    throw new Error(`SW-0008: migration path is not a file: ${MIGRATION}.`);
  }
}

let cluster = null;
let baseDir = null;
let created = false;

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  await assertMigrationPresent();

  baseDir = await mkdtemp(join(tmpdir(), "sw0008-"));
  created = true;
  cluster = new PgCluster({ pgBin, baseDir });

  await cluster.init();
  await cluster.start();

  const ver = await cluster.psql("SELECT current_setting('server_version_num')::int", { quiet: true });
  const serverVersionNum = Number(ver.stdout.trim());
  console.log(`INFO  PostgreSQL server_version_num=${serverVersionNum} on 127.0.0.1:${cluster.port}`);
  if (!Number.isInteger(serverVersionNum) || serverVersionNum < 180000) {
    throw new Error(`SW-0008: expected PostgreSQL 18+ (server_version_num >= 180000), got ${serverVersionNum}.`);
  }

  // Apply the real migration twice. The second apply must succeed without
  // touching existing data, which is what makes redeploying safe.
  await cluster.psqlFile(MIGRATION);
  await cluster.psqlFile(MIGRATION);
  report("migration applied twice (idempotent)", MIGRATION);

  // 01 — single-transaction state+outbox rollback on error.
  await runFixture(cluster, "01-rollback.sql", "01 single-transaction state+outbox rollback on error");

  // 02 — session death before commit rolls back both writes.
  await cluster.psqlFile(join(SQL, "02-session-death-setup.sql"));
  const holder = cluster.psqlSpawn(["-f", join(SQL, "02-session-death-holder.sql")]);
  const holderPid = await waitForQuery(cluster, "sw0008-02-holder", "pg_sleep");
  await cluster.psql(`SELECT pg_terminate_backend(${holderPid})`, { quiet: true });
  const holderRes = await holder.done;
  if (holderRes.code === 0) {
    throw new Error(
      "SW-0008: 02 session holder exited 0; a terminated holder must exit nonzero so session death is proven.",
    );
  }
  await cluster.psqlFile(join(SQL, "02-session-death-assert.sql"));
  report("02 rollback on session death before commit", `holder exited ${holderRes.code}`);

  // 03 — committed state+outbox survive a real restart (resume after commit).
  await cluster.psqlFile(join(SQL, "03-restart-setup.sql"));
  await cluster.psqlFile(join(SQL, "03-restart-assert.sql"));
  report("03 committed state+outbox visible before restart");
  await cluster.restart();
  console.log(`INFO  restarted PostgreSQL on 127.0.0.1:${cluster.port}`);
  await cluster.psqlFile(join(SQL, "03-restart-assert.sql"));
  report("03 resume after commit survives real restart");

  // 03b — custom-format dump restored into a separate fresh database. The
  // same durability assertions must pass against the restored copy, proving
  // the backup carries the committed state and outbox, not just the schema.
  const dumpFile = join(baseDir, "sw0008.dump");
  const dump = await cluster.dumpCustom(cluster.database, dumpFile);
  await cluster.createDatabase(RESTORED_DATABASE);
  await cluster.restoreCustom(RESTORED_DATABASE, dumpFile);
  const restoredName = await cluster.psql("SELECT current_database()", {
    database: RESTORED_DATABASE,
    quiet: true,
  });
  if (restoredName.stdout.trim() !== RESTORED_DATABASE) {
    throw new Error(
      `SW-0008: restore target is "${restoredName.stdout.trim()}", expected "${RESTORED_DATABASE}".`,
    );
  }
  await cluster.psqlFile(join(SQL, "03-restart-assert.sql"), { database: RESTORED_DATABASE });
  report(
    "03b pg_dump custom format restores into a fresh database",
    `${dump.size} bytes; scenario 03 assertions re-passed in ${RESTORED_DATABASE}`,
  );

  // 04 — consumer crash between durable receipt and ack, then dedupe.
  await runFixture(cluster, "04-dedupe.sql", "04 consumer crash between receipt and ack is deduped");

  // 05 — tenant scope.
  await runFixture(cluster, "05-tenant-scope.sql", "05 tenant scope isolates identical agent_id");

  // 06 — optimistic concurrency with real interleaving.
  await cluster.psqlFile(join(SQL, "06-concurrency-setup.sql"));
  const sessionA = cluster.psqlSpawn(["-f", join(SQL, "06-concurrency-A.sql")]);
  await waitForQuery(cluster, "sw0008-06-A", "pg_sleep");
  await cluster.psqlFile(join(SQL, "06-concurrency-B.sql"));
  const aRes = await sessionA.done;
  if (aRes.code !== 0) {
    throw new Error(`SW-0008: 06 session A failed (${aRes.code}):\n${aRes.stderr}`);
  }
  report(
    "06 optimistic concurrency guard rejects stale write",
    aRes.stderr
      .split(/\r?\n/)
      .filter((line) => line.includes("SW-0008-"))
      .join("; "),
  );

  // 07 — event uniqueness.
  await runFixture(cluster, "07-event-uniqueness.sql", "07 event_id is unique");
}

// Stop the cluster, prove it is stopped with `pg_ctl status`, and only then
// remove the temp directory. Returns a list of cleanup problems; the caller
// turns any problem into a nonzero exit. The directory is left in place when
// the stop cannot be verified so the failure can be inspected.
async function cleanup() {
  const problems = [];
  if (!created || !baseDir) {
    return problems;
  }

  if (cluster) {
    if (cluster.started) {
      try {
        await cluster.stop();
      } catch (err) {
        problems.push(`stop failed: ${err.message}`);
      }
    }

    let status;
    try {
      status = await cluster.status();
    } catch (err) {
      problems.push(`pg_ctl status failed: ${err.message}`);
    }
    if (!status) {
      problems.push(`cannot verify that the cluster is stopped; leaving ${baseDir} for inspection.`);
      return problems;
    }
    // Removal is allowed only on the documented "not running" status. Any
    // other code (0 = running, 4 = missing/invalid data directory) means the
    // state is unproven, so the directory is kept and the run fails.
    if (status.code !== PG_CTL_STATUS_STOPPED) {
      const detail = status.stderr.trim() || status.stdout.trim();
      problems.push(
        `pg_ctl status exited ${status.code} (expected ${PG_CTL_STATUS_STOPPED} = not running)${
          detail ? `: ${detail}` : ""
        }; leaving ${baseDir} for inspection.`,
      );
      return problems;
    }
  }
  // A null cluster object means initdb was never invoked (it is constructed
  // immediately after mkdtemp), so the created directory owns no postmaster.

  const disposableDir = assertDisposableDir(baseDir, { prefix: "sw0008-" });
  try {
    await rm(disposableDir, { recursive: true, force: true });
    console.log(`INFO  removed verified-stopped temp cluster at ${disposableDir}`);
  } catch (err) {
    problems.push(`rm failed for ${disposableDir}: ${err.message}`);
  }
  return problems;
}

let failed = false;

try {
  await main();
} catch (err) {
  failed = true;
  console.error(`\nSW-0008 FAILED: ${err.message}`);
}

let cleanupProblems = [];
try {
  cleanupProblems = await cleanup();
} catch (err) {
  cleanupProblems = [`unexpected cleanup error: ${err.message}`];
}
for (const problem of cleanupProblems) {
  console.error(`SW-0008: cleanup failure: ${problem}`);
}
if (cleanupProblems.length > 0) {
  failed = true;
}

if (failed) {
  process.exitCode = 1;
} else {
  console.log("\nSW-0008: all scenarios passed, temp cluster verified stopped and removed.");
  process.exitCode = 0;
}
