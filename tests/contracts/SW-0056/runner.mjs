// SW-0056 tracked migrations, bounded retention and Option A reconciliation.
// Uses a disposable PostgreSQL cluster and the real built Host/Admin binaries.
// No live provider, paid call, real credential, Docker volume or browser UI is
// used. Every child process and the cluster are stopped/removed in cleanup.

import { spawn } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  pickFreePort,
  resolvePgBin,
  sanitizedEnv,
  PG_CTL_STATUS_STOPPED,
} from "../SW-0017/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const HOST_PROJECT = join(ROOT, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj");
const HOST_DLL = join(ROOT, "src", "Sereinwhile.Host", "bin", "Release", "net10.0", "Sereinwhile.Host.dll");
const ADMIN_PROJECT = join(ROOT, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj");
const ADMIN_DLL = join(ROOT, "src", "Sereinwhile.Admin", "bin", "Release", "net10.0", "Sereinwhile.Admin.dll");

const OWNER = "owner-sw0056";
const OTHER_OWNER = "owner-sw0056-other";
const DATABASES = {
  migrate: "sw0056_migrate",
  admin: "sw0056_admin",
  mismatch: "sw0056_mismatch",
  retention: "sw0056_retention",
  reconcile: "sw0056_reconcile",
  partial: "sw0056_partial",
  empty: "sw0056_empty",
};
const EXPECTED_MIGRATIONS =
  "1:owner-auth,2:memory,3:profile,4:world,5:tasks,6:evolution,"
  + "7:radar,8:cognition,9:outbox,10:inbox,11:scheduler,12:host-audit,13:chat-images,"
  + "14:autonomy-settings,15:cognitive-motivation,16:tool-memory-autonomy,17:plugins-studios"
  + ",18:communication-workspace-radar";

const children = new Set();
let cluster;
let baseDir;

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

function cleanedEnv(overrides = {}) {
  const env = sanitizedEnv();
  for (const key of Object.keys(env)) {
    if (key.startsWith("SEREINWHILE_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
}

function connectionString(database) {
  return `Host=127.0.0.1;Port=${cluster.port};Database=${database};`
    + `Username=${cluster.superuser};Password=${cluster.password};`
    + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
}

function adminEnv(database, overrides = {}) {
  return cleanedEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    ...overrides,
  });
}

function hostEnv(database, port, overrides = {}) {
  return cleanedEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
    SEREINWHILE_PORT: String(port),
    SEREINWHILE_DEADLINE_SECONDS: "10",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
    ...overrides,
  });
}

function run(command, args, { env, timeout = 300_000, input } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["pipe", "pipe", "pipe"],
      env: env ?? cleanedEnv(),
      cwd: ROOT,
    });
    children.add(child);
    let stdout = "";
    let stderr = "";
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      child.kill();
    }, timeout);
    child.stdout.on("data", (chunk) => {
      stdout += chunk;
    });
    child.stderr.on("data", (chunk) => {
      stderr += chunk;
    });
    child.once("error", (error) => {
      clearTimeout(timer);
      children.delete(child);
      reject(error);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      children.delete(child);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
    if (input !== undefined) {
      child.stdin.write(input);
    }
    child.stdin.end();
  });
}

async function runChecked(command, args, options, label) {
  const result = await run(command, args, options);
  if (result.timedOut || result.code !== 0) {
    throw new Error(
      `${label} failed (${result.timedOut ? "timed out" : result.code}):\n`
        + `${result.stderr || result.stdout || "no output"}`.slice(0, 3_000),
    );
  }
  return result;
}

async function runCliRaw(database, args, overrides = {}) {
  return run("dotnet", [ADMIN_DLL, ...args], {
    env: adminEnv(database, overrides),
  });
}

async function runCliOk(database, args, overrides = {}) {
  const result = await runCliRaw(database, args, overrides);
  if (result.timedOut || result.code !== 0) {
    throw new Error(
      `Admin ${args.join(" ")} failed (${result.timedOut ? "timeout" : result.code}):\n`
        + `${result.stderr || result.stdout}`.slice(0, 2_000),
    );
  }
  return result;
}

async function runCliJson(database, args, overrides = {}) {
  const result = await runCliOk(database, args, overrides);
  try {
    return JSON.parse(result.stdout);
  } catch (error) {
    throw new Error(`Admin ${args.join(" ")} did not return JSON: ${error.message}\n${result.stdout}`);
  }
}

async function psql(sql, database, capture = true) {
  const args = [
    "-h", "127.0.0.1",
    "-p", String(cluster.port),
    "-U", cluster.superuser,
    "-d", database,
    "-v", "ON_ERROR_STOP=1",
    "-X",
    "-q",
  ];
  if (capture) {
    args.push("-t", "-A");
  }
  args.push("-c", sql);
  const result = await run(
    cluster.pgBin.psql,
    args,
    { env: sanitizedEnv({ PGPASSWORD: cluster.password }) },
  );
  if (result.code !== 0) {
    throw new Error(`psql failed on ${database}:\n${result.stderr}`);
  }
  return result.stdout.trim();
}

function parseJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

function ownerTenant(owner) {
  const hash = createHash("sha256").update(`sereinwhile-tenant:${owner}`, "utf8").digest();
  const g1 = Buffer.from(hash.subarray(0, 4)).reverse().toString("hex");
  const g2 = Buffer.from(hash.subarray(4, 6)).reverse().toString("hex");
  const g3 = Buffer.from(hash.subarray(6, 8)).reverse().toString("hex");
  const g4 = hash.subarray(8, 10).toString("hex");
  const g5 = hash.subarray(10, 16).toString("hex");
  return `${g1}-${g2}-${g3}-${g4}-${g5}`;
}

function startHost(database, port, env) {
  const child = spawn("dotnet", [HOST_DLL], {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  });
  children.add(child);
  const state = { stdout: "", stderr: "" };
  child.stdout.on("data", (chunk) => {
    state.stdout += chunk;
  });
  child.stderr.on("data", (chunk) => {
    state.stderr += chunk;
  });
  child.once("close", () => {
    children.delete(child);
  });
  return {
    child,
    state,
    output: () => state.stdout + state.stderr,
    baseUrl: `http://127.0.0.1:${port}/`,
  };
}

async function stopHost(host) {
  if (!host || host.child.exitCode !== null) {
    return;
  }
  host.child.kill();
  await new Promise((resolveWait) => {
    const timer = setTimeout(() => {
      try {
        host.child.kill("SIGKILL");
      } catch {
        // Already gone.
      }
      resolveWait();
    }, 5_000);
    host.child.once("close", () => {
      clearTimeout(timer);
      resolveWait();
    });
  });
}

