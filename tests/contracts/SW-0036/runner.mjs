// SW-0036 host-side Agent admin CLI contract runner.
// Creates a disposable PostgreSQL cluster, runs the real CLI against it, and
// removes only the temp directory it created. No external service is contacted.

import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { dirname, join, resolve } from "node:path";
import { tmpdir } from "node:os";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  resolvePgBin,
  run as runTool,
  sanitizedEnv,
} from "../SW-0013/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const CLI_PROJECT = join(ROOT, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj");
const OWNER = "owner-sw0036";
const DATABASE = "sereinwhile_admin_check";
const EMPTY_DATABASE = "sereinwhile_admin_empty";
const PREVIOUS_DATABASE = "sereinwhile_admin_previous";
const CREDENTIAL_VALUE = "sw0036-credential-must-not-appear";

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function run(command, args, { env, cwd = ROOT, timeoutMs = 180_000 } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      cwd,
      env: env ?? sanitizedEnv(),
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
    });
    let stdout = "";
    let stderr = "";
    const timer = setTimeout(() => {
      child.kill();
      reject(new Error(`${command} ${args.join(" ")} timed out after ${timeoutMs} ms`));
    }, timeoutMs);
    child.stdout.on("data", (chunk) => {
      stdout += chunk;
    });
    child.stderr.on("data", (chunk) => {
      stderr += chunk;
    });
    child.once("error", (error) => {
      clearTimeout(timer);
      reject(error);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      resolveRun({ code, stdout, stderr });
    });
  });
}

async function runCli(args, env) {
  const result = await run(
    "dotnet",
    ["run", "--project", CLI_PROJECT, "-c", "Release", "--no-build", "--", ...args],
    { env },
  );
  if (result.code !== 0) {
    throw new Error(
      `CLI failed (${args[0]}): exit ${result.code}\nstdout:\n${result.stdout}\nstderr:\n${result.stderr}`,
    );
  }
  return result;
}

function parseJson(result, label) {
  try {
    return JSON.parse(result.stdout);
  } catch (error) {
    throw new Error(`${label} did not return JSON: ${error.message}\n${result.stdout}`);
  }
}

