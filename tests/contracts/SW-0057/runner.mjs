// SW-0057 owner-authenticated management, audit, rate limits and dependency health.
// Uses a disposable PostgreSQL cluster and the real built Host binary.
// No live provider, paid call, real credential, Docker volume or browser UI is
// used. Every child process and the cluster are stopped/removed in cleanup.

import { spawn } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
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
const UNIT_PROJECT = join(HERE, "OperationsChecks.csproj");
const MCP_SERVER = join(HERE, "mock-mcp-server.mjs");

const OWNER = "owner-sw0057";
const OTHER_OWNER = "owner-sw0057-other";
const SECRET_NAME = "SEREINWHILE_SW0057_API_KEY";
const SECRET_VALUE = "sw0057-provider-secret-sentinel";
const CREDENTIAL = "sw0057-owner-passphrase-SECRET";
const ENDPOINT = "http://127.0.0.1:1/v1/chat/completions";
const TOOL_SENTINEL = "tool-result-secret-sentinel";
const RADAR_SENTINEL = "radar-question-secret-sentinel";
const DATABASES = {
  main: "sw0057_main",
  dev: "sw0057_dev",
  rate: "sw0057_rate",
};

const children = new Set();
let cluster;
let baseDir;
let workDir;

function cleanedHostEnv(overrides = {}) {
  const env = sanitizedEnv();
  for (const key of Object.keys(env)) {
    if (key.startsWith("SEREINWHILE_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
}

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

function run(command, args, { env, cwd = ROOT, timeout = 300_000 } = {}) {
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
        + `${result.stderr || result.stdout || "no output"}`.slice(0, 2_000),
    );
  }
  return result;
}

function connectionString(database) {
  return `Host=127.0.0.1;Port=${cluster.port};Database=${database};`
    + `Username=${cluster.superuser};Password=${cluster.password};`
    + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
}

function hostEnv(database, port, overrides = {}) {
  return cleanedHostEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
    SEREINWHILE_PORT: String(port),
    SEREINWHILE_DEADLINE_SECONDS: "10",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
    ...overrides,
  });
}

function providerRouteEnv() {
  return {
    SEREINWHILE_PROVIDER: "synthetic",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: ENDPOINT,
    SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
    SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
    [SECRET_NAME]: SECRET_VALUE,
  };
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
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error(`Host did not become healthy: ${last}`);
}

function redactOutput(text) {
  let result = text;
  for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME]) {
    result = result.split(needle).join("[redacted]");
  }
  result = result.replace(/\b[0-9A-Fa-f]{32}\b/g, "[setup-code]");
  return result.slice(-2_000);
}

function setupCodeFrom(output) {
  const matches = output.match(/^[0-9A-F]{32}$/gm) ?? [];
  assert(matches.length === 1, `expected one printed setup code, found ${matches.length}`);
  return matches[0];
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
  const response = await fetch(`${baseUrl}${path}`, {
    method,
    headers: requestHeaders,
    body: body === undefined ? undefined : JSON.stringify(body),
    redirect: "error",
    signal: AbortSignal.timeout(30_000),
  });
  const text = await response.text();
  return {
    status: response.status,
    text,
    body: parseJson(text),
    headers: response.headers,
    setCookies: response.headers.getSetCookie?.() ?? [],
  };
}

function sessionCookieFrom(result) {
  const header = result.setCookies.find((value) => value.startsWith("sereinwhile_session="));
  assert(header, "the response did not set the owner session cookie");
  const value = header.slice("sereinwhile_session=".length).split(";")[0];
  return { header, value, cookie: `sereinwhile_session=${value}` };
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
    throw new Error(`psql failed:\n${result.stderr}`);
  }
  return result.stdout.trim();
}

async function scanDatabaseFor(database, needles) {
  const tables = (await psql(
    "SELECT table_name FROM information_schema.tables "
      + "WHERE table_schema = 'sereinwhile' AND table_type = 'BASE TABLE' "
      + "ORDER BY table_name",
    database,
  ))
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean);
  let total = 0;
  for (const table of tables) {
    for (const needle of needles) {
      assert(!needle.includes("'"), "test needles must not contain SQL quotes");
      const count = Number(
        await psql(
          `SELECT count(*) FROM sereinwhile."${table}" AS t `
            + `WHERE strpos(to_jsonb(t)::text, '${needle}') > 0`,
          database,
        ),
      );
      total += count;
    }
  }
  return total;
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

