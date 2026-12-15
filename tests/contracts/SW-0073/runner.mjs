// SW-0073 browser accessibility, localization and performance/soak hardening.
// Deterministic runner: builds Web/Host, starts a disposable PostgreSQL cluster
// and loopback Host with the synthetic provider, runs a bounded API soak, and
// runs Playwright/Chromium checks against the real Host-served Web build.
// No external network, live/paid call, real secret, Docker volume or native
// shell is used.

import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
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
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");
const BUDGETS_PATH = join(ROOT, "config", "performance-budgets.json");

const OWNER = "owner-sw0073";
const CREDENTIAL = "sw0073-owner-passphrase-SECRET";
const SECRET_NAME = "SEREINWHILE_SW0073_API_KEY";
const SECRET_VALUE = "sw0073-provider-secret-sentinel";
const DATABASES = { soak: "sw0073_soak", browser: "sw0073_browser" };

const children = new Set();
const hostOutputs = [];
let cluster;
let baseDir;
let workspaceRootPath;

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

const sleep = (ms) => new Promise((resolveWait) => setTimeout(resolveWait, ms));

function npmArgs(args) {
  const candidates = [
    process.env.npm_execpath,
    join(dirname(process.execPath), "node_modules", "npm", "bin", "npm-cli.js"),
    join(dirname(process.execPath), "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
  ];
  const cli = candidates.find((value) => value?.endsWith(".js") && existsSync(value));
  return cli ? [cli, ...args] : args;
}

function cleanedHostEnv(overrides = {}) {
  const env = sanitizedEnv();
  for (const key of Object.keys(env)) {
    if (key.startsWith("SEREINWHILE_") || key.startsWith("SW0073_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
}

function run(command, args, { env, cwd = ROOT, timeout = 900_000 } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
      env: env ?? cleanedHostEnv(),
      cwd,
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

function connectionString(database) {
  return `Host=127.0.0.1;Port=${cluster.port};Database=${database};`
    + `Username=${cluster.superuser};Password=${cluster.password};`
    + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
}

function providerRouteEnv() {
  return {
    SEREINWHILE_PROVIDER: "synthetic",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: "http://127.0.0.1:9/v1/chat/completions",
    SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
    SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
    [SECRET_NAME]: SECRET_VALUE,
  };
}

function hostEnv(database, port, overrides = {}) {
  return cleanedHostEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
    SEREINWHILE_PORT: String(port),
    SEREINWHILE_DEADLINE_SECONDS: "15",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
    SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE: "1000",
    SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE: "1000",
    SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE: "1000",
    ...overrides,
  });
}

function redactOutput(text) {
  let result = text;
  for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME]) {
    result = result.split(needle).join("[redacted]");
  }
  result = result.replace(/\b[0-9A-Fa-f]{32}\b/g, "[setup-code]");
  return result.slice(-3_000);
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
  child.once("close", () => children.delete(child));
  const state = { stdout: "", stderr: "" };
  child.stdout.on("data", (chunk) => {
    state.stdout += chunk;
  });
  child.stderr.on("data", (chunk) => {
    state.stderr += chunk;
  });
  const output = () => state.stdout + state.stderr;
  hostOutputs.push({ database, output });
  return { child, state, output, baseUrl: `http://127.0.0.1:${port}/` };
}

async function stopHost(host) {
  if (!host || host.child.exitCode !== null) {
    return false;
  }
  return await new Promise((resolveWait) => {
    let done = false;
    const finish = (forced) => {
      if (!done) {
        done = true;
        clearTimeout(timer);
        resolveWait(forced);
      }
    };
    const timer = setTimeout(() => {
      try {
        host.child.kill("SIGKILL");
      } catch {
        // Already gone.
      }
      finish(true);
    }, 5_000);
    host.child.once("close", () => finish(false));
    try {
      host.child.kill();
    } catch {
      finish(true);
    }
  });
}

async function waitForHealth(host, timeoutMs = 90_000) {
  const deadline = Date.now() + timeoutMs;
  let last = "no response";
  while (Date.now() < deadline) {
    if (host.child.exitCode !== null) {
      throw new Error(
        `Host exited before becoming healthy (exit ${host.child.exitCode}).\n${redactOutput(host.output())}`,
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
    await sleep(250);
  }
  throw new Error(`Host did not become healthy: ${last}`);
}

function parseJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

async function request(baseUrl, path, { method = "GET", headers = {}, body, cookie, origin } = {}) {
  const requestHeaders = { ...headers };
  if (body !== undefined) {
    requestHeaders["content-type"] = "application/json";
  }
  if (cookie) {
    requestHeaders.cookie = cookie;
  }
  if (origin) {
    requestHeaders.origin = origin;
  }
  const started = performance.now();
  const response = await fetch(`${baseUrl}${path}`, {
    method,
    headers: requestHeaders,
    body: body === undefined ? undefined : JSON.stringify(body),
    redirect: "error",
    signal: AbortSignal.timeout(30_000),
  });
  const text = await response.text();
  const durationMs = performance.now() - started;
  return {
    status: response.status,
    text,
    body: parseJson(text),
    headers: response.headers,
    setCookies: response.headers.getSetCookie?.() ?? [],
    durationMs,
  };
}

function sessionCookieFrom(result) {
  const header = result.setCookies.find((value) => value.startsWith("sereinwhile_session="));
  assert(header, "the response did not set the owner session cookie");
  const value = header.slice("sereinwhile_session=".length).split(";")[0];
  return { header, value, cookie: `sereinwhile_session=${value}` };
}

async function psql(sql, database) {
  const args = [
    "-h", "127.0.0.1",
    "-p", String(cluster.port),
    "-U", cluster.superuser,
    "-d", database,
    "-v", "ON_ERROR_STOP=1",
    "-X", "-q", "-t", "-A",
    "-c", sql,
  ];
  const result = await run(
    cluster.pgBin.psql,
    args,
    { env: sanitizedEnv({ PGPASSWORD: cluster.password }), timeout: 60_000 },
  );
  if (result.code !== 0) {
    throw new Error(`psql failed:\n${result.stderr}`);
  }
  return result.stdout.trim();
}

function setupCodeFrom(output) {
  const matches = output.match(/^[0-9A-F]{32}$/gm) ?? [];
  assert(matches.length === 1, `expected one printed setup code, found ${matches.length}`);
  return matches[0];
}

async function completeSetup(host, port) {
  const setupCode = setupCodeFrom(host.output());
  const origin = `http://127.0.0.1:${port}`;
  const complete = await request(host.baseUrl, "api/setup/complete", {
    method: "POST",
    origin,
    body: { setupCode, credential: CREDENTIAL },
  });
  assert(complete.status === 200, `setup completion returned ${complete.status}: ${complete.text}`);
  const cookie = sessionCookieFrom(complete);
  return { setupCode, cookie, origin };
}

function percentile(values, fraction) {
  const sorted = [...values].sort((left, right) => left - right);
  const index = Math.min(sorted.length - 1, Math.ceil(sorted.length * fraction) - 1);
  return sorted[Math.max(0, index)];
}

async function phaseSoak(budgets) {
  const database = DATABASES.soak;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, providerRouteEnv()));
  try {
    await waitForHealth(host);
    const { cookie, origin } = await completeSetup(host, port);
    const created = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { name: "SW-0073 Soak Agent", budgetLimitUnits: 100_000 },
    });
    assert(created.status === 200 && created.body?.agentId, `first Agent create returned ${created.status}: ${created.text}`);
    const agentId = created.body.agentId;
    const iterations = budgets.soak.apiIterations;
    const durations = [];
    for (let index = 0; index < iterations; index += 1) {
      const calls = [
        ["agents", () => request(host.baseUrl, "api/management/agents", { cookie: cookie.cookie }), 200],
        ["facts", () => request(host.baseUrl, `api/agents/${agentId}/profile/facts`, { cookie: cookie.cookie }), 200],
        [
          "write",
          () => request(host.baseUrl, `api/agents/${agentId}/profile/facts/sw0073-soak`, {
            method: "PUT",
            cookie: cookie.cookie,
            origin,
            body: { value: `iteration-${index}`, source: "sw0073-soak" },
          }),
          200,
        ],
        ["stats", () => request(host.baseUrl, "api/management/stats", { cookie: cookie.cookie }), 200],
      ];
      for (const [label, call, expected] of calls) {
        const result = await call();
        assert(result.status === expected, `soak ${label} iteration ${index} returned ${result.status}: ${result.text.slice(0, 200)}`);
        assert(result.durationMs <= budgets.soak.maxApiResponseMs, `soak ${label} exceeded max response budget (${result.durationMs.toFixed(1)} ms)`);
        durations.push(result.durationMs);
      }
    }
    const rows = await psql(
      `SELECT count(*) FROM sereinwhile.profile_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}' AND fact_key = 'sw0073-soak'`,
      database,
    );
    assert(rows === "1", `soak profile_fact row count grew: ${rows}`);
    const p95 = percentile(durations, 0.95);
    const max = Math.max(...durations);
    assert(p95 <= budgets.soak.p95ApiResponseMs, `soak p95 ${p95.toFixed(1)} ms exceeds ${budgets.soak.p95ApiResponseMs} ms`);
    pass(
      `bounded API soak: ${iterations} iterations, ${durations.length} requests, p95 ${p95.toFixed(1)} ms, max ${max.toFixed(1)} ms, profile_fact rows ${rows}`,
    );
  } finally {
    await stopHost(host);
  }
}

