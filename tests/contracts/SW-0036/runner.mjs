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
  sanitizedEnv,
} from "../SW-0013/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const CLI_PROJECT = join(ROOT, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj");
const OWNER = "owner-sw0036";
const DATABASE = "sereinwhile_admin_check";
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
        && Array.isArray(recovery.settledWithoutCompletedChatTurn),
      "The recovery report exposes the three diagnostic groups.",
    );
    assert(
      recovery.heldReservations.length === 0
        && recovery.unfinalizedTurns.length === 0
        && recovery.settledWithoutCompletedChatTurn.length === 0,
      "The empty database has no recovery findings.",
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

    console.log("PASS  SW-0036 host-side Agent admin CLI list/create/show/configure/status/export/audit");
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
