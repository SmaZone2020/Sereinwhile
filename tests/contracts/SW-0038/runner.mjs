// SW-0038 durable outbox consumer fixture runner.
// Creates a disposable PostgreSQL cluster, applies the SW-0008 schema and runs
// the receipt/effect/dedupe fixture. Node builtins plus the shared cluster
// helper; no external service.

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
const PROJECT = join(HERE, "OutboxChecks.csproj");
const SCHEMA = join(ROOT, "src", "Sereinwhile.Persistence", "Sql", "0001-state-and-outbox.sql");
const DATABASE = "sw0038_test";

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

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  const build = await run("dotnet", ["build", PROJECT, "-c", "Release", "--nologo"]);
  if (build.code !== 0 || build.timedOut) {
    throw new Error(`SW-0038: fixture build failed:\n${build.stderr || build.stdout}`);
  }

  const baseDir = await mkdtemp(join(tmpdir(), "sw0038-"));
  assertDisposableDir(baseDir, { prefix: "sw0038-" });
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
      throw new Error(`SW-0038: outbox schema failed:\n${applied.stderr}`);
    }

    const connectionString =
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};`
      + `Username=${cluster.superuser};Password=${cluster.password};`
      + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
    const env = { ...process.env, SW0038_CONNECTION_STRING: connectionString };
    const fixture = await run(
      "dotnet",
      ["run", "--project", PROJECT, "-c", "Release", "--no-build"],
      { env },
    );
    if (fixture.code !== 0 || fixture.timedOut) {
      throw new Error(`SW-0038: fixture failed:\n${fixture.stderr || fixture.stdout}`);
    }

    for (const line of fixture.stdout.split(/\r?\n/)) {
      if (line.startsWith("PASS ") || line.startsWith("SW-0038 ")) {
        console.log(line);
      }
    }
  } finally {
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0038: cluster stop failed: ${error.message}`);
      }
    }
    try {
      await rm(baseDir, { recursive: true, force: true });
      console.log("SW-0038: disposable cluster removed.");
    } catch (error) {
      console.error(`SW-0038: cleanup failed: ${error.message}`);
    }
  }

  console.log("SW-0038 outbox consumer checks passed.");
}

main().catch((error) => {
  console.error(`SW-0038 outbox checks failed: ${error.stack ?? error.message}`);
  process.exitCode = 1;
});