async function phaseMain() {
  const database = DATABASES.main;
  const mcpConfig = {
    servers: [
      {
        id: "mock",
        command: process.execPath,
        arguments: [MCP_SERVER],
        allowedTools: ["echo"],
        environmentVariables: process.env.SystemRoot ? { SystemRoot: process.env.SystemRoot } : {},
      },
    ],
  };
  const mcpConfigPath = join(workDir, "sw0057-mcp.json");
  await writeFile(mcpConfigPath, JSON.stringify(mcpConfig), "utf8");
  const port = await pickFreePort();
  const host = startHost(
    database,
    port,
    hostEnv(database, port, {
      ...providerRouteEnv(),
      SEREINWHILE_MCP_CONFIG_FILE: mcpConfigPath,
    }),
  );
  try {
    await waitForHealth(host);
    const health = await request(host.baseUrl, "api/health");
    assert(health.status === 200 && health.body?.status === "ok",
      "public liveness health contract is preserved");
    const migration = await psql(
      "SELECT version || ':' || name || ':' || length(checksum) "
        + "FROM sereinwhile.schema_migration WHERE version = 12",
      database,
    );
    assert(migration === "12:host-audit:64", `host audit migration is applied (${migration})`);
    const migrationCount = await psql("SELECT count(*) FROM sereinwhile.schema_migration", database);
    assert(migrationCount === "15", `tracked migration chain has 15 rows (${migrationCount})`);
    pass("host-audit migration 12 is applied and /api/health stays unchanged");

    const readiness = await request(host.baseUrl, "api/readiness");
    assert(readiness.status === 200 && readiness.body?.status === "ready",
      `healthy readiness returned ${readiness.status}: ${readiness.text}`);
    const checks = readiness.body.checks;
    assert(checks.database === true
      && checks.migrations === true
      && checks.providerRouteConfigured === true
      && checks.providerRouteValid === true
      && checks.providerSecretAvailable === true
      && checks.providerReady === true
      && checks.outbox === true
      && checks.loops.dreamingEnabled === false
      && checks.loops.cognitiveEnabled === false
      && checks.loops.radarEnabled === false
      && checks.loops.worldWatchEnabled === false,
    "readiness reports dependency booleans and default-off loops");
    for (const forbidden of [ENDPOINT, SECRET_NAME, SECRET_VALUE, cluster.password, "Host="]) {
      assert(!readiness.text.includes(forbidden), `readiness exposed '${forbidden}'`);
    }
    pass("public dependency-aware readiness reports booleans without secrets");

    for (const [method, path] of [
      ["GET", "api/management/agents"],
      ["GET", "api/management/audit"],
      ["GET", "api/management/stats"],
      ["POST", "api/management/agents"],
    ]) {
      const denied = await request(host.baseUrl, path, {
        method,
        body: method === "POST" ? { commandId: "anonymous" } : undefined,
      });
      assert(denied.status === 401 && denied.body?.error === "Unauthorized",
        `${method} ${path} without auth returned ${denied.status}`);
    }
    pass("management and stats routes reject unauthenticated requests");

    const { setupCode, cookie, origin } = await completeSetup(host, port);
    assert(!host.output().includes(CREDENTIAL) && !host.output().includes(SECRET_VALUE),
      "Host output contains no credential or provider secret");

    const wrongLogin = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin,
      body: { credential: "wrong-owner-passphrase" },
    });
    assert(wrongLogin.status === 401 && wrongLogin.body?.error === "InvalidCredentials",
      "wrong login returns InvalidCredentials");
    const login = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin,
      body: { credential: CREDENTIAL },
    });
    assert(login.status === 200, "owner login succeeds");
    const secondCookie = sessionCookieFrom(login);
    const logout = await request(host.baseUrl, "api/auth/logout", {
      method: "POST",
      cookie: secondCookie.cookie,
      origin,
    });
    assert(logout.status === 204, "owner logout succeeds");
    const revoked = await request(host.baseUrl, "api/auth/me", { cookie: secondCookie.cookie });
    assert(revoked.status === 401, "logged-out session is revoked");
    const stillValid = await request(host.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(stillValid.status === 200, "the original owner session remains valid");

    const empty = await request(host.baseUrl, "api/management/agents", { cookie: cookie.cookie });
    assert(empty.status === 200 && Array.isArray(empty.body?.agents) && empty.body.agents.length === 0,
      "authenticated management roster starts empty");

    const agentA = randomUUID();
    const createBody = {
      agentId: agentA,
      commandId: "create-a-1",
      name: "Managed Agent A",
      budgetLimitUnits: 500,
      provider: "synthetic",
      model: "fixture-model",
      secretKeyName: SECRET_NAME,
    };
    const created = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: createBody,
    });
    assert(created.status === 200, `create Agent returned ${created.status}: ${created.text}`);
    assert(created.body?.agentId === agentA
      && created.body?.name === "Managed Agent A"
      && created.body?.status === "Available"
      && created.body?.version === 2
      && created.body?.wasIdempotent === false
      && created.body?.provider === "synthetic"
      && created.body?.model === "fixture-model"
      && created.body?.grants?.length === 1
      && created.body.grants[0]?.capability === "model.completion"
      && created.body.grants[0]?.operation === "invoke"
      && created.body.grants[0]?.approvalMode === "PreApproved"
      && created.body.grants[0]?.revoked === false
      && created.body?.budgets?.length === 1
      && created.body.budgets[0]?.category === "UserInteraction"
      && created.body.budgets[0]?.limitUnits === 500,
    "created Agent has explicit basic grant and budget allocation");
    for (const forbidden of [SECRET_NAME, SECRET_VALUE, ENDPOINT, "secretKeyName"]) {
      assert(!created.text.includes(forbidden), `create response exposed '${forbidden}'`);
    }

    const replay = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: createBody,
    });
    assert(replay.status === 200
      && replay.body?.agentId === agentA
      && replay.body?.version === 2
      && replay.body?.wasIdempotent === true,
    "create command id is idempotent without duplicating the Agent");
    const conflict = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { ...createBody, name: "Different Name" },
    });
    assert(conflict.status === 409 && conflict.body?.error === "IdempotencyConflict",
      "reusing a command id with a different payload returns IdempotencyConflict");
    const listAfterA = await request(host.baseUrl, "api/management/agents", { cookie: cookie.cookie });
    assert(listAfterA.status === 200 && listAfterA.body?.agents?.length === 1,
      "idempotent replay creates exactly one Agent");

    const derived = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-b-1", budgetLimitUnits: 250 },
    });
    assert(derived.status === 200
      && typeof derived.body?.agentId === "string"
      && derived.body?.name === "Lvy Ma"
      && derived.body?.status === "Available"
      && derived.body?.budgets?.[0]?.limitUnits === 250,
    "create defaults to the Lvy Ma persona and host trusted route");
    const agentB = derived.body.agentId;
    const derivedReplay = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-b-1", budgetLimitUnits: 250 },
    });
    assert(derivedReplay.status === 200
      && derivedReplay.body?.agentId === agentB
      && derivedReplay.body?.wasIdempotent === true,
    "omitted AgentId derives a stable id for idempotent command replay");

    const mismatchKey = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        commandId: "create-bad-key",
        budgetLimitUnits: 10,
        provider: "synthetic",
        model: "fixture-model",
        secretKeyName: "OTHER_KEY",
      },
    });
    assert(mismatchKey.status === 400 && mismatchKey.body?.error === "ModelRouteMismatch",
      "mismatched secret key reference is rejected with ModelRouteMismatch");
    const partialModel = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-bad-partial", budgetLimitUnits: 10, provider: "synthetic" },
    });
    assert(partialModel.status === 400 && partialModel.body?.error === "InvalidRequest",
      "partial model selection is rejected");
    const ownerOverride = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-owner", budgetLimitUnits: 10, ownerUserId: "attacker" },
    });
    assert(ownerOverride.status === 400, "browser ownerUserId field is rejected");
    const endpointField = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-endpoint", budgetLimitUnits: 10, endpoint: ENDPOINT },
    });
    assert(endpointField.status === 400, "browser endpoint field is rejected");
    const missingBudget = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-no-budget" },
    });
    assert(missingBudget.status === 400, "explicit budget limit is required");
    const negativeBudget = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-neg-budget", budgetLimitUnits: -1 },
    });
    assert(negativeBudget.status === 400, "negative budget limit is rejected");
    const badCommand = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "bad command", budgetLimitUnits: 10 },
    });
    assert(badCommand.status === 400, "invalid command id is rejected");
    const listAfterInvalid = await request(host.baseUrl, "api/management/agents", { cookie: cookie.cookie });
    assert(listAfterInvalid.body?.agents?.length === 2, "invalid creates leave the roster unchanged");
    pass("owner-authenticated Agent creation, route matching, idempotency and input boundaries");

    const configured = await request(host.baseUrl, `api/management/agents/${agentA}/model`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: {
        commandId: "config-a-1",
        expectedVersion: 2,
        provider: "synthetic",
        model: "fixture-model",
        secretKeyName: SECRET_NAME,
      },
    });
    assert(configured.status === 200 && configured.body?.version === 3
      && configured.body?.wasIdempotent === false,
    "configure model bumps the optimistic version");
    const configuredReplay = await request(host.baseUrl, `api/management/agents/${agentA}/model`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: {
        commandId: "config-a-1",
        expectedVersion: 2,
        provider: "synthetic",
        model: "fixture-model",
        secretKeyName: SECRET_NAME,
      },
    });
    assert(configuredReplay.status === 200 && configuredReplay.body?.version === 3
      && configuredReplay.body?.wasIdempotent === true,
    "configure model replay is idempotent");
    const stale = await request(host.baseUrl, `api/management/agents/${agentA}/model`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "config-a-2", expectedVersion: 2 },
    });
    assert(stale.status === 409 && stale.body?.error === "VersionConflict",
      "stale expectedVersion returns VersionConflict");
    const badModel = await request(host.baseUrl, `api/management/agents/${agentA}/model`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: {
        commandId: "config-a-3",
        expectedVersion: 3,
        provider: "synthetic",
        model: "fixture-model",
        secretKeyName: "OTHER_KEY",
      },
    });
    assert(badModel.status === 400 && badModel.body?.error === "ModelRouteMismatch",
      "configure model must match the trusted route");

    const pauseWrong = await request(host.baseUrl, `api/management/agents/${agentA}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "pause-a-0", expectedVersion: 2 },
    });
    assert(pauseWrong.status === 409 && pauseWrong.body?.error === "VersionConflict",
      "pause uses expectedVersion optimistic guard");
    const paused = await request(host.baseUrl, `api/management/agents/${agentA}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "pause-a-1", expectedVersion: 3 },
    });
    assert(paused.status === 200 && paused.body?.status === "Paused" && paused.body?.version === 4,
      "pause transitions to Paused and bumps version");
    const pausedReplay = await request(host.baseUrl, `api/management/agents/${agentA}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "pause-a-1", expectedVersion: 3 },
    });
    assert(pausedReplay.status === 200 && pausedReplay.body?.version === 4
      && pausedReplay.body?.wasIdempotent === true,
    "pause replay is idempotent");
    const resumed = await request(host.baseUrl, `api/management/agents/${agentA}/resume`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "resume-a-1", expectedVersion: 4 },
    });
    assert(resumed.status === 200 && resumed.body?.status === "Available" && resumed.body?.version === 5,
      "resume transitions to Available and bumps version");
    const revokedAgent = await request(host.baseUrl, `api/management/agents/${agentA}/revoke`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "revoke-a-1", expectedVersion: 5 },
    });
    assert(revokedAgent.status === 200
      && revokedAgent.body?.status === "Revoked"
      && revokedAgent.body?.version === 6
      && revokedAgent.body?.grants?.every((grant) => grant.revoked === true),
    "revoke transitions to terminal Revoked and revokes grants");
    const configureRevoked = await request(host.baseUrl, `api/management/agents/${agentA}/model`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "config-a-4", expectedVersion: 6 },
    });
    assert(configureRevoked.status === 409 && configureRevoked.body?.error === "AgentRevoked",
      "configure model on a revoked Agent fails closed");
    const resumeRevoked = await request(host.baseUrl, `api/management/agents/${agentA}/resume`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "resume-a-2", expectedVersion: 6 },
    });
    assert(resumeRevoked.status === 409 && resumeRevoked.body?.error === "AgentRevoked",
      "resume on a revoked Agent fails closed");
    const unknownPause = await request(host.baseUrl, `api/management/agents/${randomUUID()}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "pause-missing", expectedVersion: 1 },
    });
    assert(unknownPause.status === 404 && unknownPause.body?.error === "AgentNotFound",
      `unknown Agent returns AgentNotFound: ${unknownPause.status} ${unknownPause.text}`);
    const detailA = await request(host.baseUrl, `api/management/agents/${agentA}`, {
      cookie: cookie.cookie,
    });
    assert(detailA.status === 200
      && detailA.body?.status === "Revoked"
      && detailA.body?.version === 6
      && detailA.body?.budgets?.[0]?.limitUnits === 500
      && detailA.body?.grants?.[0]?.revoked === true,
    "management detail exposes snapshot, grants and budget allocation");
    pass("configure model and pause/resume/revoke lifecycle with versions and idempotency");

    const taskId = randomUUID();
    const task = await request(host.baseUrl, `api/agents/${agentB}/tasks`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        taskId,
        title: "Tool audit task",
        steps: [{ stepId: "s1", description: "Echo text" }],
        deadline: new Date(Date.now() + 3_600_000).toISOString(),
        maxCheckpoints: 1,
      },
    });
    assert(task.status === 200, `task create returned ${task.status}: ${task.text}`);
    const started = await request(host.baseUrl, `api/agents/${agentB}/tasks/${taskId}/start`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
    });
    assert(started.status === 200 && started.body?.task?.state === "Running",
      `task start returned ${started.status}: ${started.text}`);
    const grant = await request(host.baseUrl, `api/agents/${agentB}/tool-grants`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        toolName: "mock:echo",
        resourcePrefix: "workspace/reports",
        class: "ReadOnly",
        expiresInSeconds: 3600,
      },
    });
    assert(grant.status === 200, `tool grant returned ${grant.status}: ${grant.text}`);
    const executed = await request(
      host.baseUrl,
      `api/agents/${agentB}/tasks/${taskId}/tools/execute`,
      {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: {
          toolName: "mock:echo",
          resource: "workspace/reports/q1.txt",
          class: "ReadOnly",
          arguments: { text: TOOL_SENTINEL },
        },
      },
    );
    assert(executed.status === 200
      && executed.body?.toolName === "mock:echo"
      && executed.body?.isError === false
      && executed.body?.content?.[0]?.text === TOOL_SENTINEL,
    `tool execution returned ${executed.status}: ${executed.text}`);
    const denied = await request(
      host.baseUrl,
      `api/agents/${agentB}/tasks/${taskId}/tools/execute`,
      {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: {
          toolName: "mock:echo",
          resource: "workspace/other/q1.txt",
          class: "ReadOnly",
          arguments: { text: TOOL_SENTINEL },
        },
      },
    );
    assert(denied.status === 403 && denied.body?.error === "GrantDenied",
      "tool execution outside the grant prefix is denied");
    pass("tool execution succeeds within the grant and is denied outside its scope");

    const topicId = randomUUID();
    const topic = await request(host.baseUrl, `api/agents/${agentB}/radar/topics`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        topicId,
        question: `Track releases ${RADAR_SENTINEL}`,
        allowedSourceClasses: ["web-feed"],
        maxSources: 1,
        maxDiscoveries: 1,
        deadline: new Date(Date.now() + 86_400_000).toISOString(),
        minConfidence: 0.5,
        optedIn: true,
        expiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      },
    });
    assert(topic.status === 200 && topic.body?.topic?.topicId === topicId
      && topic.body?.topic?.optedIn === true,
    `Radar topic create returned ${topic.status}: ${topic.text}`);
    const optedOut = await request(
      host.baseUrl,
      `api/agents/${agentB}/radar/topics/${topicId}/opted-in`,
      {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: { optedIn: false },
      },
    );
    assert(optedOut.status === 200 && optedOut.body?.topic?.optedIn === false,
      "Radar topic opt-in toggle succeeds");
    pass("Radar topic create and opt-in mutations execute normally");

    const tenant = ownerTenant(OWNER);
    const outboxEvents = [randomUUID(), randomUUID()];
    const otherAgent = randomUUID();
    await psql(
      `
      INSERT INTO sereinwhile.outbox
        (tenant_id, event_id, event_type, payload, occurred_at, processed, processed_at)
      VALUES
        ('${tenant}', '${outboxEvents[0]}', 'sw0057.stats', '{}'::jsonb, now(), true, now()),
        ('${tenant}', '${outboxEvents[1]}', 'sw0057.stats', '{}'::jsonb, now(), true, now());
      INSERT INTO sereinwhile.consumer_receipt
        (tenant_id, event_id, consumer_id, received_at)
      VALUES
        ('${tenant}', '${outboxEvents[0]}', 'sw0057-consumer', now()),
        ('${tenant}', '${outboxEvents[1]}', 'sw0057-consumer', now());
      INSERT INTO sereinwhile.projection_effect
        (tenant_id, event_id, consumer_id, effect_key, applied_at)
      VALUES
        ('${tenant}', '${outboxEvents[0]}', 'sw0057-consumer', 'effect-1', now()),
        ('${tenant}', '${outboxEvents[1]}', 'sw0057-consumer', 'effect-2', now());
      INSERT INTO sereinwhile.inbox_item
        (owner_user_id, agent_id, message_id, dedupe_key, kind, created_at,
         status, reason, updated_at, message_json, receipt_json)
      VALUES
        ('${OWNER}', '${agentB}', '${randomUUID()}', 'sw0057-inbox-q', 'Discovery', now(), 'Queued', NULL, now(), '{}'::jsonb, NULL),
        ('${OWNER}', '${agentB}', '${randomUUID()}', 'sw0057-inbox-df', 'Discovery', now(), 'Deferred', NULL, now(), '{}'::jsonb, NULL),
        ('${OWNER}', '${agentB}', '${randomUUID()}', 'sw0057-inbox-dl', 'Discovery', now(), 'Delivered', NULL, now(), '{}'::jsonb, NULL),
        ('${OWNER}', '${agentB}', '${randomUUID()}', 'sw0057-inbox-rd', 'Discovery', now(), 'Read', NULL, now(), '{}'::jsonb, NULL),
        ('${OWNER}', '${agentB}', '${randomUUID()}', 'sw0057-inbox-sp', 'Discovery', now(), 'Suppressed', NULL, now(), '{}'::jsonb, NULL),
        ('${OTHER_OWNER}', '${otherAgent}', '${randomUUID()}', 'sw0057-inbox-other', 'Discovery', now(), 'Read', NULL, now(), '{}'::jsonb, NULL);
      INSERT INTO sereinwhile.cognitive_state
        (owner_user_id, agent_id, version, focus, pending_reflections, updated_at)
      VALUES
        ('${OWNER}', '${agentB}', 1, 'focus', 0, now()),
        ('${OTHER_OWNER}', '${otherAgent}', 1, NULL, 0, now());
      INSERT INTO sereinwhile.cognitive_event
        (owner_user_id, agent_id, event_id, kind, summary, occurred_at, recorded_at)
      VALUES
        ('${OWNER}', '${agentB}', 'sw0057-event-1', 'ReflectionDue', 'summary', now(), now()),
        ('${OWNER}', '${agentB}', 'sw0057-event-2', 'ReflectionDue', 'summary', now(), now()),
        ('${OTHER_OWNER}', '${otherAgent}', 'sw0057-event-other', 'ReflectionDue', 'summary', now(), now());
      INSERT INTO sereinwhile.cognitive_commit
        (owner_user_id, agent_id, proposal_id, action, scope, expected_outcome, version, committed_at)
      VALUES
        ('${OWNER}', '${agentB}', 'proposal-1', 'Reflect', 'memory', 'summary', 1, now()),
        ('${OTHER_OWNER}', '${otherAgent}', 'proposal-other', 'Reflect', 'memory', 'summary', 1, now());
      INSERT INTO sereinwhile.host_audit_event
        (audit_id, owner_user_id, agent_id, occurred_at, category, action, outcome)
      VALUES
        ('audit-other-owner-hidden', '${OTHER_OWNER}', NULL, now(), 'management', 'agent.create', 'Succeeded');
      `,
      database,
    );
    const stats = await request(host.baseUrl, "api/management/stats", { cookie: cookie.cookie });
    assert(stats.status === 200, `stats returned ${stats.status}: ${stats.text}`);
    assert(stats.body?.outbox?.pending === 0
      && stats.body?.outbox?.processed === 2
      && stats.body?.outbox?.receipts === 2
      && stats.body?.outbox?.effects === 2
      && stats.body?.inbox?.total === 5
      && stats.body?.inbox?.queued === 1
      && stats.body?.inbox?.deferred === 1
      && stats.body?.inbox?.delivered === 1
      && stats.body?.inbox?.read === 1
      && stats.body?.inbox?.suppressed === 1
      && stats.body?.cognition?.agents === 1
      && stats.body?.cognition?.events === 2
      && stats.body?.cognition?.commits === 1
      && stats.body?.loops?.dreaming?.enabled === false
      && stats.body?.loops?.cognitive?.enabled === false
      && stats.body?.loops?.radar?.enabled === false
      && stats.body?.loops?.worldWatch?.enabled === false,
    `stats mismatch: ${stats.text}`);
    for (const forbidden of [ENDPOINT, SECRET_NAME, SECRET_VALUE, cluster.password, "Host="]) {
      assert(!stats.text.includes(forbidden), `stats exposed '${forbidden}'`);
    }
    pass("owner-authenticated operational stats are owner-scoped and secret-free");

    const audit = await request(host.baseUrl, "api/management/audit?limit=200", {
      cookie: cookie.cookie,
    });
    assert(audit.status === 200 && Array.isArray(audit.body?.events), `audit returned ${audit.status}`);
    const events = audit.body.events;
    assert(events.some((event) => event.category === "management"
      && event.action === "agent.create"
      && event.outcome === "Succeeded"
      && event.agentId === agentA),
    "audit records management create");
    assert(events.some((event) => event.category === "management"
      && event.action === "agent.configure_model"
      && event.outcome === "Succeeded"),
    "audit records management model configure");
    for (const action of ["agent.pause", "agent.resume", "agent.revoke"]) {
      assert(events.some((event) => event.category === "management"
        && event.action === action
        && event.outcome === "Succeeded"),
      `audit records ${action}`);
    }
    assert(events.some((event) => event.category === "tool"
      && event.action === "tool.execute"
      && event.targetId === "mock:echo"
      && event.resourcePrefix === "workspace/reports"
      && event.toolClass === "ReadOnly"
      && event.outcome === "Succeeded"),
    "audit records successful tool execution with effective name and grant prefix");
    assert(events.some((event) => event.category === "tool"
      && event.action === "tool.execute"
      && event.outcome === "Failed"
      && event.errorCode === "GrantDenied"),
    "audit records denied tool execution with a typed error");
    assert(events.some((event) => event.category === "radar"
      && event.action === "radar.topic.create"
      && event.outcome === "Succeeded"
      && event.targetId === topicId),
    "audit records Radar topic create");
    assert(events.some((event) => event.category === "radar"
      && event.action === "radar.topic.opt_in"
      && event.outcome === "Succeeded"
      && event.targetId === topicId),
    "audit records Radar opt-in changes");
    assert(events.some((event) => event.category === "auth"
      && event.action === "auth.setup"
      && event.outcome === "Succeeded"),
    "audit records owner setup success");
    assert(events.some((event) => event.category === "auth"
      && event.action === "auth.login"
      && event.outcome === "Failed"
      && event.errorCode === "InvalidCredentials")
      && events.some((event) => event.category === "auth"
        && event.action === "auth.login"
        && event.outcome === "Succeeded")
      && events.some((event) => event.category === "auth"
        && event.action === "auth.logout"
        && event.outcome === "Succeeded"),
    "audit records login success/failure and logout success");
    assert(!events.some((event) => event.auditId === "audit-other-owner-hidden"),
      "audit read is owner-scoped");
    for (const forbidden of [
      CREDENTIAL,
      SECRET_VALUE,
      SECRET_NAME,
      ENDPOINT,
      TOOL_SENTINEL,
      RADAR_SENTINEL,
      setupCode,
      cookie.value,
      secondCookie.value,
    ]) {
      assert(!audit.text.includes(forbidden), `audit response exposed '${forbidden}'`);
    }
    pass("owner-scoped audit trail records management, tool, Radar and auth outcomes");

    const page1 = await request(host.baseUrl, "api/management/audit?limit=2", {
      cookie: cookie.cookie,
    });
    assert(page1.status === 200 && page1.body?.events?.length === 2
      && typeof page1.body?.nextCursor === "string" && page1.body.nextCursor.length > 0,
    "audit pagination returns a bounded first page and cursor");
    const page2 = await request(
      host.baseUrl,
      `api/management/audit?limit=2&cursor=${encodeURIComponent(page1.body.nextCursor)}`,
      { cookie: cookie.cookie },
    );
    assert(page2.status === 200 && page2.body?.events?.length === 2
      && page2.body.events.every((event) => !page1.body.events.some((first) => first.auditId === event.auditId)),
    "audit cursor advances without duplicate records");
    const authOnly = await request(host.baseUrl, "api/management/audit?category=auth&limit=50", {
      cookie: cookie.cookie,
    });
    assert(authOnly.status === 200
      && authOnly.body.events.length > 0
      && authOnly.body.events.every((event) => event.category === "auth"),
    "audit category filter is applied");
    assert((await request(host.baseUrl, "api/management/audit?category=prompt", {
      cookie: cookie.cookie,
    })).status === 400, "unknown audit category is rejected");
    assert((await request(host.baseUrl, "api/management/audit?cursor=bad", {
      cookie: cookie.cookie,
    })).status === 400, "malformed audit cursor is rejected");
    assert((await request(host.baseUrl, "api/management/audit?limit=0", {
      cookie: cookie.cookie,
    })).status === 400, "zero audit limit is rejected");
    assert((await request(host.baseUrl, "api/management/audit?limit=201", {
      cookie: cookie.cookie,
    })).status === 400, "oversized audit limit is rejected");

    const auditLeaks = await psql(
      "SELECT count(*) FROM sereinwhile.host_audit_event AS t WHERE strpos(to_jsonb(t)::text, '"
        + TOOL_SENTINEL + "') > 0 OR strpos(to_jsonb(t)::text, '" + RADAR_SENTINEL + "') > 0 "
        + "OR strpos(to_jsonb(t)::text, '" + SECRET_VALUE + "') > 0 "
        + "OR strpos(to_jsonb(t)::text, '" + SECRET_NAME + "') > 0 "
        + "OR strpos(to_jsonb(t)::text, '" + ENDPOINT + "') > 0 "
        + "OR strpos(to_jsonb(t)::text, '" + CREDENTIAL + "') > 0",
      database,
    );
    assert(auditLeaks === "0", `host audit table leaked ${auditLeaks} secret/sentinel rows`);
    const dbLeaks = await scanDatabaseFor(database, [
      CREDENTIAL,
      SECRET_VALUE,
      setupCode,
      cookie.value,
      secondCookie.value,
    ]);
    assert(dbLeaks === 0, `database contains ${dbLeaks} plaintext secret/token rows`);
    pass("audit pagination, filters, owner scope and secret/prompt-free storage");

    await psql("DROP TABLE sereinwhile.host_audit_event", database);
    const deniedByAudit = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "create-c-no-audit", budgetLimitUnits: 10 },
    });
    assert(deniedByAudit.status === 503 && deniedByAudit.body?.error === "AuditUnavailable",
      `missing audit store should fail closed: ${deniedByAudit.status} ${deniedByAudit.text}`);
    const rosterAfterAuditFailure = await request(host.baseUrl, "api/management/agents", {
      cookie: cookie.cookie,
    });
    assert(rosterAfterAuditFailure.status === 200
      && rosterAfterAuditFailure.body?.agents?.length === 2,
    "management mutation failed closed when audit storage was unavailable");
    pass("management mutation fails closed when durable audit storage is unavailable");
  } finally {
    await stopHost(host);
  }
}

