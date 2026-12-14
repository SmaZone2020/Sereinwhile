// SW-0017 real browser matrix runner.
// Creates a disposable PostgreSQL cluster, starts the deterministic synthetic
// provider and the real Host, builds the Web client, runs the Playwright matrix,
// restarts only the Host, verifies persisted conversation resume, then stops
// every process and removes only the temp directory it created. Loopback only.

import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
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
} from "./lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const WEB = join(ROOT, "src", "Sereinwhile.MobileWeb");
const HOST_PROJECT = join(ROOT, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj");
const HOST_DLL = join(
  ROOT,
  "src",
  "Sereinwhile.Host",
  "bin",
  "Release",
  "net10.0",
  "Sereinwhile.Host.dll",
);
const PROVIDER = join(HERE, "synthetic-provider.mjs");
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");
const DATABASE = "sw0017_browser";
const SECRET_VALUE = "synthetic-browser-fixture-value";

function npmArgs(args) {
  const candidates = [
    process.env.npm_execpath,
    join(dirname(process.execPath), "node_modules", "npm", "bin", "npm-cli.js"),
    join(dirname(process.execPath), "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
  ];
  const cli = candidates.find((value) => value?.endsWith(".js") && existsSync(value));
  return cli ? [cli, ...args] : args;
}

function run(command, args, { env, cwd = ROOT, timeout = 300_000 } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
      env,
      cwd,
    });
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
      reject(error);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
  });
}

function assertRun(result, label) {
  if (result.timedOut || result.code !== 0) {
    const detail = result.stderr.trim() || result.stdout.trim() || "no output";
    throw new Error(
      `SW-0017: ${label} failed (${result.timedOut ? "timed out" : result.code}):\n${detail}`,
    );
  }
}

function startProcess(label, command, args, env) {
  const child = spawn(command, args, {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  });
  child.stdout.on("data", (chunk) => {
    for (const line of String(chunk).split(/\r?\n/)) {
      if (line.startsWith("SW-0017") || line.startsWith("Sereinwhile SW-0017")) {
        console.log(`[${label}] ${line}`);
      }
    }
  });
  child.stderr.on("data", (chunk) => {
    for (const line of String(chunk).split(/\r?\n/)) {
      if (line.length > 0 && !/password|secret|api[_-]?key/i.test(line)) {
        console.error(`[${label}] ${line}`);
      }
    }
  });
  return child;
}

async function stopProcess(child, label) {
  if (!child || child.exitCode !== null) {
    return;
  }
  child.kill();
  await new Promise((resolveStop) => {
    const timer = setTimeout(() => {
      child.kill("SIGKILL");
      resolveStop();
    }, 5000);
    child.once("close", () => {
      clearTimeout(timer);
      resolveStop();
    });
  });
  console.log(`SW-0017: stopped ${label}`);
}

