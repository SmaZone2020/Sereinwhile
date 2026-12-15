// SW-0062 owner setup, login and control-center real-Host browser runner.
// Builds Host/Admin/Web, creates one disposable PostgreSQL cluster with isolated
// databases, starts a loopback synthetic provider and real Host processes,
// runs the Playwright matrix per phase, and removes only its own temp resources.
// Setup codes are read from the isolated Host stdout and passed to the browser
// phase by environment only; the runner never prints them.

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
} from "../SW-0017/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const WEB = join(ROOT, "src", "Sereinwhile.MobileWeb");
const HOST_PROJECT = join(ROOT, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj");
const HOST_DLL = join(ROOT, "src", "Sereinwhile.Host", "bin", "Release", "net10.0", "Sereinwhile.Host.dll");
const ADMIN_PROJECT = join(ROOT, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj");
const ADMIN_DLL = join(ROOT, "src", "Sereinwhile.Admin", "bin", "Release", "net10.0", "Sereinwhile.Admin.dll");
const PROVIDER = join(HERE, "synthetic-provider.mjs");
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");

const OWNER = "owner-sw0062-browser";
const CREDENTIAL = "sw0062-owner-passphrase-SECRET";
const SECRET_NAME = "SEREINWHILE_SW0062_BROWSER_API_KEY";
const SECRET_VALUE = "sw0062-provider-secret-sentinel";
const EXISTING_AGENT_ID = "6f0e7c4a-1a2b-4c3d-8e9f-000000620001";

function npmArgs(args) {
  const candidates = [
    process.env.npm_execpath,
    join(dirname(process.execPath), "node_modules", "npm", "bin", "npm-cli.js"),
    join(dirname(process.execPath), "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
  ];
  const cli = candidates.find((value) => value?.endsWith(".js") && existsSync(value));
  return cli ? [cli, ...args] : args;
}

function run(command, args, { env, cwd = ROOT, timeout = 300_000, input } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["pipe", "pipe", "pipe"],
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
    if (input !== undefined) {
      child.stdin.end(input);
    } else {
      child.stdin.end();
    }
  });
}

function assertRun(result, label) {
  if (result.timedOut || result.code !== 0) {
    const detail = (result.stderr.trim() || result.stdout.trim() || "no output")
      .replaceAll(SECRET_VALUE, "[redacted]")
      .replaceAll(CREDENTIAL, "[redacted]")
      .replace(/\b[0-9A-F]{32}\b/g, "[setup-code]")
      .slice(-3_000);
    throw new Error(
      `SW-0062: ${label} failed (${result.timedOut ? "timed out" : result.code}):\n${detail}`,
    );
  }
}

function cleanedHostEnv(overrides = {}) {
  const env = sanitizedEnv();
  for (const key of Object.keys(env)) {
    if (key.startsWith("SEREINWHILE_") || key.startsWith("SW0062_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
}

function startProcess(label, command, args, env) {
  const child = spawn(command, args, {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  });
  const capture = { stdout: "", stderr: "" };
  child.stdout.on("data", (chunk) => {
    capture.stdout += chunk;
  });
  child.stderr.on("data", (chunk) => {
    capture.stderr += chunk;
    for (const line of String(chunk).split(/\r?\n/)) {
      if (line.length > 0 && !/password|secret|api[_-]?key/i.test(line)) {
        console.error(`[${label}] ${line}`);
      }
    }
  });
  return { child, capture };
}

async function stopProcess(processRecord, label) {
  const child = processRecord?.child;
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
  console.log(`SW-0062: stopped ${label}`);
}

async function waitForHealth(baseUrl, processRecord) {
  const deadline = Date.now() + 60_000;
  while (Date.now() < deadline) {
    if (processRecord.child.exitCode !== null) {
      throw new Error(
        `SW-0062: Host exited before becoming healthy (exit ${processRecord.child.exitCode}).`,
      );
    }
    try {
      const response = await fetch(`${baseUrl}api/health`, {
        redirect: "error",
        signal: AbortSignal.timeout(3_000),
      });
      if (response.ok) {
        return;
      }
    } catch {
      // The Host is still starting.
    }
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error("SW-0062: the Host did not become healthy.");
}

function setupCodeFrom(output) {
  const matches = output.match(/^[0-9A-F]{32}$/gm) ?? [];
  if (matches.length !== 1) {
    throw new Error(`SW-0062: expected one printed setup code, found ${matches.length}.`);
  }
  return matches[0];
}

function pythonCommand() {
  return process.env.SW0062_PYTHON ?? "py";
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

  console.log("SW-0062: building Host, Admin CLI and Web client");
  assertRun(await run("dotnet", ["build", HOST_PROJECT, "-c", "Release"]), "Host build");
  assertRun(await run("dotnet", ["build", ADMIN_PROJECT, "-c", "Release"]), "Admin build");
  assertRun(
    await run(process.execPath, npmArgs(["run", "build"]), {
      cwd: WEB,
      env: cleanedHostEnv(),
    }),
    "Web build",
  );

  const providerPort = await pickFreePort();
  const baseDir = await mkdtemp(join(tmpdir(), "sw0062-browser-"));
  const cluster = new PgCluster({ pgBin, baseDir });
  let provider;
  let cleaned = false;
  let currentHost;

  const providerRouteEnv = () => ({
    SEREINWHILE_PROVIDER: "openai-compatible",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: `http://127.0.0.1:${providerPort}/v1/chat/completions`,
    SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
    SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "100",
    SEREINWHILE_DEADLINE_SECONDS: "30",
    [SECRET_NAME]: SECRET_VALUE,
  });

  const connectionString = (database) =>
    `Host=127.0.0.1;Port=${cluster.port};Database=${database};` +
    `Username=${cluster.superuser};Password=${cluster.password};` +
    "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";

  const runPhase = async ({
    name,
    database,
    route,
    devNoAuth = false,
    seedExisting = false,
  }) => {
    console.log(`SW-0062: phase ${name}`);
    if (seedExisting) {
      const seeded = await run(
        "dotnet",
        [
          ADMIN_DLL,
          "create",
          "--name",
          "Existing Agent",
          "--provider",
          "openai-compatible",
          "--model",
          "fixture-model",
          "--secret-key-name",
          SECRET_NAME,
          "--budget-limit",
          "5000",
          "--agent-id",
          EXISTING_AGENT_ID,
          "--command-id",
          "seed-existing-agent",
        ],
        {
          env: cleanedHostEnv({
            SEREINWHILE_OWNER_USER_ID: OWNER,
            SEREINWHILE_DATABASE: connectionString(database),
          }),
        },
      );
      assertRun(seeded, "seed existing workspace");
    }

    const hostPort = await pickFreePort();
    const baseUrl = `http://127.0.0.1:${hostPort}/`;
    const env = cleanedHostEnv({
      SEREINWHILE_OWNER_USER_ID: OWNER,
      SEREINWHILE_DATABASE: connectionString(database),
      SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
      SEREINWHILE_PORT: String(hostPort),
      SEREINWHILE_WEB_ROOT: join(WEB, "dist"),
      ...(route ? providerRouteEnv() : {}),
      ...(devNoAuth
        ? {
            SEREINWHILE_DEV_NO_AUTH: "1",
            SEREINWHILE_BOOTSTRAP_SCENARIO: "demo",
          }
        : {}),
    });
    currentHost = startProcess("host", "dotnet", [HOST_DLL], env);
    try {
      await waitForHealth(baseUrl, currentHost);
      let setupCode = "";
      if (!devNoAuth) {
        setupCode = setupCodeFrom(currentHost.capture.stdout);
      }
      if (currentHost.capture.stdout.includes(SECRET_VALUE)) {
        throw new Error("SW-0062: Host output printed the provider secret.");
      }
      const phaseEnv = cleanedHostEnv({
        SW0062_BASE_URL: baseUrl,
        SW0062_SCREENSHOTS: SCREENSHOTS,
        SW0062_SETUP_CODE: setupCode,
        SW0062_CREDENTIAL: CREDENTIAL,
        SW0062_SECRET_NAME: SECRET_NAME,
        SW0062_SECRET_VALUE: SECRET_VALUE,
        SW0062_ENDPOINT: `http://127.0.0.1:${providerPort}/v1/chat/completions`,
        SW0062_PROVIDER_PORT: String(providerPort),
      });
      const browser = await run(
        pythonCommand(),
        pythonArgs(["--phase", name]),
        { env: phaseEnv, timeout: 600_000 },
      );
      process.stdout.write(browser.stdout);
      process.stderr.write(browser.stderr);
      assertRun(browser, `${name} browser phase`);
    } finally {
      await stopProcess(currentHost, "Host");
      currentHost = undefined;
    }
  };

  try {
    await cluster.init();
    await cluster.start();
    for (const database of [
      "sw0062_pending",
      "sw0062_ready",
      "sw0062_skip",
      "sw0062_existing",
      "sw0062_devauth",
    ]) {
      await cluster.createDatabase(database);
    }

    provider = startProcess(
      "provider",
      process.execPath,
      [PROVIDER],
      cleanedHostEnv({ SW0062_PROVIDER_PORT: String(providerPort) }),
    );
    await new Promise((resolveWait) => setTimeout(resolveWait, 500));

    await runPhase({
      name: "pending",
      database: "sw0062_pending",
      route: false,
    });
    await runPhase({
      name: "ready",
      database: "sw0062_ready",
      route: true,
    });
    await runPhase({
      name: "skip",
      database: "sw0062_skip",
      route: true,
    });
    await runPhase({
      name: "existing",
      database: "sw0062_existing",
      route: true,
      seedExisting: true,
    });
    await runPhase({
      name: "devnoauth",
      database: "sw0062_devauth",
      route: true,
      devNoAuth: true,
    });

    await stopProcess(provider, "synthetic provider");
    provider = undefined;
    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0062: cluster did not report stopped after cleanup (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0062-browser-" });
    await rm(disposable, { recursive: true, force: true });
    cleaned = true;
    console.log("SW-0062: disposable cluster stopped and removed");
    console.log("SW-0062 browser checks passed.");
  } finally {
    if (!cleaned) {
      await stopProcess(currentHost, "Host");
      await stopProcess(provider, "synthetic provider");
      try {
        await cluster.stop();
      } catch (error) {
        console.error(
          `SW-0062: cleanup stop failed; leaving ${baseDir} for inspection: ${error.message}`,
        );
      }
    }
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