async function phaseDevNoAuthAndProviderPending() {
  const database = DATABASES.dev;
  const port = await pickFreePort();
  const host = startHost(
    database,
    port,
    hostEnv(database, port, { SEREINWHILE_DEV_NO_AUTH: "1" }),
  );
  try {
    await waitForHealth(host);
    const roster = await request(host.baseUrl, "api/roster");
    assert(roster.status === 200 && Array.isArray(roster.body?.agents),
      "dev no-auth chat roster remains reachable without auth");
    const readiness = await request(host.baseUrl, "api/readiness");
    assert(readiness.status === 503 && readiness.body?.status === "degraded",
      `provider-pending readiness returned ${readiness.status}: ${readiness.text}`);
    assert(readiness.body?.checks?.database === true
      && readiness.body?.checks?.migrations === true
      && readiness.body?.checks?.providerRouteConfigured === false
      && readiness.body?.checks?.providerRouteValid === false
      && readiness.body?.checks?.providerSecretAvailable === false
      && readiness.body?.checks?.providerReady === false
      && readiness.body?.checks?.outbox === true,
    "provider-pending readiness reports core dependencies healthy and provider degraded");
    for (const forbidden of [cluster.password, "Host=", SECRET_NAME, SECRET_VALUE]) {
      assert(!readiness.text.includes(forbidden), `readiness exposed '${forbidden}'`);
    }

    for (const [method, path, body] of [
      ["GET", "api/management/agents"],
      ["POST", "api/management/agents", { commandId: "dev-create", budgetLimitUnits: 10 }],
      ["GET", "api/management/audit"],
      ["GET", "api/management/stats"],
    ]) {
      const denied = await request(host.baseUrl, path, { method, body });
      assert(denied.status === 403 && denied.body?.error === "ManagementRequiresOwnerAuth",
        `dev no-auth ${method} ${path} returned ${denied.status}: ${denied.text}`);
    }
    const agents = await psql(
      `SELECT count(*) FROM sereinwhile.agent_instance WHERE owner_user_id = '${OWNER}'`,
      database,
    );
    assert(agents === "0", "dev no-auth management denial created no Agent");
    pass("dev no-auth preserves chat while management routes fail closed and readiness degrades");
  } finally {
    await stopHost(host);
  }
}

