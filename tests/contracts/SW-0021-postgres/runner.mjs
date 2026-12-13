// SW-0021 PostgreSQL profile fixture runner.
// Creates a disposable PostgreSQL cluster, applies the profile schema and runs
// the durable-store checks. Node builtins plus the shared cluster helper.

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
const PROJECT = join(HERE, "ProfilePostgresChecks.csproj");
const SCHEMA = join(ROOT, "src", "Sereinwhile.Profile.Postgres", "Sql", "0001-profile.sql");
const DATABASE = "sw0021pg_test";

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
    throw new Error(`SW-0021 PG: fixture build failed:\n${build.stderr || build.stdout}`);
  }

  const baseDir = await mkdtemp(join(tmpdir(), "sw0021pg-"));
  assertDisposableDir(baseDir, { prefix: "sw0021pg-" });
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
      throw new Error(`SW-0021 PG: profile schema failed:\n${applied.stderr}`);
    }

    const connectionString =
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};`
      + `Username=${cluster.superuser};Password=${cluster.password};`
      + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
    const env = { ...process.env, SW0021_CONNECTION_STRING: connectionString };
    const fixture = await run(
      "dotnet",
      ["run", "--project", PROJECT, "-c", "Release", "--no-build"],
      { env },
    );
    if (fixture.code !== 0 || fixture.timedOut) {
      throw new Error(`SW-0021 PG: fixture failed:\n${fixture.stderr || fixture.stdout}`);
    }

    for (const line of fixture.stdout.split(/\r?\n/)) {
      if (line.startsWith("PASS ") || line.startsWith("SW-0021 ")) {
        console.log(line);
      }
    }
  } finally {
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0021 PG: cluster stop failed: ${error.message}`);
      }
    }
    try {
      await rm(baseDir, { recursive: true, force: true });
      console.log("SW-0021 PG: disposable cluster removed.");
    } catch (error) {
      console.error(`SW-0021 PG: cleanup failed: ${error.message}`);
    }
  }

  console.log("SW-0021 PostgreSQL profile checks passed.");
}

main().catch((error) => {
  console.error(`SW-0021 PG checks failed: ${error.stack ?? error.message}`);
  process.exitCode = 1;
});
