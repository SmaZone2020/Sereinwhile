// SW-0012 durable scheduler fixture runner.
// Starts a disposable PostgreSQL cluster, applies the scheduler schema, runs
// the seed phase, restarts PostgreSQL, then runs the restart phase. Node
// builtins only; the cluster library is the shared SW-0017 helper.

import { spawn } from "node:child_process";
import { mkdtemp, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  resolvePgBin,
} from "../SW-0017/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = join(HERE, "..", "..", "..");
const PROJECT = join(HERE, "SchedulerChecks.csproj");
const SCHEMA = join(ROOT, "src", "Sereinwhile.Scheduler", "Sql", "0001-scheduler.sql");
const DATABASE = "sw0012_test";

function run(command, args, { env, cwd = ROOT, timeoutMs = 300_000 } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      cwd,
      env,
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
    });
    let stdout = "";
    let stderr = "";
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      child.kill();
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
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
  });
}

function printFixtureOutput(result) {
  for (const line of result.stdout.split(/\r?\n/)) {
    if (line.startsWith("PASS ") || line.startsWith("SW-0012 ")) {
      console.log(line);
    }
  }
}

function assertExit(result, label) {
  if (result.timedOut || result.code !== 0) {
    const detail = result.stderr.trim() || result.stdout.trim() || "no output";
    throw new Error(`SW-0012: ${label} failed (${result.timedOut ? "timed out" : result.code}):\n${detail}`);
  }

  printFixtureOutput(result);
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  const build = await run("dotnet", ["build", PROJECT, "-c", "Release", "--nologo"]);
  assertExit(build, "fixture release build");

  const baseDir = await mkdtemp(join(tmpdir(), "sw0012-"));
  assertDisposableDir(baseDir, { prefix: "sw0012-" });
  const cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    await cluster.createDatabase(DATABASE);
    const schema = await readFile(SCHEMA, "utf8");
    const applied = await cluster.psql(schema, { database: DATABASE });
    if (applied.code !== 0) {
      throw new Error(`SW-0012: scheduler schema failed:\n${applied.stderr}`);
    }

    const connectionString = () =>
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};`
      + `Username=${cluster.superuser};Password=${cluster.password};`
      + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
    const env = () => ({ ...process.env, SW0012_CONNECTION_STRING: connectionString() });
    const seed = await run(
      "dotnet",
      ["run", "--project", PROJECT, "-c", "Release", "--no-build", "--", "seed"],
      { env: env() },
    );
    assertExit(seed, "seed phase");

    console.log("SW-0012 restarting the disposable cluster");
    await cluster.restart();
    const restart = await run(
      "dotnet",
      ["run", "--project", PROJECT, "-c", "Release", "--no-build", "--", "restart"],
      { env: env() },
    );
    assertExit(restart, "restart phase");
  } finally {
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0012: cluster stop failed: ${error.message}`);
      }
    }
    try {
      await rm(baseDir, { recursive: true, force: true });
      console.log("SW-0012: disposable cluster removed.");
    } catch (error) {
      console.error(`SW-0012: cleanup failed: ${error.message}`);
    }
  }

  console.log("SW-0012 scheduler checks passed.");
}

main().catch((error) => {
  console.error(`SW-0012 scheduler checks failed: ${error.stack ?? error.message}`);
  process.exitCode = 1;
});
