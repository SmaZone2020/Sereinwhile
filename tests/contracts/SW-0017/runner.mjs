// SW-0017 chat and context fixture runner.
// Creates a disposable PostgreSQL cluster, builds the .NET fixture, runs the
// chat persistence/execution checks, restarts the real cluster, then verifies
// restart persistence, held reservations and stale-turn interruption as a new
// process against the same database. Cleanup stops the cluster and removes only
// the temp directory this runner created. Node builtins only; loopback only.

import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  resolvePgBin,
  sanitizedEnv,
  PG_CTL_STATUS_STOPPED,
} from "./lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const PROJECT = join(HERE, "ChatChecks.csproj");
const DATABASE = "sw0017_test";
const MIGRATION_DATABASE = "sw0017_migration";
const DOTNET_TIMEOUT_MS = 300_000;

function dotnetEnv(connectionString) {
  return sanitizedEnv({ SW0017_CONNECTION_STRING: connectionString });
}

function runDotnet(args, { env } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn("dotnet", args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
      env,
    });
    let stdout = "";
    let stderr = "";
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      child.kill();
    }, DOTNET_TIMEOUT_MS);
    child.stdout.on("data", (chunk) => {
      stdout += chunk;
    });
    child.stderr.on("data", (chunk) => {
      stderr += chunk;
    });
    child.once("error", (err) => {
      clearTimeout(timer);
      reject(err);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
  });
}

function assertDotnet(result, label) {
  if (result.timedOut || result.code !== 0) {
    const detail = result.stderr.trim() || result.stdout.trim() || "no output";
    throw new Error(
      `SW-0017: ${label} failed (${result.timedOut ? "timed out" : result.code}):\n${detail}`,
    );
  }
  for (const line of result.stdout.split(/\r?\n/)) {
    if (line.startsWith("PASS ") || line.startsWith("SW-0017 ")) {
      console.log(line);
    }
  }
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  const build = await runDotnet(["build", PROJECT, "-c", "Release"]);
  assertDotnet(build, "Release build");

  const baseDir = await mkdtemp(join(tmpdir(), "sw0017-"));
  const cluster = new PgCluster({ pgBin, baseDir });
  let cleaned = false;
  try {
    await cluster.init();
    await cluster.start();
    await cluster.createDatabase(DATABASE);
    await cluster.createDatabase(MIGRATION_DATABASE);
    const connectionString = (database = DATABASE) =>
      `Host=127.0.0.1;Port=${cluster.port};Database=${database};` +
      `Username=${cluster.superuser};Password=${cluster.password};` +
      "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";

    console.log("SW-0017 migration upgrade phase");
    assertDotnet(
      await runDotnet(
        ["run", "--project", PROJECT, "-c", "Release", "--no-build", "--", "migration"],
        { env: dotnetEnv(connectionString(MIGRATION_DATABASE)) },
      ),
      "migration upgrade phase",
    );

    console.log("SW-0017 seed phase");
    assertDotnet(
      await runDotnet(
        ["run", "--project", PROJECT, "-c", "Release", "--no-build", "--", "seed"],
        { env: dotnetEnv(connectionString()) },
      ),
      "seed phase",
    );

    console.log("SW-0017 restarting the disposable cluster");
    await cluster.restart();

    console.log("SW-0017 restart verification phase");
    assertDotnet(
      await runDotnet(
        ["run", "--project", PROJECT, "-c", "Release", "--no-build", "--", "verify"],
        { env: dotnetEnv(connectionString()) },
      ),
      "restart verification",
    );

    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0017: cluster did not report stopped after cleanup (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }

    const disposable = assertDisposableDir(baseDir, { prefix: "sw0017-" });
    await rm(disposable, { recursive: true, force: true });
    cleaned = true;
    console.log("PASS  disposable cluster stopped and removed");
    console.log("SW-0017 chat checks passed.");
  } finally {
    if (!cleaned) {
      try {
        await cluster.stop();
      } catch (err) {
        console.error(
          `SW-0017: cleanup stop failed; leaving ${baseDir} for inspection: ${err.message}`,
        );
      }
    }
  }
}

main().catch((err) => {
  console.error(err instanceof Error ? err.stack ?? err.message : String(err));
  process.exit(1);
});