async function waitForHealth(baseUrl) {
  const deadline = Date.now() + 60_000;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${baseUrl}api/health`, { redirect: "error" });
      if (response.ok) {
        return;
      }
    } catch {
      // The Host is still starting.
    }
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error("SW-0017: the Host did not become healthy.");
}

async function checkHostBoundary(baseUrl) {
  const rosterResponse = await fetch(`${baseUrl}api/roster`);
  if (!rosterResponse.ok) {
    throw new Error(`SW-0017: roster boundary check failed (${rosterResponse.status}).`);
  }
  const rosterText = await rosterResponse.text();
  for (const forbidden of [
    "secretKeyName",
    "endpoint",
    "price",
    "ownerUserId",
    "SEREINWHILE_SW0017_BROWSER_API_KEY",
    SECRET_VALUE,
  ]) {
    if (rosterText.includes(forbidden)) {
      throw new Error(`SW-0017: the roster exposed '${forbidden}'.`);
    }
  }

  const roster = JSON.parse(rosterText);
  const agentId = roster.agents?.[0]?.agentId;
  if (typeof agentId !== "string") {
    throw new Error("SW-0017: the roster boundary check found no Agent.");
  }

  const conversationId = crypto.randomUUID();
  const create = await fetch(`${baseUrl}api/agents/${agentId}/conversations`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ conversationId, title: "Boundary check" }),
  });
  if (!create.ok) {
    throw new Error(`SW-0017: boundary conversation create failed (${create.status}).`);
  }

  const send = await fetch(
    `${baseUrl}api/conversations/${conversationId}/messages`,
    {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({
        messageId: crypto.randomUUID(),
        text: "Boundary check",
        idempotencyKey: crypto.randomUUID(),
        ownerUserId: "attacker",
        endpoint: "http://attacker.invalid",
        price: 0,
        apiKey: "attacker",
      }),
    },
  );
  if (send.status !== 400) {
    throw new Error(
      `SW-0017: a browser request selected owner/endpoint/price/credential fields without a 400 (${send.status}).`,
    );
  }

  const budget = await fetch(`${baseUrl}api/agents/${agentId}/budget`);
  const budgetText = await budget.text();
  for (const forbidden of ["price", "endpoint", "secretKeyName", "ownerUserId"]) {
    if (budgetText.includes(forbidden)) {
      throw new Error(`SW-0017: the budget response exposed '${forbidden}'.`);
    }
  }

  console.log(
    "PASS  host request boundary rejects owner, endpoint, price and credential selection",
  );
}

function pythonCommand() {
  return process.env.SW0017_PYTHON ?? "py";
}

function pythonArgs(extra) {
  const command = pythonCommand();
  return command.toLowerCase().endsWith("py")
    ? ["-3", VERIFY, ...extra]
    : [VERIFY, ...extra];
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0017: building Host and Web client");
  assertRun(await run("dotnet", ["build", HOST_PROJECT, "-c", "Release"]), "Host build");
  const npm = npmArgs(["run", "build"]);
  assertRun(
    await run(process.execPath, npm, { cwd: WEB }),
    "Web build",
  );

  const hostPort = await pickFreePort();
  const providerPort = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${hostPort}/`;
  const baseDir = await mkdtemp(join(tmpdir(), "sw0017-browser-"));
  const cluster = new PgCluster({ pgBin, baseDir });
  const resumeFile = join(baseDir, "resume.json");
  let provider;
  let host;
  let cleaned = false;

  try {
    await cluster.init();
    await cluster.start();
    await cluster.createDatabase(DATABASE);
    const connectionString =
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};` +
      `Username=${cluster.superuser};Password=${cluster.password};` +
      "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";

    provider = startProcess(
      "provider",
      process.execPath,
      [PROVIDER],
      sanitizedEnv({ SW0017_PROVIDER_PORT: String(providerPort) }),
    );
    await new Promise((resolveWait) => setTimeout(resolveWait, 500));

    const hostEnv = sanitizedEnv({
      SEREINWHILE_OWNER_USER_ID: "owner-sw0017-browser",
      SEREINWHILE_DATABASE: connectionString,
      SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
      SEREINWHILE_PORT: String(hostPort),
      SEREINWHILE_WEB_ROOT: join(WEB, "dist"),
      SEREINWHILE_PROVIDER: "openai-compatible",
      SEREINWHILE_MODEL: "fixture-model",
      SEREINWHILE_SECRET_KEY_NAME: "SEREINWHILE_SW0017_BROWSER_API_KEY",
      SEREINWHILE_ENDPOINT: `http://127.0.0.1:${providerPort}/v1/chat/completions`,
      SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
      SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
      SEREINWHILE_MAX_OUTPUT_TOKENS: "100",
      SEREINWHILE_DEADLINE_SECONDS: "30",
      SEREINWHILE_DEV_NO_AUTH: "1",
      SEREINWHILE_BOOTSTRAP_SCENARIO: "demo",
      SEREINWHILE_SW0017_BROWSER_API_KEY: SECRET_VALUE,
    });

    console.log("SW-0017: starting the real Host");
    host = startProcess("host", "dotnet", [HOST_DLL], hostEnv);
    await waitForHealth(baseUrl);

    const browserEnv = sanitizedEnv({
      SW0017_BASE_URL: baseUrl,
      SW0017_SCREENSHOTS: SCREENSHOTS,
      SW0017_RESUME_FILE: resumeFile,
    });
    console.log("SW-0017: browser matrix");
    const matrix = await run(pythonCommand(), pythonArgs(["--phase", "matrix"]), {
      env: browserEnv,
      timeout: 600_000,
    });
    process.stdout.write(matrix.stdout);
    process.stderr.write(matrix.stderr);
    assertRun(matrix, "browser matrix");
    await checkHostBoundary(baseUrl);

    console.log("SW-0017: restarting only the Host");
    await stopProcess(host, "Host");
    host = startProcess("host", "dotnet", [HOST_DLL], hostEnv);
    await waitForHealth(baseUrl);

    console.log("SW-0017: resume after Host restart");
    const resume = await run(pythonCommand(), pythonArgs(["--phase", "resume"]), {
      env: browserEnv,
      timeout: 300_000,
    });
    process.stdout.write(resume.stdout);
    process.stderr.write(resume.stderr);
    assertRun(resume, "resume verification");

    await stopProcess(host, "Host");
    host = undefined;
    await stopProcess(provider, "synthetic provider");
    provider = undefined;
    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0017: cluster did not report stopped after cleanup (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }

    const disposable = assertDisposableDir(baseDir, { prefix: "sw0017-browser-" });
    await rm(disposable, { recursive: true, force: true });
    cleaned = true;
    console.log("SW-0017: disposable cluster stopped and removed");
    console.log("SW-0017 browser checks passed.");
  } finally {
    if (!cleaned) {
      await stopProcess(host, "Host");
      await stopProcess(provider, "synthetic provider");
      try {
        await cluster.stop();
      } catch (error) {
        console.error(
          `SW-0017: cleanup stop failed; leaving ${baseDir} for inspection: ${error.message}`,
        );
      }
    }
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