async function phaseRateLimit() {
  const database = DATABASES.rate;
  const port = await pickFreePort();
  const host = startHost(
    database,
    port,
    hostEnv(database, port, {
      ...providerRouteEnv(),
      SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE: "1",
    }),
  );
  try {
    await waitForHealth(host);
    const { cookie, origin } = await completeSetup(host, port);
    const first = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "rate-create-1", budgetLimitUnits: 100, name: "Rate One" },
    });
    assert(first.status === 200, `first limited management mutation returned ${first.status}`);
    const limited = await request(host.baseUrl, "api/management/agents", {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "rate-create-2", budgetLimitUnits: 100, name: "Rate Two" },
    });
    assert(limited.status === 429 && limited.body?.error === "TooManyRequests",
      `second management mutation should be rate limited: ${limited.status} ${limited.text}`);
    assert(/^\d+$/.test(limited.headers.get("retry-after") ?? ""),
      "rate-limited response includes numeric Retry-After");
    assert(Number(limited.headers.get("retry-after")) >= 1,
      "Retry-After is at least one second");
    const count = await psql(
      `SELECT count(*) FROM sereinwhile.agent_instance WHERE owner_user_id = '${OWNER}'`,
      database,
    );
    assert(count === "1", "rate-limited mutation created no Agent");
    const reads = await request(host.baseUrl, "api/management/agents", { cookie: cookie.cookie });
    assert(reads.status === 200 && reads.body?.agents?.length === 1,
      "management reads are not blocked by the mutation limit");
    pass("sensitive management mutation rate limit returns typed 429 with Retry-After");
  } finally {
    await stopHost(host);
  }
}