async function waitForHealth(host, timeoutMs = 90_000) {
  const deadline = Date.now() + timeoutMs;
  let last = "no response";
  while (Date.now() < deadline) {
    if (host.child.exitCode !== null) {
      throw new Error(
        `Host exited before becoming healthy (exit ${host.child.exitCode}).\n${host.output().slice(-2_000)}`,
      );
    }
    try {
      const response = await fetch(`${host.baseUrl}api/health`, {
        redirect: "error",
        signal: AbortSignal.timeout(3_000),
      });
      if (response.ok) {
        return;
      }
      last = `HTTP ${response.status}`;
    } catch (error) {
      last = error instanceof Error ? error.message : String(error);
    }
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error(`Host did not become healthy: ${last}`);
}

async function phaseMigrations() {
  const database = DATABASES.migrate;
  await runCliOk(database, ["list"]);
  const applied = await psql(
    "SELECT string_agg(version || ':' || name, ',' ORDER BY version) FROM sereinwhile.schema_migration",
    database,
  );
  assert(applied === EXPECTED_MIGRATIONS, `unexpected tracked migration rows: ${applied}`);
  const checksumCount = await psql(
    "SELECT count(*) FROM sereinwhile.schema_migration WHERE checksum ~ '^[0-9a-f]{64}$'",
    database,
  );
  assert(checksumCount === "18", "all tracked migrations record a 64-hex checksum");

  const agentId = randomUUID();
  const memoryId = randomUUID();
  const outboxEvent = randomUUID();
  const inboxMessage = randomUUID();
  const tenant = ownerTenant(OWNER);
  await psql(
    `
    INSERT INTO sereinwhile.tenant (tenant_id, name)
    VALUES ('${tenant}', 'migration-tenant');
    INSERT INTO sereinwhile.agent_instance
      (owner_user_id, agent_id, name, status, version, policy_version,
       model_provider, model_id, secret_key_name, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', 'Migration Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'MIGRATION_KEY', now(), now());
    INSERT INTO sereinwhile.owner_credential
      (owner_user_id, credential_hash, created_at, updated_at)
    VALUES ('${OWNER}', 'pbkdf2-sha256$1$fixture$fixture', now(), now());
    INSERT INTO sereinwhile.memory_fact
      (owner_user_id, agent_id, memory_id, subject, predicate, value,
       valid_from, valid_until, source_id, source_kind, source_reference,
       source_observed_at, source_confidence, status, excluded_until,
       version, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', '${memoryId}', 'user.timezone', 'is', 'UTC',
       now() - interval '1 hour', NULL, 'sw0056', 'fixture', 'migration-1',
       now(), 0.9, 'Active', NULL, 1, now(), now());
    INSERT INTO sereinwhile.outbox
      (tenant_id, event_id, event_type, payload, occurred_at, processed, processed_at)
    VALUES
      ('${tenant}', '${outboxEvent}', 'sw0056.migration', '{}'::jsonb, now(), false, NULL);
    INSERT INTO sereinwhile.inbox_item
      (owner_user_id, agent_id, message_id, dedupe_key, kind, created_at,
       status, reason, updated_at, message_json, receipt_json)
    VALUES
      ('${OWNER}', '${agentId}', '${inboxMessage}', 'sw0056-dedupe', 'Discovery',
       now(), 'Delivered', NULL, now(), '{}'::jsonb, NULL);
    `,
    database,
  );

  // Simulate a pre-migration volume: all old startup SQL already created its
  // tables (with data), but schema_migration did not exist and optional scheduler
  // tables were never applied.
  await psql(
    "DROP TABLE sereinwhile.schema_migration; "
    + "DROP TABLE sereinwhile.scheduler_checkpoint; "
    + "DROP TABLE sereinwhile.scheduler_wake; "
    + "DROP TABLE sereinwhile.scheduler_agent;",
    database,
  );
  const snapshotSql =
    "SELECT (SELECT count(*) FROM sereinwhile.agent_instance) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.owner_credential) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.memory_fact) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.outbox) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.inbox_item)";
  const beforeHost = await psql(snapshotSql, database);

  const port = await pickFreePort();
  const host = startHost(
    database,
    port,
    hostEnv(database, port, { SEREINWHILE_DEV_NO_AUTH: "1" }),
  );
  try {
    await waitForHealth(host);
  } finally {
    await stopHost(host);
  }

  const afterHost = await psql(snapshotSql, database);
  assert(afterHost === beforeHost, `existing data changed during migration adoption: ${beforeHost} -> ${afterHost}`);
  const hostApplied = await psql(
    "SELECT string_agg(version || ':' || name, ',' ORDER BY version) FROM sereinwhile.schema_migration",
    database,
  );
  assert(hostApplied === EXPECTED_MIGRATIONS, "Host startup records the tracked migration chain");
  const schedulerPresent = await psql(
    "SELECT (to_regclass('sereinwhile.scheduler_agent') IS NOT NULL)::text || ':' || "
    + "(to_regclass('sereinwhile.scheduler_wake') IS NOT NULL)::text || ':' || "
    + "(to_regclass('sereinwhile.scheduler_checkpoint') IS NOT NULL)::text",
    database,
  );
  assert(schedulerPresent === "true:true:true", "Host migration folds the scheduler schema");
  const tenantRows = await psql(
    `SELECT count(*) FROM sereinwhile.tenant WHERE tenant_id = '${tenant}'`,
    database,
  );
  assert(tenantRows === "1", "the deterministic owner tenant is preserved across adoption");

  const appliedAtBefore = await psql(
    "SELECT string_agg(version || ':' || applied_at::text, ',' ORDER BY version) FROM sereinwhile.schema_migration",
    database,
  );
  await runCliOk(database, ["list"]);
  const appliedAtAfter = await psql(
    "SELECT string_agg(version || ':' || applied_at::text, ',' ORDER BY version) FROM sereinwhile.schema_migration",
    database,
  );
  assert(appliedAtAfter === appliedAtBefore, "repeated migration runs keep existing applied_at rows");
  assert((await psql(snapshotSql, database)) === beforeHost, "repeated migration runs preserve data");
  pass("tracked migrations adopt a populated pre-migration volume, fold scheduler and stay idempotent");

  await runCliOk(DATABASES.admin, ["init", "--check"]);
  const adminCount = await psql("SELECT count(*) FROM sereinwhile.schema_migration", DATABASES.admin);
  const ownerTables = await psql(
    "SELECT (to_regclass('sereinwhile.owner_credential') IS NOT NULL)::text || ':' || "
    + "(to_regclass('sereinwhile.owner_session') IS NOT NULL)::text",
    DATABASES.admin,
  );
  assert(adminCount === "18" && ownerTables === "true:true",
    "Admin init applies the tracked Host schema catalog including owner auth");
  pass("Admin init records all Host-required migrations including owner auth");

  const mismatch = DATABASES.mismatch;
  await runCliOk(mismatch, ["list"]);
  const originalChecksum = await psql(
    "SELECT checksum FROM sereinwhile.schema_migration WHERE version = 1",
    mismatch,
  );
  await psql(
    "UPDATE sereinwhile.schema_migration SET checksum = repeat('0', 64) WHERE version = 1",
    mismatch,
  );
  const badChecksum = await runCliRaw(mismatch, ["list"]);
  assert(badChecksum.code === 1 && /checksum/i.test(badChecksum.stderr + badChecksum.stdout),
    "a checksum mismatch fails closed");
  await psql(
    `UPDATE sereinwhile.schema_migration SET checksum = '${originalChecksum}' WHERE version = 1`,
    mismatch,
  );
  const savedRow = await psql(
    "SELECT name || '|' || checksum FROM sereinwhile.schema_migration WHERE version = 5",
    mismatch,
  );
  const [savedName, savedChecksum] = savedRow.split("|");
  await psql("DELETE FROM sereinwhile.schema_migration WHERE version = 5", mismatch);
  const orderGap = await runCliRaw(mismatch, ["list"]);
  assert(orderGap.code === 1 && /missing|out-of-order/i.test(orderGap.stderr + orderGap.stdout),
    "an out-of-order migration state fails closed");
  const remainingRows = await psql("SELECT count(*) FROM sereinwhile.schema_migration", mismatch);
  assert(remainingRows === "17", "a failed order check applies no new migrations");
  await psql(
    `INSERT INTO sereinwhile.schema_migration (version, name, checksum, applied_at)
     VALUES (5, '${savedName}', '${savedChecksum}', now())
     ON CONFLICT (version) DO NOTHING`,
    mismatch,
  );
  await runCliOk(mismatch, ["list"]);
  pass("migration checksum and order mismatches fail closed");
}

async function phaseRetention() {
  const database = DATABASES.retention;
  await runCliOk(database, ["list"]);
  const agentId = randomUUID();
  const otherAgentId = randomUUID();
  const tenant = ownerTenant(OWNER);
  const otherTenant = ownerTenant(OTHER_OWNER);
  const oldEvents = [randomUUID(), randomUUID(), randomUUID()];
  const newEvent = randomUUID();
  const pendingEvent = randomUUID();
  const otherEvent = randomUUID();
  const topicActive = randomUUID();
  const topicExpiredOptOut = randomUUID();
  const topicExpiredOptIn = randomUUID();
  const discoveryKeepActive = randomUUID();
  const discoveryDrop = randomUUID();
  const discoveryKeepExpiredOptIn = randomUUID();
  const conversationId = randomUUID();
  const completedTurnId = randomUUID();

  const outboxValue = (eventId, tenantId, processed, age) =>
    `('${tenantId}', '${eventId}', 'sw0056.retention', '{}'::jsonb, `
    + `now() - interval '${age} days', ${processed ? "true" : "false"}, `
    + `${processed ? `now() - interval '${age} days'` : "NULL"})`;
  const receiptValue = (eventId, tenantId) =>
    `('${tenantId}', '${eventId}', 'sw0056-consumer', now() - interval '60 days')`;
  const effectValue = (eventId, tenantId, key) =>
    `('${tenantId}', '${eventId}', 'sw0056-consumer', '${key}', now() - interval '60 days')`;

  await psql(
    `
    INSERT INTO sereinwhile.tenant (tenant_id, name) VALUES
      ('${tenant}', 'retention-owner-tenant'),
      ('${otherTenant}', 'retention-other-tenant');
    INSERT INTO sereinwhile.agent_instance
      (owner_user_id, agent_id, name, status, version, policy_version,
       model_provider, model_id, secret_key_name, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', 'Retention Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'RETENTION_KEY', now(), now()),
      ('${OTHER_OWNER}', '${otherAgentId}', 'Other Retention Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'RETENTION_KEY', now(), now());
    INSERT INTO sereinwhile.conversation
      (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
    VALUES ('${OWNER}', '${agentId}', '${conversationId}', 'Retention domain', now(), now());
    INSERT INTO sereinwhile.chat_message
      (owner_user_id, agent_id, conversation_id, message_id, role, content, created_at)
    VALUES ('${OWNER}', '${agentId}', '${conversationId}', '${randomUUID()}',
            'Assistant', 'domain answer', now() - interval '90 days');
    INSERT INTO sereinwhile.chat_turn
      (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
       user_message_id, assistant_message_id, status, error, reservation_id,
       reservation_retained, input_tokens, output_tokens, actual_units,
       created_at, updated_at)
    VALUES
      ('${completedTurnId}', '${OWNER}', '${agentId}', '${conversationId}',
       'retention-turn', '${randomUUID()}', '${randomUUID()}', 'Completed', 'None',
       NULL, false, 1, 1, 1, now() - interval '90 days', now() - interval '90 days');
    INSERT INTO sereinwhile.memory_fact
      (owner_user_id, agent_id, memory_id, subject, predicate, value,
       valid_from, valid_until, source_id, source_kind, source_reference,
       source_observed_at, source_confidence, status, excluded_until,
       version, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'user.tz', 'is', 'UTC',
       now() - interval '90 days', NULL, 'sw0056', 'fixture', 'retention',
       now() - interval '90 days', 0.9, 'Active', NULL, 1,
       now() - interval '90 days', now() - interval '90 days');
    INSERT INTO sereinwhile.profile_fact
      (owner_user_id, agent_id, fact_key, value, source, updated_at, version)
    VALUES ('${OWNER}', '${agentId}', 'style', 'concise', 'sw0056',
            now() - interval '90 days', 1);
    INSERT INTO sereinwhile.world_claim
      (owner_user_id, agent_id, project_id, claim_id, subject, predicate, value,
       valid_from, valid_until, source_kind, source_reference, source_hash,
       source_observed_at, status, version, created_at)
    VALUES
      ('${OWNER}', '${agentId}', 'project-retention', '${randomUUID()}',
       'repo', 'language', 'dotnet', now() - interval '90 days', NULL,
       'fixture', 'retention', '${"a".repeat(64)}', now() - interval '90 days',
       'Active', 1, now() - interval '90 days');
    INSERT INTO sereinwhile.task
      (task_id, owner_user_id, agent_id, title, deadline, max_checkpoints,
       state, next_step_index, updated_at, version)
    VALUES
      ('${randomUUID()}', '${OWNER}', '${agentId}', 'Retention task',
       now() + interval '1 day', 8, 'Created', 0, now() - interval '90 days', 1);
    INSERT INTO sereinwhile.evolution_proposal
      (owner_user_id, agent_id, proposal_id, kind, title, rationale, source_hash,
       state, reviewer, updated_at, version)
    VALUES
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'Skill', 'Retention proposal',
       'Retention rationale', '${"b".repeat(64)}', 'Draft', NULL,
       now() - interval '90 days', 1);

    INSERT INTO sereinwhile.outbox
      (tenant_id, event_id, event_type, payload, occurred_at, processed, processed_at)
    VALUES
      ${outboxValue(oldEvents[0], tenant, true, 60)},
      ${outboxValue(oldEvents[1], tenant, true, 59)},
      ${outboxValue(oldEvents[2], tenant, true, 58)},
      ${outboxValue(newEvent, tenant, true, 1)},
      ${outboxValue(pendingEvent, tenant, false, 90)},
      ${outboxValue(otherEvent, otherTenant, true, 60)};
    INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id, received_at)
    VALUES
      ${receiptValue(oldEvents[0], tenant)},
      ${receiptValue(oldEvents[1], tenant)},
      ${receiptValue(oldEvents[2], tenant)},
      ${receiptValue(newEvent, tenant)},
      ${receiptValue(otherEvent, otherTenant)};
    INSERT INTO sereinwhile.projection_effect
      (tenant_id, event_id, consumer_id, effect_key, applied_at)
    VALUES
      ${effectValue(oldEvents[0], tenant, "old-0")},
      ${effectValue(oldEvents[1], tenant, "old-1")},
      ${effectValue(oldEvents[2], tenant, "old-2")},
      ${effectValue(newEvent, tenant, "new")},
      ${effectValue(otherEvent, otherTenant, "other")};

    INSERT INTO sereinwhile.cognitive_state
      (owner_user_id, agent_id, version, focus, pending_reflections, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', 1, 'focus', 0, now()),
      ('${OTHER_OWNER}', '${otherAgentId}', 1, NULL, 0, now());
    INSERT INTO sereinwhile.cognitive_event
      (owner_user_id, agent_id, event_id, kind, summary, occurred_at, recorded_at)
    VALUES
      ('${OWNER}', '${agentId}', 'old-1', 'ReflectionDue', 'old', now() - interval '60 days', now() - interval '60 days'),
      ('${OWNER}', '${agentId}', 'old-2', 'ReflectionDue', 'old', now() - interval '50 days', now() - interval '50 days'),
      ('${OWNER}', '${agentId}', 'new-1', 'ReflectionDue', 'new', now() - interval '1 day', now() - interval '1 day'),
      ('${OTHER_OWNER}', '${otherAgentId}', 'other-old', 'ReflectionDue', 'old', now() - interval '60 days', now() - interval '60 days');

    INSERT INTO sereinwhile.inbox_item
      (owner_user_id, agent_id, message_id, dedupe_key, kind, created_at,
       status, reason, updated_at, message_json, receipt_json)
    VALUES
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'old-read-1', 'Discovery', now() - interval '60 days', 'Read', NULL, now() - interval '60 days', '{}'::jsonb, NULL),
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'old-read-2', 'Discovery', now() - interval '59 days', 'Read', NULL, now() - interval '59 days', '{}'::jsonb, NULL),
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'old-delivered', 'Discovery', now() - interval '60 days', 'Delivered', NULL, now() - interval '60 days', '{}'::jsonb, NULL),
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'old-queued', 'Discovery', now() - interval '60 days', 'Queued', NULL, now() - interval '60 days', '{}'::jsonb, NULL),
      ('${OWNER}', '${agentId}', '${randomUUID()}', 'new-read', 'Discovery', now() - interval '1 day', 'Read', NULL, now() - interval '1 day', '{}'::jsonb, NULL),
      ('${OTHER_OWNER}', '${otherAgentId}', '${randomUUID()}', 'other-read', 'Discovery', now() - interval '60 days', 'Read', NULL, now() - interval '60 days', '{}'::jsonb, NULL);

    INSERT INTO sereinwhile.radar_topic
      (owner_user_id, agent_id, topic_id, question, allowed_source_classes,
       max_sources, max_discoveries, deadline, min_confidence, opted_in,
       expires_at, last_explored_at, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', '${topicActive}', 'Active topic', '["web-feed"]'::jsonb,
       3, 5, now() + interval '1 day', 0.5, true, NULL, NULL,
       now() - interval '60 days', now() - interval '60 days'),
      ('${OWNER}', '${agentId}', '${topicExpiredOptOut}', 'Expired opted-out topic', '["web-feed"]'::jsonb,
       3, 5, now() - interval '61 days', 0.5, false, now() - interval '60 days', NULL,
       now() - interval '60 days', now() - interval '60 days'),
      ('${OWNER}', '${agentId}', '${topicExpiredOptIn}', 'Expired opted-in topic', '["web-feed"]'::jsonb,
       3, 5, now() - interval '61 days', 0.5, true, now() - interval '60 days', NULL,
       now() - interval '60 days', now() - interval '60 days');
    INSERT INTO sereinwhile.radar_discovery
      (owner_user_id, agent_id, topic_id, discovery_id, url, title, content_hash,
       published_at, observed_at, confidence, source_class)
    VALUES
      ('${OWNER}', '${agentId}', '${topicActive}', '${discoveryKeepActive}', 'https://example.com/active',
       'Active discovery', '${"c".repeat(64)}', now() - interval '60 days', now() - interval '60 days', 0.8, 'web-feed'),
      ('${OWNER}', '${agentId}', '${topicExpiredOptOut}', '${discoveryDrop}', 'https://example.com/drop',
       'Dropped discovery', '${"d".repeat(64)}', now() - interval '59 days', now() - interval '59 days', 0.8, 'web-feed'),
      ('${OWNER}', '${agentId}', '${topicExpiredOptIn}', '${discoveryKeepExpiredOptIn}', 'https://example.com/kept',
       'Kept discovery', '${"e".repeat(64)}', now() - interval '58 days', now() - interval '58 days', 0.8, 'web-feed');
    `,
    database,
  );

  const domainSql =
    "SELECT (SELECT count(*) FROM sereinwhile.agent_instance) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.conversation) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.chat_message) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.chat_turn) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.memory_fact) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.profile_fact) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.world_claim) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.task) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.evolution_proposal)";
  const domainBefore = await psql(domainSql, database);
  const countsSql =
    "SELECT (SELECT count(*) FROM sereinwhile.outbox) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.consumer_receipt) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.projection_effect) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.cognitive_event) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.inbox_item) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.radar_discovery) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.radar_topic)";
  const countsBefore = await psql(countsSql, database);

  const dryRun = await runCliJson(database, ["retention"]);
  assert(dryRun.dryRun === true && dryRun.applied === false && dryRun.totalDeletedRows === 0,
    "retention defaults to dry-run with zero deletions");
  const table = (report, name) => report.tables.find((entry) => entry.table === name);
  assert(table(dryRun, "outbox").eligible === 3, "dry-run counts owner processed outbox rows only");
  assert(table(dryRun, "cognitive_event").eligible === 2, "dry-run counts old owner cognitive events");
  assert(table(dryRun, "inbox_item").eligible === 2, "dry-run counts old owner Read inbox items");
  assert(table(dryRun, "radar_discovery").eligible === 1, "dry-run counts old inactive Radar discoveries");
  assert(table(dryRun, "radar_topic").eligible === 1, "dry-run counts expired opted-out Radar topics");
  assert((await psql(countsSql, database)) === countsBefore, "retention dry-run mutates no rows");
  pass("retention dry-run reports exact eligible counts without deleting");

  const bounded = await runCliJson(database, [
    "retention", "--apply", "--days", "30", "--batch-size", "2", "--max-batches", "1",
  ]);
  assert(bounded.dryRun === false && bounded.applied === true, "retention --apply reports applied mode");
  assert(table(bounded, "outbox").deleted === 2 && table(bounded, "outbox").remaining === 1,
    "outbox retention deletes one bounded batch");
  assert(table(bounded, "outbox").truncated === true, "outbox retention reports truncation");
  assert(table(bounded, "outbox").dependents.projection_effect === 2
    && table(bounded, "outbox").dependents.consumer_receipt === 2,
  "the bounded outbox batch removes only its own effects and receipts");
  const outboxAfterBounded = await psql(
    `SELECT string_agg(event_id::text, ',' ORDER BY event_id)
     FROM sereinwhile.outbox WHERE tenant_id = '${tenant}' AND processed = true`,
    database,
  );
  assert(!outboxAfterBounded.includes(oldEvents[0]) && !outboxAfterBounded.includes(oldEvents[1]),
    "the first bounded batch removed the two oldest processed outbox rows");
  assert(outboxAfterBounded.includes(oldEvents[2]), "the third eligible outbox row waits for the next run");
  assert(table(bounded, "radar_discovery").deleted === 1 && table(bounded, "radar_topic").deleted === 1,
    "stale Radar discovery and its expired opted-out topic are removed in the bounded run");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.outbox WHERE event_id = '${pendingEvent}'`,
    database,
  )) === "1", "unprocessed outbox is never deleted");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.outbox WHERE event_id = '${otherEvent}'`,
    database,
  )) === "1", "another tenant's outbox rows are not deleted");
  assert((await psql(domainSql, database)) === domainBefore,
    "retention leaves Agent/chat/memory/profile/world/task/evolution rows untouched");
  pass("retention --apply deletes bounded batches and preserves domain rows and other owner/tenant data");

  const full = await runCliJson(database, [
    "retention", "--apply", "--days", "30", "--batch-size", "2", "--max-batches", "20",
  ]);
  assert(full.totalDeletedRows > 0, "the follow-up retention run removes the remaining eligible rows");
  assert(table(full, "outbox").deleted === 1 && table(full, "outbox").remaining === 0,
    "outbox retention finishes the remaining batch");
  assert(table(full, "outbox").dependents.projection_effect === 1
    && table(full, "outbox").dependents.consumer_receipt === 1,
  "outbox retention removes its projection effects and receipts first");
  assert(table(full, "radar_discovery").remaining === 0 && table(full, "radar_topic").remaining === 0,
    "no stale Radar rows remain after retention");
  assert(table(full, "cognitive_event").remaining === 0 && table(full, "inbox_item").remaining === 0,
    "old cognitive events and Read inbox items are cleaned");
  assert((await psql(domainSql, database)) === domainBefore,
    "full retention still leaves all domain rows untouched");
  const keptOutbox = await psql(
    `SELECT event_id FROM sereinwhile.outbox WHERE tenant_id = '${tenant}' ORDER BY event_id`,
    database,
  );
  assert(!keptOutbox.includes(oldEvents[2]) && keptOutbox.includes(newEvent)
    && keptOutbox.includes(pendingEvent)
    && (await psql(
      `SELECT count(*) FROM sereinwhile.outbox WHERE event_id = '${otherEvent}'`,
      database,
    )) === "1",
  "old processed rows are deleted while new processed, unprocessed and other-tenant rows remain");
  const keptChildren = await psql(
    `SELECT (SELECT count(*) FROM sereinwhile.projection_effect WHERE event_id = '${newEvent}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.consumer_receipt WHERE event_id = '${newEvent}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.projection_effect WHERE event_id = '${otherEvent}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.consumer_receipt WHERE event_id = '${otherEvent}')`,
    database,
  );
  assert(keptChildren === "1:1:1:1", "retained outbox rows keep their projection rows");
  const orphanChildren = await psql(
    "SELECT (SELECT count(*) FROM sereinwhile.projection_effect pe "
    + "LEFT JOIN sereinwhile.outbox o ON o.tenant_id = pe.tenant_id AND o.event_id = pe.event_id "
    + "WHERE o.event_id IS NULL) || ':' || "
    + "(SELECT count(*) FROM sereinwhile.consumer_receipt cr "
    + "LEFT JOIN sereinwhile.outbox o ON o.tenant_id = cr.tenant_id AND o.event_id = cr.event_id "
    + "WHERE o.event_id IS NULL)",
    database,
  );
  assert(orphanChildren === "0:0", "retention keeps outbox child foreign keys intact");
  const keptTables = await psql(
    `SELECT (SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OTHER_OWNER}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.inbox_item WHERE owner_user_id = '${OWNER}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.inbox_item WHERE owner_user_id = '${OTHER_OWNER}') || ':' || `
    + `(SELECT count(*) FROM sereinwhile.radar_discovery) || ':' || `
    + `(SELECT count(*) FROM sereinwhile.radar_topic)`,
    database,
  );
  assert(keptTables === "1:1:3:1:2:2", `unexpected retained rows: ${keptTables}`);
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.radar_discovery WHERE discovery_id = '${discoveryDrop}'`,
    database,
  )) === "0", "the expired opted-out discovery is gone");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.radar_discovery WHERE discovery_id IN ('${discoveryKeepActive}', '${discoveryKeepExpiredOptIn}')`,
    database,
  )) === "2", "active and opted-in Radar discoveries are preserved");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.radar_topic WHERE topic_id IN ('${topicActive}', '${topicExpiredOptIn}')`,
    database,
  )) === "2", "active and opted-in Radar topics are preserved");

  const repeat = await runCliJson(database, [
    "retention", "--apply", "--days", "30", "--batch-size", "2", "--max-batches", "20",
  ]);
  assert(repeat.totalDeletedRows === 0 && repeat.tables.every((entry) => entry.deleted === 0),
    "retention --apply is idempotent on the same cutoff");
  pass("retention is idempotent, batch-bounded, owner-scoped and preserves FK/unprocessed/domain rows");

  const badDays = await runCliRaw(database, ["retention", "--days", "0"]);
  assert(badDays.code === 2 && /--days/.test(badDays.stderr), "--days is validated");
  const badBatch = await runCliRaw(database, ["retention"], {
    SEREINWHILE_RETENTION_BATCH_SIZE: "0",
  });
  assert(badBatch.code === 2 && /SEREINWHILE_RETENTION_BATCH_SIZE|--batch-size/.test(badBatch.stderr),
    "SEREINWHILE_RETENTION_BATCH_SIZE is validated");
  const badApply = await runCliRaw(database, ["retention", "--apply=true"]);
  assert(badApply.code === 2 && /--apply/.test(badApply.stderr), "--apply is a flag without a value");
  pass("retention option and environment validation fail closed");
}

async function phaseReconcile() {
  const database = DATABASES.reconcile;
  await runCliOk(database, ["list"]);
  const agentId = randomUUID();
  const otherAgentId = randomUUID();
  const conversationIds = {
    orphan: null,
    stale: randomUUID(),
    recent: randomUUID(),
    draft: randomUUID(),
    active: randomUUID(),
    failed: randomUUID(),
    completedMatch: randomUUID(),
    completedMismatch: randomUUID(),
    failedDraft: randomUUID(),
    other: randomUUID(),
  };
  const turns = {
    stale: randomUUID(),
    recent: randomUUID(),
    draft: randomUUID(),
    active: randomUUID(),
    failed: randomUUID(),
    completedMatch: randomUUID(),
    completedMismatch: randomUUID(),
    failedDraft: randomUUID(),
    other: randomUUID(),
  };
  const messageMatch = randomUUID();
  const messageSaved = randomUUID();
  const messageOther = randomUUID();
  const reservations = {
    orphan: "sw0056-r-orphan",
    stale: "sw0056-r-stale",
    recent: "sw0056-r-recent",
    draft: "sw0056-r-draft",
    active: "sw0056-r-active",
    failed: "sw0056-r-failed",
    completedMatch: "sw0056-r-completed-match",
    completedMismatch: "sw0056-r-completed-mismatch",
    failedDraft: "sw0056-r-failed-draft",
    otherOrphan: "sw0056-r-other-orphan",
    otherPending: "sw0056-r-other-pending",
  };

  const reservationSql = (id, owner, agent, state, key) => {
    const settled = state === "Settled";
    return `('${id}', '${owner}', '${agent}', 'UserInteraction', 'ticket', 'grant', `
      + `'request', 'model.completion', 'invoke', 'user-interaction', 'scope', 'local', `
      + `NULL, 'PreApproved', 1, 10, ${settled ? "5" : "NULL"}, '${state}', false, `
      + `NULL, NULL, now() - interval '90 days', now() - interval '10 days', `
      + `${settled ? "now() - interval '2 hours'" : "NULL"}, '${key}', NULL, NULL)`;
  };
  const turnSql = (id, owner, agent, conversation, turnId, status, error, reservationId, retained, updatedAge, assistantId = null) => {
    const completed = status === "Completed";
    return `('${turnId}', '${owner}', '${agent}', '${conversation}', '${id}-key', `
      + `'${randomUUID()}', ${assistantId ? `'${assistantId}'` : "NULL"}, '${status}', '${error}', `
      + `${reservationId ? `'${reservationId}'` : "NULL"}, ${retained ? "true" : "false"}, `
      + `${completed ? "2, 2, 5" : "NULL, NULL, NULL"}, now() - interval '90 days', `
      + `now() - interval '${updatedAge}')`;
  };

  await psql(
    `
    INSERT INTO sereinwhile.agent_instance
      (owner_user_id, agent_id, name, status, version, policy_version,
       model_provider, model_id, secret_key_name, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', 'Reconcile Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'RECONCILE_KEY', now(), now()),
      ('${OTHER_OWNER}', '${otherAgentId}', 'Other Reconcile Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'RECONCILE_KEY', now(), now());
    INSERT INTO sereinwhile.agent_budget_allocation
      (owner_user_id, agent_id, category, limit_units)
    VALUES
      ('${OWNER}', '${agentId}', 'UserInteraction', 1000),
      ('${OTHER_OWNER}', '${otherAgentId}', 'UserInteraction', 1000);
    INSERT INTO sereinwhile.budget_partition
      (owner_user_id, agent_id, category, limit_units, settled_actual_units, reserved_units, version)
    VALUES
      ('${OWNER}', '${agentId}', 'UserInteraction', 1000, 0, 0, 1),
      ('${OTHER_OWNER}', '${otherAgentId}', 'UserInteraction', 1000, 0, 0, 1);
    INSERT INTO sereinwhile.budget_reservation
      (reservation_id, owner_user_id, agent_id, category, authorization_ticket_id,
       grant_id, request_id, capability, operation, purpose, scope_kind, scope_id,
       scope_path, approval_mode, policy_version, reserved_units, actual_units,
       state, execution_started, execution_started_at, permit_id, created_at,
       expires_at, settled_at, idempotency_key, input_price_units_per_million_tokens,
       output_price_units_per_million_tokens)
    VALUES
      ${reservationSql(reservations.orphan, OWNER, agentId, "Settled", "orphan")},
      ${reservationSql(reservations.stale, OWNER, agentId, "Settled", "stale")},
      ${reservationSql(reservations.recent, OWNER, agentId, "Settled", "recent")},
      ${reservationSql(reservations.draft, OWNER, agentId, "Settled", "draft")},
      ${reservationSql(reservations.active, OWNER, agentId, "Active", "active")},
      ${reservationSql(reservations.failed, OWNER, agentId, "Settled", "failed")},
      ${reservationSql(reservations.completedMatch, OWNER, agentId, "Settled", "completed-match")},
      ${reservationSql(reservations.completedMismatch, OWNER, agentId, "Settled", "completed-mismatch")},
      ${reservationSql(reservations.failedDraft, OWNER, agentId, "Settled", "failed-draft")},
      ${reservationSql(reservations.otherOrphan, OTHER_OWNER, otherAgentId, "Settled", "other-orphan")},
      ${reservationSql(reservations.otherPending, OTHER_OWNER, otherAgentId, "Settled", "other-pending")};
    INSERT INTO sereinwhile.conversation
      (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', '${conversationIds.stale}', 'Stale pending', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.recent}', 'Recent pending', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.draft}', 'Pending draft', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.active}', 'Pending active', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.failed}', 'Failed turn', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.completedMatch}', 'Completed match', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.completedMismatch}', 'Completed mismatch', now(), now()),
      ('${OWNER}', '${agentId}', '${conversationIds.failedDraft}', 'Failed draft', now(), now()),
      ('${OTHER_OWNER}', '${otherAgentId}', '${conversationIds.other}', 'Other pending', now(), now());
    INSERT INTO sereinwhile.chat_message
      (owner_user_id, agent_id, conversation_id, message_id, role, content, created_at)
    VALUES
      ('${OWNER}', '${agentId}', '${conversationIds.completedMatch}', '${messageMatch}',
       'Assistant', 'saved matching answer', now()),
      ('${OWNER}', '${agentId}', '${conversationIds.completedMismatch}', '${messageSaved}',
       'Assistant', 'saved mismatch answer', now());
    INSERT INTO sereinwhile.chat_turn
      (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
       user_message_id, assistant_message_id, status, error, reservation_id,
       reservation_retained, input_tokens, output_tokens, actual_units,
       created_at, updated_at)
    VALUES
      ${turnSql("stale", OWNER, agentId, conversationIds.stale, turns.stale, "Pending", "None", reservations.stale, false, "2 hours")},
      ${turnSql("recent", OWNER, agentId, conversationIds.recent, turns.recent, "Pending", "None", reservations.recent, false, "1 minute")},
      ${turnSql("draft", OWNER, agentId, conversationIds.draft, turns.draft, "Pending", "None", reservations.draft, false, "2 hours")},
      ${turnSql("active", OWNER, agentId, conversationIds.active, turns.active, "Pending", "None", reservations.active, true, "2 hours")},
      ${turnSql("failed", OWNER, agentId, conversationIds.failed, turns.failed, "Failed", "Interrupted", reservations.failed, true, "2 hours")},
      ${turnSql("completed-match", OWNER, agentId, conversationIds.completedMatch, turns.completedMatch, "Completed", "None", reservations.completedMatch, false, "2 hours", messageMatch)},
      ${turnSql("completed-mismatch", OWNER, agentId, conversationIds.completedMismatch, turns.completedMismatch, "Completed", "None", reservations.completedMismatch, false, "2 hours", messageSaved)},
      ${turnSql("failed-draft", OWNER, agentId, conversationIds.failedDraft, turns.failedDraft, "Failed", "Interrupted", reservations.failedDraft, false, "2 hours")},
      ${turnSql("other", OTHER_OWNER, otherAgentId, conversationIds.other, turns.other, "Pending", "None", reservations.otherPending, false, "2 hours")};
    INSERT INTO sereinwhile.chat_completion_draft
      (turn_id, owner_user_id, agent_id, conversation_id, assistant_message_id,
       reservation_id, content, sources_json, input_tokens, output_tokens,
       actual_units, created_at, recovered_at)
    VALUES
      ('${turns.draft}', '${OWNER}', '${agentId}', '${conversationIds.draft}', '${randomUUID()}',
       '${reservations.draft}', 'staged answer', '[]', 1, 1, 2, now() - interval '2 hours', NULL),
      ('${turns.completedMatch}', '${OWNER}', '${agentId}', '${conversationIds.completedMatch}', '${messageMatch}',
       '${reservations.completedMatch}', 'redundant answer', '[]', 1, 1, 2, now() - interval '2 hours', NULL),
      ('${turns.completedMismatch}', '${OWNER}', '${agentId}', '${conversationIds.completedMismatch}', '${randomUUID()}',
       '${reservations.completedMismatch}', 'conflicting answer', '[]', 1, 1, 2, now() - interval '2 hours', NULL),
      ('${turns.failedDraft}', '${OWNER}', '${agentId}', '${conversationIds.failedDraft}', '${randomUUID()}',
       '${reservations.failedDraft}', 'failed answer', '[]', 1, 1, 2, now() - interval '2 hours', NULL),
      ('${turns.other}', '${OTHER_OWNER}', '${otherAgentId}', '${conversationIds.other}', '${randomUUID()}',
       '${reservations.otherPending}', 'other answer', '[]', 1, 1, 2, now() - interval '2 hours', NULL);
    `,
    database,
  );

  const ledgerSql =
    "SELECT (SELECT string_agg(reservation_id || ':' || state || ':' || COALESCE(actual_units::text, '') || ':' || COALESCE(settled_at::text, ''), ',' ORDER BY reservation_id) FROM sereinwhile.budget_reservation) || '|' || "
    + "(SELECT string_agg(owner_user_id || ':' || agent_id || ':' || category || ':' || settled_actual_units || ':' || reserved_units || ':' || version, ',' ORDER BY owner_user_id, agent_id) FROM sereinwhile.budget_partition)";
  const stateSql =
    "SELECT (SELECT string_agg(turn_id || ':' || status || ':' || error || ':' || reservation_retained || ':' || COALESCE(assistant_message_id::text, '-'), ',' ORDER BY turn_id) FROM sereinwhile.chat_turn) || '|' || "
    + "(SELECT string_agg(turn_id || ':' || assistant_message_id, ',' ORDER BY turn_id) FROM sereinwhile.chat_completion_draft) || '|' || "
    + "(SELECT count(*) FROM sereinwhile.chat_message)";
  const ledgerBefore = await psql(ledgerSql, database);
  const stateBefore = await psql(stateSql, database);

  const dryRun = await runCliJson(database, ["reconcile"]);
  assert(dryRun.dryRun === true && dryRun.applied === false, "reconcile defaults to dry-run");
  assert(dryRun.draftTablePresent === true, "reconcile detects the completion draft table");
  assert(dryRun.ownerUserId === OWNER, "reconcile reports the configured owner");
  assert(dryRun.repairs.deletedCompletedTurnDrafts.length === 0
    && dryRun.repairs.finalizedPendingSettledTurns.length === 0,
  "dry-run repairs nothing");
  const settledIds = dryRun.settledReservationsWithoutCompletedChatTurn.map((row) => row.reservationId);
  for (const expected of [
    reservations.orphan,
    reservations.stale,
    reservations.recent,
    reservations.draft,
    reservations.failed,
    reservations.failedDraft,
  ]) {
    assert(settledIds.includes(expected), `settled orphan report is missing ${expected}`);
  }
  assert(!settledIds.includes(reservations.otherOrphan)
    && !settledIds.includes(reservations.completedMatch)
    && !settledIds.includes(reservations.active),
  "settled orphan report is owner-scoped and excludes completed or active rows");
  const turnsById = new Map(dryRun.unfinalizedTurns.map((row) => [row.turnId, row]));
  assert(turnsById.get(turns.stale)?.repairable === true
    && turnsById.get(turns.stale)?.repairKind === "mark_failed_interrupted"
    && turnsById.get(turns.stale)?.reservationState === "Settled",
  "the stale Pending turn with a Settled reservation is a safe repair candidate");
  assert(turnsById.get(turns.recent)?.repairable === false,
    "a recent Pending turn is not repaired");
  assert(turnsById.get(turns.draft)?.hasDraft === true
    && turnsById.get(turns.draft)?.repairable === false,
  "a Pending turn with a draft is left for Host recovery");
  assert(turnsById.get(turns.active)?.reservationRetained === true
    && turnsById.get(turns.active)?.reservationState === "Active"
    && turnsById.get(turns.active)?.repairable === false,
  "a Pending turn with an Active reservation stays retained and report-only");
  assert(turnsById.get(turns.failed)?.status === "Failed"
    && turnsById.get(turns.failed)?.reservationRetained === true
    && turnsById.get(turns.failed)?.repairable === false,
  "an interrupted Failed turn with a retained/Settled reservation is reported but not repaired");
  assert(!turnsById.has(turns.other), "unfinalized turns are owner-scoped");
  const draftsById = new Map(dryRun.completionDrafts.map((row) => [row.turnId, row]));
  assert(draftsById.get(turns.completedMatch)?.repairable === true
    && draftsById.get(turns.completedMatch)?.disposition === "redundant_completed_draft"
    && draftsById.get(turns.completedMatch)?.conflict === false,
  "a redundant draft for a matching Completed turn is a safe repair candidate");
  assert(draftsById.get(turns.completedMismatch)?.conflict === true
    && draftsById.get(turns.completedMismatch)?.conflictReason === "completed_assistant_mismatch"
    && draftsById.get(turns.completedMismatch)?.repairable === false,
  "a Completed turn draft with a mismatched assistant id is a conflict");
  assert(draftsById.get(turns.draft)?.disposition === "recoverable_pending"
    && draftsById.get(turns.draft)?.conflict === false,
  "a valid Pending draft is reported as recoverable by Host startup");
  assert(draftsById.get(turns.failedDraft)?.conflict === true
    && draftsById.get(turns.failedDraft)?.conflictReason === "terminal_turn_failed",
  "a draft for a Failed turn is a conflict");
  assert(!draftsById.has(turns.other), "completion drafts are owner-scoped");
  assert((await psql(ledgerSql, database)) === ledgerBefore
    && (await psql(stateSql, database)) === stateBefore,
  "reconcile dry-run mutates neither the ledger nor chat/draft rows");
  pass("reconcile dry-run reports owner-scoped Option A residuals and conflict drafts");

  const applied = await runCliJson(database, ["reconcile", "--apply"]);
  assert(applied.dryRun === false && applied.applied === true, "reconcile --apply reports applied mode");
  assert(applied.repairs.deletedCompletedTurnDrafts.length === 1
    && applied.repairs.deletedCompletedTurnDrafts[0] === turns.completedMatch,
  "apply deletes only the redundant Completed-turn draft");
  assert(applied.repairs.finalizedPendingSettledTurns.length === 1
    && applied.repairs.finalizedPendingSettledTurns[0] === turns.stale,
  "apply finalizes only the stale Pending turn with a Settled reservation");
  assert(applied.completionDrafts.length === 3,
    "the deleted owner draft is gone while the other owner's draft stays isolated");
  const postTurn = await psql(
    `SELECT status || ':' || error || ':' || reservation_retained || ':' || COALESCE(assistant_message_id::text, '-') || ':' || COALESCE(input_tokens::text, '-')
     FROM sereinwhile.chat_turn WHERE turn_id = '${turns.stale}'`,
    database,
  );
  assert(postTurn === "Failed:Interrupted:false:-:-", `stale turn was not safely finalized: ${postTurn}`);
  assert((await psql(
    `SELECT status FROM sereinwhile.chat_turn WHERE turn_id = '${turns.recent}'`,
    database,
  )) === "Pending", "a recent Pending turn stays Pending");
  assert((await psql(
    `SELECT status || ':' || reservation_retained FROM sereinwhile.chat_turn WHERE turn_id = '${turns.active}'`,
    database,
  )) === "Pending:true", "a Pending Active-reservation turn is untouched");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = '${turns.draft}'`,
    database,
  )) === "1", "a recoverable Pending draft is kept");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = '${turns.completedMatch}'`,
    database,
  )) === "0", "the redundant Completed-turn draft is removed");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = '${turns.completedMismatch}'`,
    database,
  )) === "1", "conflicting Completed-turn draft is retained");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = '${turns.failedDraft}'`,
    database,
  )) === "1", "Failed-turn draft is retained");
  assert((await psql(
    `SELECT status FROM sereinwhile.chat_turn WHERE turn_id = '${turns.other}'`,
    database,
  )) === "Pending", "another owner's Pending turn is untouched");
  assert((await psql(
    `SELECT count(*) FROM sereinwhile.chat_turn WHERE turn_id = '${turns.other}' AND reservation_retained = false`,
    database,
  )) === "1", "another owner's turn metadata is untouched");
  assert((await psql(ledgerSql, database)) === ledgerBefore,
    "reconcile --apply never mutates the budget ledger");
  pass("reconcile --apply performs only approved safe repairs and leaves the ledger untouched");

  const stateAfter = await psql(stateSql, database);
  const second = await runCliJson(database, ["reconcile", "--apply"]);
  assert(second.repairs.deletedCompletedTurnDrafts.length === 0
    && second.repairs.finalizedPendingSettledTurns.length === 0,
  "a second reconcile --apply is idempotent");
  assert((await psql(stateSql, database)) === stateAfter,
    "a second reconcile --apply mutates no rows");
  pass("reconcile --apply is idempotent");
}

async function phasePartialSchemas() {
  const database = DATABASES.partial;
  await runCliOk(database, ["list"]);
  const agentId = randomUUID();
  const conversationId = randomUUID();
  const turnId = randomUUID();
  const reservationId = "sw0056-partial-res";
  await psql(
    `
    INSERT INTO sereinwhile.agent_instance
      (owner_user_id, agent_id, name, status, version, policy_version,
       model_provider, model_id, secret_key_name, created_at, updated_at)
    VALUES
      ('${OWNER}', '${agentId}', 'Partial Agent', 'Available', 1, 1,
       'synthetic', 'fixture-model', 'PARTIAL_KEY', now(), now());
    INSERT INTO sereinwhile.agent_budget_allocation
      (owner_user_id, agent_id, category, limit_units)
    VALUES ('${OWNER}', '${agentId}', 'UserInteraction', 1000);
    INSERT INTO sereinwhile.budget_partition
      (owner_user_id, agent_id, category, limit_units, settled_actual_units, reserved_units, version)
    VALUES ('${OWNER}', '${agentId}', 'UserInteraction', 1000, 0, 0, 1);
    INSERT INTO sereinwhile.budget_reservation
      (reservation_id, owner_user_id, agent_id, category, authorization_ticket_id,
       grant_id, request_id, capability, operation, purpose, scope_kind, scope_id,
       scope_path, approval_mode, policy_version, reserved_units, actual_units,
       state, execution_started, execution_started_at, permit_id, created_at,
       expires_at, settled_at, idempotency_key, input_price_units_per_million_tokens,
       output_price_units_per_million_tokens)
    VALUES
      ('${reservationId}', '${OWNER}', '${agentId}', 'UserInteraction', 'ticket', 'grant',
       'request', 'model.completion', 'invoke', 'user-interaction', 'scope', 'local',
       NULL, 'PreApproved', 1, 10, 5, 'Settled', false, NULL, NULL,
       now() - interval '90 days', now() - interval '10 days',
       now() - interval '2 hours', 'partial-res', NULL, NULL);
    INSERT INTO sereinwhile.conversation
      (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
    VALUES ('${OWNER}', '${agentId}', '${conversationId}', 'Partial', now(), now());
    INSERT INTO sereinwhile.chat_turn
      (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
       user_message_id, assistant_message_id, status, error, reservation_id,
       reservation_retained, input_tokens, output_tokens, actual_units,
       created_at, updated_at)
    VALUES
      ('${turnId}', '${OWNER}', '${agentId}', '${conversationId}', 'partial-key',
       '${randomUUID()}', NULL, 'Pending', 'None', '${reservationId}', false,
       NULL, NULL, NULL, now() - interval '2 hours', now() - interval '2 hours');
    DROP TABLE sereinwhile.chat_completion_draft;
    DROP TABLE sereinwhile.cognitive_commit;
    DROP TABLE sereinwhile.cognitive_event;
    DROP TABLE sereinwhile.cognitive_state;
    DROP TABLE sereinwhile.inbox_item;
    DROP TABLE sereinwhile.radar_discovery;
    DROP TABLE sereinwhile.radar_topic;
    `,
    database,
  );
  const reconcile = await runCliJson(database, ["reconcile"]);
  assert(reconcile.draftTablePresent === false, "reconcile tolerates a missing draft table");
  assert(reconcile.completionDrafts.length === 0, "a missing draft table reports no drafts");
  const partialTurn = reconcile.unfinalizedTurns.find((row) => row.turnId === turnId);
  assert(partialTurn && partialTurn.repairable === true,
    "a stale Pending Settled turn is repairable even without the draft table");
  const applied = await runCliJson(database, ["reconcile", "--apply"]);
  assert(applied.repairs.finalizedPendingSettledTurns.length === 1
    && applied.repairs.finalizedPendingSettledTurns[0] === turnId,
  "reconcile apply finalizes the stale turn without the draft table");
  assert((await psql(
    `SELECT status || ':' || error || ':' || reservation_retained FROM sereinwhile.chat_turn WHERE turn_id = '${turnId}'`,
    database,
  )) === "Failed:Interrupted:false", "the no-draft repair uses the typed Interrupted terminal state");
  const retention = await runCliJson(database, ["retention"]);
  const table = (name) => retention.tables.find((entry) => entry.table === name);
  assert(table("cognitive_event").present === false
    && table("inbox_item").present === false
    && table("radar_discovery").present === false
    && table("radar_topic").present === false
    && table("outbox").present === true,
  "retention tolerates older schemas missing optional target tables");
  pass("reconcile and retention tolerate older schemas with missing optional tables");

  const emptyReconcile = await runCliRaw(DATABASES.empty, ["reconcile"]);
  assert(emptyReconcile.code === 1 && emptyReconcile.stderr.includes("\"StoreUnavailable\""),
    "reconcile fails closed with a typed store error on an unmigrated database");
  const emptyRetention = await runCliRaw(DATABASES.empty, ["retention"]);
  assert(emptyRetention.code === 1 && emptyRetention.stderr.includes("\"StoreUnavailable\""),
    "retention fails closed with a typed store error on an unmigrated database");
  pass("reconcile and retention fail closed on an unmigrated database");
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  await runChecked(
    "dotnet",
    ["build", HOST_PROJECT, "-c", "Release", "--nologo"],
    {},
    "Host build",
  );
  await runChecked(
    "dotnet",
    ["build", ADMIN_PROJECT, "-c", "Release", "--nologo"],
    {},
    "Admin build",
  );

  baseDir = await mkdtemp(join(tmpdir(), "sw0056-"));
  assertDisposableDir(baseDir, { prefix: "sw0056-" });
  cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }

    await phaseMigrations();
    await phaseRetention();
    await phaseReconcile();
    await phasePartialSchemas();

    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(`SW-0056: cluster did not report stopped (exit ${status.code}).`);
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0056-" });
    await rm(disposable, { recursive: true, force: true });
    console.log("SW-0056 tracked migrations, retention and Option A reconciliation checks passed.");
  } finally {
    for (const child of [...children]) {
      try {
        child.kill();
      } catch {
        // Already exited.
      }
    }
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0056: cluster stop failed: ${error.message}`);
      }
    }
    if (baseDir) {
      try {
        await rm(baseDir, { recursive: true, force: true });
      } catch (error) {
        console.error(`SW-0056: temp cleanup failed: ${error.message}`);
      }
    }
  }
}

main().catch((error) => {
  console.error(`SW-0056 failed: ${error instanceof Error ? error.stack ?? error.message : String(error)}`);
  process.exit(1);
});