async function psql(cluster, sql, database = DATABASE) {
  const result = await runTool(
    cluster.pgBin.psql,
    [
      "-h", "127.0.0.1",
      "-p", String(cluster.port),
      "-U", cluster.superuser,
      "-d", database,
      "-v", "ON_ERROR_STOP=1",
      "-X",
      "-q",
      "-c", sql,
    ],
    { env: sanitizedEnv({ PGPASSWORD: cluster.password }) },
  );
  if (result.code !== 0) {
    throw new Error(`psql fixture failed:\n${result.stdout}\n${result.stderr}`);
  }
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  const baseDir = await mkdtemp(join(tmpdir(), "sw0036-"));
  assertDisposableDir(baseDir, { prefix: "sw0036-" });
  const cluster = new PgCluster({ pgBin, baseDir });
  const env = sanitizedEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_CLI_TEST_KEY: CREDENTIAL_VALUE,
  });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    await cluster.createDatabase(DATABASE);
    await cluster.createDatabase(EMPTY_DATABASE);
    await cluster.createDatabase(PREVIOUS_DATABASE);
    env.SEREINWHILE_DATABASE =
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};`
      + `Username=${cluster.superuser};Password=${cluster.password};`
      + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";

    const build = await run(
      "dotnet",
      ["build", CLI_PROJECT, "-c", "Release", "--nologo"],
      { env: sanitizedEnv() },
    );
    if (build.code !== 0) {
      throw new Error(`CLI build failed:\n${build.stdout}\n${build.stderr}`);
    }

    const empty = await runCli(["list"], env);
    assert(empty.stdout.includes("No Agents."), "The empty roster is reported.");

    const recovery = parseJson(await runCli(["recovery"], env), "recovery");
    assert(
      Array.isArray(recovery.heldReservations)
        && Array.isArray(recovery.unfinalizedTurns)
        && Array.isArray(recovery.settledWithoutCompletedChatTurn)
        && Array.isArray(recovery.completionDrafts),
      "The recovery report exposes the four diagnostic groups.",
    );
    assert(
      recovery.heldReservations.length === 0
        && recovery.unfinalizedTurns.length === 0
        && recovery.settledWithoutCompletedChatTurn.length === 0
        && recovery.completionDrafts.length === 0,
      "The empty database has no recovery findings.",
    );

    const unmigratedEnv = {
      ...env,
      SEREINWHILE_DATABASE: env.SEREINWHILE_DATABASE.replace(
        `Database=${DATABASE};`,
        `Database=${EMPTY_DATABASE};`,
      ),
    };
    const unmigrated = await run(
      "dotnet",
      ["run", "--project", CLI_PROJECT, "-c", "Release", "--no-build", "--", "recovery"],
      { env: unmigratedEnv },
    );
    assert(
      unmigrated.code === 1,
      "Recovery on an unmigrated database fails closed instead of migrating first.",
    );
    assert(
      unmigrated.stderr.includes("\"StoreUnavailable\""),
      "Recovery reports a typed store-unavailable error on an old schema.",
    );

    const previousEnv = {
      ...env,
      SEREINWHILE_DATABASE: env.SEREINWHILE_DATABASE.replace(
        `Database=${DATABASE};`,
        `Database=${PREVIOUS_DATABASE};`,
      ),
    };
    const migratedPrevious = await runCli(["list"], previousEnv);
    assert(
      migratedPrevious.stdout.includes("No Agents."),
      "The previous-schema fixture migrates cleanly.",
    );
    await psql(
      cluster,
      "DROP TABLE sereinwhile.chat_completion_draft",
      PREVIOUS_DATABASE,
    );
    const previous = parseJson(
      await runCli(["recovery"], previousEnv),
      "recovery previous schema",
    );
    assert(
      previous.heldReservations.length === 0
        && previous.unfinalizedTurns.length === 0
        && previous.settledWithoutCompletedChatTurn.length === 0
        && previous.completionDrafts.length === 0,
      "Recovery tolerates a database without the completion-draft table.",
    );

    const agentId = crypto.randomUUID();
    const created = parseJson(
      await runCli(
        [
          "create",
          "--agent-id",
          agentId,
          "--command-id",
          "sw0036-create",
          "--name",
          "CLI Agent",
          "--provider",
          "synthetic",
          "--model",
          "cli-model",
          "--secret-key-name",
          "SEREINWHILE_CLI_TEST_KEY",
          "--budget-limit",
          "1000",
          "--expires-at",
          "2030-12-31T23:59:59Z",
        ],
        env,
      ),
      "create",
    );
    assert(created.agentId === agentId, "The created Agent id is returned.");
    assert(created.status === "Paused", "A new Agent starts paused.");
    assert(created.version === 1, "A new Agent starts at version 1.");

    const conversationId = crypto.randomUUID();
    const pendingTurnId = crypto.randomUUID();
    const activeReservationId = "sw0036-res-active";
    const settledReservationId = "sw0036-res-settled";
    const completedReservationId = "sw0036-res-completed";
    const completedTurnId = crypto.randomUUID();
    const completedUserId = crypto.randomUUID();
    const completedAssistantId = crypto.randomUUID();
    const otherOwner = "owner-sw0036-other";
    const otherAgentId = crypto.randomUUID();
    const otherConversationId = crypto.randomUUID();
    const otherPendingTurnId = crypto.randomUUID();
    const missingMessageReservationId = "sw0036-res-missing-message";
    const missingMessageTurnId = crypto.randomUUID();
    await psql(
      cluster,
      `
      INSERT INTO sereinwhile.conversation
        (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
      VALUES
        ('${OWNER}', '${agentId}', '${conversationId}', 'Recovery fixture', now(), now());

      INSERT INTO sereinwhile.chat_message
        (owner_user_id, agent_id, conversation_id, message_id, role, content, created_at)
      VALUES
        ('${OWNER}', '${agentId}', '${conversationId}', '${completedUserId}',
         'User', 'completed control', now()),
        ('${OWNER}', '${agentId}', '${conversationId}', '${completedAssistantId}',
         'Assistant', 'completed answer', now());

      INSERT INTO sereinwhile.agent_instance
        (owner_user_id, agent_id, name, status, version, policy_version,
         model_provider, model_id, secret_key_name, created_at, updated_at)
      VALUES
        ('${otherOwner}', '${otherAgentId}', 'Other owner Agent', 'Paused', 1, 1,
         'synthetic', 'other-model', 'OTHER_KEY', now(), now());

      INSERT INTO sereinwhile.conversation
        (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
      VALUES
        ('${otherOwner}', '${otherAgentId}', '${otherConversationId}',
         'Other owner fixture', now(), now());

      INSERT INTO sereinwhile.agent_budget_allocation
        (owner_user_id, agent_id, category, limit_units)
      VALUES
        ('${otherOwner}', '${otherAgentId}', 'UserInteraction', 1000);

      INSERT INTO sereinwhile.budget_partition
        (owner_user_id, agent_id, category, limit_units,
         settled_actual_units, reserved_units, version)
      VALUES
        ('${OWNER}', '${agentId}', 'UserInteraction', 1000, 0, 0, 1),
        ('${otherOwner}', '${otherAgentId}', 'UserInteraction', 1000, 0, 0, 1);

      INSERT INTO sereinwhile.budget_reservation
        (reservation_id, owner_user_id, agent_id, category,
         authorization_ticket_id, grant_id, request_id, capability, operation,
         purpose, scope_kind, scope_id, scope_path, approval_mode, policy_version,
         reserved_units, actual_units, state, execution_started,
         execution_started_at, permit_id, created_at, expires_at, settled_at,
         idempotency_key, input_price_units_per_million_tokens,
         output_price_units_per_million_tokens)
      VALUES
        ('${activeReservationId}', '${OWNER}', '${agentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, NULL, 'Active', false, NULL, NULL, now(), now() + interval '1 hour',
         NULL, 'fixture-active', NULL, NULL),
        ('${settledReservationId}', '${OWNER}', '${agentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, 7, 'Settled', false, NULL, NULL, now(), now() + interval '1 hour',
         now(), 'fixture-settled', NULL, NULL),
        ('${completedReservationId}', '${OWNER}', '${agentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, 5, 'Settled', false, NULL, NULL, now(), now() + interval '1 hour',
         now(), 'fixture-completed', NULL, NULL),
        ('sw0036-res-other-active', '${otherOwner}', '${otherAgentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, NULL, 'Active', false, NULL, NULL, now(), now() + interval '1 hour',
         NULL, 'fixture-other-active', NULL, NULL),
        ('${missingMessageReservationId}', '${OWNER}', '${agentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, 4, 'Settled', false, NULL, NULL, now(), now() + interval '1 hour',
         now(), 'fixture-missing-message', NULL, NULL),
        ('sw0036-res-other-settled', '${otherOwner}', '${otherAgentId}', 'UserInteraction',
         'fixture-ticket', 'fixture-grant', 'fixture-request', 'model.completion',
         'invoke', 'user-interaction', 'scope', 'local', NULL, 'PreApproved', 1,
         10, 3, 'Settled', false, NULL, NULL, now(), now() + interval '1 hour',
         now(), 'fixture-other-settled', NULL, NULL);

      INSERT INTO sereinwhile.chat_turn
        (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
         user_message_id, assistant_message_id, status, error, reservation_id,
         reservation_retained, input_tokens, output_tokens, actual_units,
         created_at, updated_at)
      VALUES
        ('${pendingTurnId}', '${OWNER}', '${agentId}', '${conversationId}',
         'fixture-turn', '${crypto.randomUUID()}', NULL, 'Pending',
         'fixture pending turn', '${activeReservationId}', true,
         NULL, NULL, NULL, now(), now()),
        ('${completedTurnId}', '${OWNER}', '${agentId}', '${conversationId}',
         'fixture-completed-turn', '${completedUserId}',
         '${completedAssistantId}', 'Completed', 'None',
         '${completedReservationId}', false, 3, 4, 5, now(), now()),
        ('${missingMessageTurnId}', '${OWNER}', '${agentId}', '${conversationId}',
         'fixture-missing-message-turn', '${crypto.randomUUID()}',
         '${crypto.randomUUID()}', 'Completed', 'None',
         '${missingMessageReservationId}', false, 2, 2, 4, now(), now()),
        ('${otherPendingTurnId}', '${otherOwner}', '${otherAgentId}', '${otherConversationId}',
         'fixture-other-pending', '${crypto.randomUUID()}', NULL, 'Pending',
         'other pending turn', 'sw0036-res-other-active', true,
         NULL, NULL, NULL, now(), now());

      INSERT INTO sereinwhile.chat_completion_draft
        (turn_id, owner_user_id, agent_id, conversation_id, assistant_message_id,
         content, sources_json, input_tokens, output_tokens, actual_units,
         created_at, recovered_at)
      VALUES
        ('${pendingTurnId}', '${OWNER}', '${agentId}', '${conversationId}',
         '${crypto.randomUUID()}', 'staged answer', '[]', 3, 4, 5, now(), NULL),
        ('${otherPendingTurnId}', '${otherOwner}', '${otherAgentId}', '${otherConversationId}',
         '${crypto.randomUUID()}', 'other staged answer', '[]', 1, 1, 1, now(), NULL);
      `,
    );

    const populated = parseJson(await runCli(["recovery"], env), "recovery fixture");
    assert(
      populated.heldReservations.length === 1
        && populated.heldReservations[0].reservationId === activeReservationId
        && populated.heldReservations[0].executionStarted === false
        && populated.heldReservations[0].reservedUnits === 10
        && !populated.heldReservations.some((row) => row.ownerUserId === otherOwner),
      "The recovery report lists only the configured owner's held reservation.",
    );
    assert(
      populated.unfinalizedTurns.length === 1
        && populated.unfinalizedTurns[0].turnId === pendingTurnId
        && populated.unfinalizedTurns[0].status === "Pending"
        && populated.unfinalizedTurns[0].reservationId === activeReservationId
        && !populated.unfinalizedTurns.some((row) => row.ownerUserId === otherOwner),
      "The recovery report lists only the configured owner's non-completed turn.",
    );
    const settled = populated.settledWithoutCompletedChatTurn;
    assert(
      settled.length === 2
        && settled.some(
          (row) => row.reservationId === settledReservationId && row.actualUnits === 7,
        )
        && settled.some(
          (row) => row.reservationId === missingMessageReservationId
            && row.actualUnits === 4,
        )
        && !settled.some((row) => row.reservationId === completedReservationId)
        && !settled.some((row) => row.ownerUserId === otherOwner),
      "The recovery report lists settled orphans, flags a completed turn without a stored message, and excludes the completed control and other owner.",
    );
    const drafts = populated.completionDrafts;
    assert(
      drafts.length === 1
        && drafts[0].turnId === pendingTurnId
        && drafts[0].assistantMessageId
        && !drafts.some((row) => row.ownerUserId === otherOwner),
      "The recovery report lists only the configured owner's pending completion draft.",
    );
    assert(
      !JSON.stringify(populated).includes(CREDENTIAL_VALUE),
      "The recovery report never contains the credential value.",
    );

    const list = await runCli(["list"], env);
    assert(list.stdout.includes("CLI Agent"), "The roster lists the created Agent.");
    assert(!list.stdout.includes(CREDENTIAL_VALUE), "The roster does not expose the credential value.");

    const show = parseJson(await runCli(["show", "--agent", agentId], env), "show");
    assert(show.model.provider === "synthetic", "The show output contains the configured provider.");
    assert(show.model.model === "cli-model", "The show output contains the configured model.");
    assert(show.grants.length === 1, "The show output contains the grant.");
    assert(show.budgets.length === 1, "The show output contains the budget allocation.");

    const resumed = parseJson(
      await runCli(
        ["resume", "--agent", agentId, "--expected-version", "1", "--command-id", "sw0036-resume"],
        env,
      ),
      "resume",
    );
    assert(resumed.status === "Available" && resumed.version === 2, "Resume changes the lifecycle state.");

    const configured = parseJson(
      await runCli(
        [
          "configure",
          "--agent",
          agentId,
          "--expected-version",
          "2",
          "--command-id",
          "sw0036-configure",
          "--provider",
          "synthetic",
          "--model",
          "cli-model-2",
          "--secret-key-name",
          "SEREINWHILE_CLI_TEST_KEY",
        ],
        env,
      ),
      "configure",
    );
    assert(configured.version === 3, "Model configuration advances the version.");

    const paused = parseJson(
      await runCli(
        ["pause", "--agent", agentId, "--expected-version", "3", "--command-id", "sw0036-pause"],
        env,
      ),
      "pause",
    );
    assert(paused.status === "Paused" && paused.version === 4, "Pause changes the lifecycle state.");

    const replayed = parseJson(
      await runCli(
        ["pause", "--agent", agentId, "--expected-version", "3", "--command-id", "sw0036-pause"],
        env,
      ),
      "pause replay",
    );
    assert(replayed.wasIdempotent === true, "An identical pause command replays idempotently.");

    const reResumed = parseJson(
      await runCli(
        ["resume", "--agent", agentId, "--expected-version", "4", "--command-id", "sw0036-resume-2"],
        env,
      ),
      "resume 2",
    );
    assert(reResumed.status === "Available" && reResumed.version === 5, "The second resume is applied.");

    const revoked = parseJson(
      await runCli(
        ["revoke", "--agent", agentId, "--expected-version", "5", "--command-id", "sw0036-revoke"],
        env,
      ),
      "revoke",
    );
    assert(revoked.status === "Revoked" && revoked.version === 6, "Revoke is terminal.");

    const exported = parseJson(await runCli(["export", "--agent", agentId], env), "export");
    assert(exported.secretKeyName === "SEREINWHILE_CLI_TEST_KEY", "Export contains the host key reference.");
    assert(JSON.stringify(exported).includes("cli-model-2"), "Export contains the configured model.");
    assert(!JSON.stringify(exported).includes(CREDENTIAL_VALUE), "Export never contains the credential value.");

    const audit = parseJson(await runCli(["audit", "--agent", agentId], env), "audit");
    assert(Array.isArray(audit) && audit.length >= 4, "The audit trail contains the lifecycle events.");
    assert(!JSON.stringify(audit).includes(CREDENTIAL_VALUE), "Audit never contains the credential value.");

    const badVersion = await run(
      "dotnet",
      [
        "run",
        "--project",
        CLI_PROJECT,
        "-c",
        "Release",
        "--no-build",
        "--",
        "pause",
        "--agent",
        agentId,
        "--expected-version",
        "1",
        "--command-id",
        "sw0036-stale",
      ],
      { env },
    );
    assert(badVersion.code === 1, "A stale expected version fails closed.");
    assert(badVersion.stderr.includes("VersionConflict"), "A stale version returns a typed conflict.");

    const dreamAgentId = crypto.randomUUID();
    const dreamCreated = parseJson(
      await runCli(
        [
          "create",
          "--agent-id",
          dreamAgentId,
          "--command-id",
          "sw0036-dream-create",
          "--name",
          "Dream Agent",
          "--provider",
          "synthetic",
          "--model",
          "cli-model",
          "--secret-key-name",
          "SEREINWHILE_CLI_TEST_KEY",
          "--budget-limit",
          "1000",
          "--expires-at",
          "2030-12-31T23:59:59Z",
        ],
        env,
      ),
      "dream create",
    );
    assert(dreamCreated.agentId === dreamAgentId, "The Dream Agent is created.");
    await runCli(
      [
        "resume",
        "--agent",
        dreamAgentId,
        "--expected-version",
        "1",
        "--command-id",
        "sw0036-dream-resume",
      ],
      env,
    );

    const emptyDream = parseJson(
      await runCli(["dreaming", "--agent", dreamAgentId], env),
      "dreaming empty",
    );
    assert(emptyDream.created === 0, "Dreaming with no facts creates nothing.");

    const memoryOne = crypto.randomUUID();
    const memoryTwo = crypto.randomUUID();
    await psql(
      cluster,
      "INSERT INTO sereinwhile.memory_fact "
        + "(owner_user_id, agent_id, memory_id, subject, predicate, value, valid_from, valid_until, "
        + "source_id, source_kind, source_reference, source_observed_at, source_confidence, status, "
        + "excluded_until, version, created_at, updated_at) VALUES "
        + `('${OWNER}', '${dreamAgentId}', '${memoryOne}', 'user.timezone', 'is', 'UTC', `
        + "now() - interval '2 hours', now() - interval '1 hour', 'sw0036', 'fixture', 'dream-1', "
        + "now(), 0.9, 'Active', NULL, 1, now(), now()), "
        + `('${OWNER}', '${dreamAgentId}', '${memoryTwo}', 'user.timezone', 'is', 'PST', `
        + "now() - interval '1 hour', NULL, 'sw0036', 'fixture', 'dream-2', now(), 0.9, "
        + "'Active', NULL, 1, now(), now())",
    );

    const dreamRun = parseJson(
      await runCli(["dreaming", "--agent", dreamAgentId], env),
      "dreaming",
    );
    assert(dreamRun.created === 1, "Dreaming consolidates one summary.");
    assert(
      typeof dreamRun.taskId === "string" && dreamRun.taskId.length === 36,
      "Dreaming returns the leased task id.",
    );
    assert(
      typeof dreamRun.checkpoint === "string" &&
        dreamRun.checkpoint.includes("\"created\":1"),
      "Dreaming completes with a checkpoint.",
    );

    const repeatDream = parseJson(
      await runCli(["dreaming", "--agent", dreamAgentId], env),
      "dreaming repeat",
    );
    assert(repeatDream.created === 0, "A repeat Dreaming run is idempotent.");

    console.log(
      "PASS  SW-0036 host-side Agent admin CLI list/create/show/configure/status/export/audit/recovery",
    );
    console.log("PASS  SW-0036 durable Dreaming CLI lease, checkpoint and idempotent repeat");
  } finally {
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0036: cluster stop failed: ${error.message}`);
      }
    }
    try {
      await rm(baseDir, { recursive: true, force: true });
      console.log("SW-0036: disposable cluster stopped and removed.");
    } catch (error) {
      console.error(`SW-0036: temp directory cleanup failed: ${error.message}`);
    }
  }
}

main().catch((error) => {
  console.error(`SW-0036 failed: ${error instanceof Error ? error.stack ?? error.message : String(error)}`);
  process.exit(1);
});