async function main() {
  const unit = await runChecked(
    "dotnet",
    ["run", "--project", UNIT_PROJECT, "-c", "Release"],
    {},
    "SW-0057 unit checks",
  );
  for (const line of unit.stdout.split(/\r?\n/)) {
    if (line.startsWith("PASS ") || line.startsWith("SW-0057 ")) {
      console.log(line);
    }
  }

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

  baseDir = await mkdtemp(join(tmpdir(), "sw0057-"));
  workDir = await mkdtemp(join(tmpdir(), "sw0057-files-"));
  assertDisposableDir(baseDir, { prefix: "sw0057-" });
  assertDisposableDir(workDir, { prefix: "sw0057-files-" });
  cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }

    await phaseMain();
    await phaseDevNoAuthAndProviderPending();
    await phaseRateLimit();

    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(`SW-0057: cluster did not report stopped (exit ${status.code}).`);
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0057-" });
    await rm(disposable, { recursive: true, force: true });
    console.log("SW-0057 management, audit, rate-limit and health checks passed.");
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
        console.error(`SW-0057: cluster stop failed: ${error.message}`);
      }
    }
    if (baseDir) {
      try {
        await rm(baseDir, { recursive: true, force: true });
      } catch (error) {
        console.error(`SW-0057: temp cleanup failed: ${error.message}`);
      }
    }
    if (workDir) {
      try {
        await rm(workDir, { recursive: true, force: true });
      } catch (error) {
        console.error(`SW-0057: work cleanup failed: ${error.message}`);
      }
    }
  }
}

main().catch((error) => {
  console.error(`SW-0057 failed: ${error instanceof Error ? error.stack ?? error.message : String(error)}`);
  process.exit(1);
});