async function phaseBrowser(budgets) {
  const database = DATABASES.browser;
  const port = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${port}/`;
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_WEB_ROOT: join(WEB, "dist"),
  }));
  try {
    await waitForHealth(host);
    const setupCode = setupCodeFrom(host.output());
    const env = cleanedHostEnv({
      SW0073_BASE_URL: baseUrl,
      SW0073_SCREENSHOTS: SCREENSHOTS,
      SW0073_SETUP_CODE: setupCode,
      SW0073_CREDENTIAL: CREDENTIAL,
      SW0073_OWNER: OWNER,
      SW0073_WORKSPACE_ROOT: workspaceRootPath,
      SW0073_BUDGETS: BUDGETS_PATH,
    });
    const python = process.env.SW0073_PYTHON ?? "py";
    const args = python.toLowerCase().endsWith("py")
      ? ["-3", VERIFY, "--phase", "browser"]
      : [VERIFY, "--phase", "browser"];
    const browser = await run(python, args, { env, timeout: 900_000 });
    process.stdout.write(browser.stdout);
    process.stderr.write(browser.stderr);
    if (browser.timedOut || browser.code !== 0) {
      throw new Error(
        `SW-0073 browser phase failed (${browser.timedOut ? "timed out" : browser.code}):\n`
          + `${browser.stderr || browser.stdout || "no output"}`.slice(-3_000),
      );
    }
    if (host.output().includes(SECRET_VALUE) || host.output().includes(CREDENTIAL)) {
      throw new Error("browser Host output printed a secret");
    }
    pass("browser accessibility, localization and performance checks passed");
  } finally {
    await stopHost(host);
  }
}

async function scanSecrets() {
  for (const entry of hostOutputs) {
    const logs = entry.output();
    for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME]) {
      assert(!logs.includes(needle), `Host ${entry.database} output leaked '${needle}'`);
    }
  }
  pass("Host logs contain no credential or provider secret");
}

async function main() {
  const budgets = JSON.parse(await readFile(BUDGETS_PATH, "utf8"));
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0073: building Host and Web production bundle");
  await runChecked("dotnet", ["build", HOST_PROJECT, "-c", "Release", "--nologo"], undefined, "Host build");
  await runChecked(process.execPath, npmArgs(["run", "build"]), { cwd: WEB }, "Web build");

  baseDir = await mkdtemp(join(tmpdir(), "sw0073-"));
  assertDisposableDir(baseDir, { prefix: "sw0073-" });
  workspaceRootPath = join(baseDir, "workspace");
  await mkdir(join(workspaceRootPath, "notes"), { recursive: true });
  await writeFile(join(workspaceRootPath, "notes", "seed.txt"), "sw0073 seed\n", "utf8");

  cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }
    await phaseSoak(budgets);
    await phaseBrowser(budgets);
    await scanSecrets();

    await cluster.stop();
    started = false;
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0073: cluster did not report stopped (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0073-" });
    await rm(disposable, { recursive: true, force: true });
    console.log("SW-0073 accessibility, localization, performance and soak checks passed.");
  } finally {
    for (const child of [...children]) {
      try {
        child.kill();
      } catch {
        // Already exited.
      }
    }
    if (started && cluster) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0073: cluster stop failed; leaving ${baseDir} for inspection: ${error.message}`);
      }
    }
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
