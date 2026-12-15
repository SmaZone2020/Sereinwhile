// SW-0072 communication policy/local channel, richer reviewed Radar and
// authorization-backed workspace operations. Uses a disposable PostgreSQL
// cluster, loopback Radar HTTP fixture, local command fixture and real Host
// binary. No live/paid call, external network, real secret or Docker volume is
// used. Browser UI evidence is produced by verify.py in the browser phase.

import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { existsSync } from "node:fs";
import { mkdir, mkdtemp, readFile, rm, symlink, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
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
const CHECKS_PROJECT = join(HERE, "checks", "CommunicationChecks.csproj");
const COMMAND_FIXTURE = join(HERE, "command-fixture.mjs");
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");

const OWNER = "owner-sw0072";
const CREDENTIAL = "sw0072-owner-passphrase-SECRET";
const SECRET_NAME = "SEREINWHILE_SW0072_API_KEY";
const SECRET_VALUE = "sw0072-provider-secret-sentinel";
const PRIVATE_SENTINEL = "SW0072_PRIVATE_BODY_SENTINEL";
const DATABASES = {
  main: "sw0072_main",
  dev: "sw0072_dev",
  browser: "sw0072_browser",
};

const children = new Set();
const hostOutputs = [];
let cluster;
let baseDir;
let workDir;
let workspaceRootPath;
let browserWorkspacePath;
let revokeRootPath;
let commandsPath;
let radarFixture;
let radarFixturePort;
const radarRequests = { "/feed0.json": 0, "/feed1.json": 0 };

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

const sleep = (ms) => new Promise((resolveWait) => setTimeout(resolveWait, ms));

function track(child) {
  children.add(child);
  child.once("close", () => children.delete(child));
  return child;
}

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
    if (key.startsWith("SEREINWHILE_") || key.startsWith("SW0072_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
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
    SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE: "1000",
    SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE: "1000",
    ...overrides,
  });
}

function redactOutput(text) {
  let result = text;
  for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME, PRIVATE_SENTINEL]) {
    result = result.split(needle).join("[redacted]");
  }
  result = result.replace(/\b[0-9A-Fa-f]{32}\b/g, "[setup-code]");
  return result.slice(-3_000);
}

function startHost(database, port, env) {
  const child = track(spawn("dotnet", [HOST_DLL], {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  }));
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

async function waitFor(check, { timeoutMs = 20_000, intervalMs = 250, label = "condition" } = {}) {
  const deadline = Date.now() + timeoutMs;
  let lastError;
  while (Date.now() < deadline) {
    try {
      const value = await check();
      if (value) {
        return value;
      }
    } catch (error) {
      lastError = error;
    }
    await sleep(intervalMs);
  }
  throw new Error(`Timed out waiting for ${label}${lastError ? `: ${lastError.message}` : ""}`);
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

function managementAgentBody(agentId, commandId, name, budgetLimitUnits = 100_000) {
  return {
    agentId,
    commandId,
    name,
    budgetLimitUnits,
    provider: "synthetic",
    model: "fixture-model",
    secretKeyName: SECRET_NAME,
  };
}

async function createManagedAgent(host, cookie, origin, agentId, commandId, name) {
  const created = await request(host.baseUrl, "api/management/agents", {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: managementAgentBody(agentId, commandId, name),
  });
  assert(created.status === 200, `create Agent returned ${created.status}: ${created.text}`);
  return created.body;
}

async function setAutonomy(host, cookie, origin, agentId, expectedVersion, settings) {
  return request(host.baseUrl, `api/agents/${agentId}/autonomy`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: { expectedVersion, settings },
  });
}

function allOff(overrides = {}) {
  return {
    dreaming: false,
    cognitive: false,
    modelCognition: false,
    radar: false,
    worldWatch: false,
    toolCalling: false,
    memoryExtraction: false,
    ...overrides,
  };
}

async function getManagementAgent(host, cookie, agentId) {
  const result = await request(host.baseUrl, `api/management/agents/${agentId}`, {
    cookie: cookie.cookie,
  });
  assert(result.status === 200, `management agent detail returned ${result.status}: ${result.text}`);
  return result.body;
}

async function changeAgentStatus(host, cookie, origin, agentId, action, commandId) {
  const detail = await getManagementAgent(host, cookie, agentId);
  const result = await request(host.baseUrl, `api/management/agents/${agentId}/${action}`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { commandId, expectedVersion: detail.version },
  });
  assert(result.status === 200, `${action} Agent returned ${result.status}: ${result.text}`);
}

async function startRadarFixture() {
  radarFixturePort = await pickFreePort();
  const feed0 = {
    items: [
      {
        url: "https://127.0.0.1/f0-needle",
        title: "SW0072 feed0 needle must not be read",
        summary: "needle",
        date_published: "2020-01-01T00:00:00Z",
      },
    ],
  };
  const feed1 = {
    items: [
      {
        url: "https://127.0.0.1/f1-needle",
        title: "SW0072 feed1 needle release",
        summary: "needle evidence",
        date_published: "2020-01-01T00:00:00Z",
      },
      {
        url: "https://127.0.0.1/f1-hay",
        title: "SW0072 feed1 hay item",
        summary: "hay",
        date_published: "2020-01-01T00:00:00Z",
      },
      {
        url: "https://evil.example/f1-blocked",
        title: "SW0072 feed1 needle blocked host",
        summary: "needle blocked host",
        date_published: "2020-01-01T00:00:00Z",
      },
      {
        url: "https://127.0.0.1/f1-gamma",
        title: "SW0072 feed1 gamma item",
        summary: "gamma",
        date_published: "2020-01-01T00:00:00Z",
      },
      {
        url: "https://127.0.0.1/f1-delta",
        title: "SW0072 feed1 delta item",
        summary: "delta",
        date_published: "2020-01-01T00:00:00Z",
      },
      {
        url: "https://127.0.0.1/f1-epsilon",
        title: "SW0072 feed1 epsilon item",
        summary: "epsilon",
        date_published: "2020-01-01T00:00:00Z",
      },
    ],
  };
  radarFixture = createServer((req, res) => {
    const path = (req.url ?? "/").split("?")[0];
    if (path === "/feed0.json" || path === "/feed1.json") {
      radarRequests[path] = (radarRequests[path] ?? 0) + 1;
      res.writeHead(200, { "content-type": "application/json" });
      res.end(JSON.stringify(path === "/feed0.json" ? feed0 : feed1));
      return;
    }
    res.writeHead(404, { "content-type": "text/plain" });
    res.end("not found");
  });
  await new Promise((resolveListen) => radarFixture.listen(radarFixturePort, "127.0.0.1", resolveListen));
}

function radarEnv() {
  return {
    SEREINWHILE_RADAR_FEEDS:
      `http://127.0.0.1:${radarFixturePort}/feed0.json,http://127.0.0.1:${radarFixturePort}/feed1.json`,
    SEREINWHILE_RADAR_ALLOWED_HOSTS: "127.0.0.1",
    SEREINWHILE_RADAR_ALLOW_LOOPBACK: "1",
    SEREINWHILE_RADAR_INTERVAL_SECONDS: "1",
  };
}

function commMessage(overrides = {}) {
  return {
    messageId: randomUUID(),
    kind: "Discovery",
    title: "SW0072 local message",
    body: PRIVATE_SENTINEL,
    evidenceRefs: ["https://evidence.example/sw0072"],
    topic: "radar",
    dedupeKey: `dedupe-${randomUUID()}`,
    createdAt: new Date(Date.now() - 60_000).toISOString(),
    expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    score: {
      relevance: 1,
      novelty: 1,
      importance: 1,
      actionability: 1,
      timeliness: 1,
      confidence: 1,
      interruption: 0,
      redundancy: 0,
    },
    channel: "local-inbox",
    ...overrides,
  };
}

function policyBody(overrides = {}) {
  return {
    proactiveEnabled: true,
    timeZone: "UTC",
    quietStart: null,
    quietEnd: null,
    dailyLimit: 5,
    minimumIntervalMinutes: 0,
    minimumValue: 0.55,
    allowedChannels: ["local-inbox"],
    mutedTopics: ["noise"],
    ...overrides,
  };
}

async function putPolicy(host, cookie, origin, agentId, expectedVersion, overrides = {}) {
  return request(host.baseUrl, `api/agents/${agentId}/communication/policy`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: { expectedVersion, ...policyBody(overrides) },
  });
}

async function evaluate(host, cookie, origin, agentId, body) {
  return request(host.baseUrl, `api/agents/${agentId}/communication/evaluate`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body,
  });
}

async function workspaceOp(host, cookie, origin, agentId, body) {
  const base = typeof host === "string" ? host : host.baseUrl;
  return request(base, `api/agents/${agentId}/workspace/operations`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body,
  });
}

function assertDenied(response, code, label) {
  assert(
    response.status === 403 && response.body?.error === code,
    `${label}: expected 403 ${code}, got ${response.status} ${response.text.slice(0, 300)}`,
  );
}

async function phaseMain() {
  const database = DATABASES.main;
  const port = await pickFreePort();
  const fixturePort = radarFixturePort;
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    ...radarEnv(),
    SEREINWHILE_WORKSPACE_COMMANDS_FILE: commandsPath,
  }));
  let cookie;
  let origin;
  const agentA = randomUUID();
  const agentB = randomUUID();
  const pausedAgent = randomUUID();
  const revokedAgent = randomUUID();
  const auditAgent = randomUUID();
  let policyVersion = 0;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;

    // Migration 18 schema and audit categories.
    const migration = await psql(
      "SELECT version || ':' || name FROM sereinwhile.schema_migration WHERE version = 18",
      database,
    );
    assert(migration === "18:communication-workspace-radar", `migration 18 applied: ${migration}`);
    const tables = await psql(
      `SELECT count(*) FROM information_schema.tables
       WHERE table_schema = 'sereinwhile'
         AND table_name IN ('communication_policy','communication_evaluation',
                            'communication_receipt','local_notification',
                            'workspace_root','workspace_grant')`,
      database,
    );
    assert(tables === "6", `migration 18 creates six SW-0072 tables: ${tables}`);
    const columns = await psql(
      `SELECT count(*) FROM information_schema.columns
       WHERE table_schema = 'sereinwhile' AND table_name = 'radar_topic'
         AND column_name IN ('allowed_source_ids','search_terms','version')`,
      database,
    );
    assert(columns === "3", `radar_topic richer columns exist: ${columns}`);
    const auditCategories = await psql(
      `SELECT count(*) FROM pg_constraint
       WHERE conname = 'host_audit_event_category_ck'
         AND pg_get_constraintdef(oid) LIKE '%communication%'
         AND pg_get_constraintdef(oid) LIKE '%workspace%'`,
      database,
    );
    assert(auditCategories === "1", "host audit category constraint includes communication/workspace");
    pass("migration 18 tables, Radar columns and audit categories");

    await createManagedAgent(host, cookie, origin, agentA, "sw0072-create-a", "SW-0072 Agent A");
    await createManagedAgent(host, cookie, origin, agentB, "sw0072-create-b", "SW-0072 Agent B");
    await createManagedAgent(host, cookie, origin, pausedAgent, "sw0072-create-paused", "SW-0072 Paused");
    await createManagedAgent(host, cookie, origin, revokedAgent, "sw0072-create-revoked", "SW-0072 Revoked");
    await createManagedAgent(host, cookie, origin, auditAgent, "sw0072-create-audit", "SW-0072 Audit");
    await changeAgentStatus(host, cookie, origin, pausedAgent, "pause", "sw0072-pause-agent");
    await changeAgentStatus(host, cookie, origin, revokedAgent, "revoke", "sw0072-revoke-agent");

    // Unauthenticated routes fail closed with 401.
    for (const [method, path, body] of [
      ["GET", `api/agents/${agentA}/communication/policy`],
      ["PUT", `api/agents/${agentA}/communication/policy`, { expectedVersion: 0, ...policyBody() }],
      ["POST", `api/agents/${agentA}/communication/evaluate`, commMessage()],
      ["GET", `api/agents/${agentA}/communication/notifications`],
      ["GET", `api/agents/${agentA}/communication/evaluations`],
      ["GET", `api/agents/${agentA}/communication/receipts`],
      ["GET", "api/workspace/commands"],
      ["GET", "api/workspace/roots"],
      ["POST", "api/workspace/roots", {}],
      ["GET", `api/agents/${agentA}/workspace/grants`],
      ["POST", `api/agents/${agentA}/workspace/operations`, {}],
      ["GET", `api/agents/${agentA}/radar/topics`],
      ["GET", `api/agents/${agentA}/radar/sources`],
      ["PUT", `api/agents/${agentA}/radar/topics/${randomUUID()}`, {}],
    ]) {
      const response = await request(host.baseUrl, path, { method, body });
      assert(response.status === 401, `unauthenticated ${method} ${path} returned ${response.status}`);
    }
    pass("SW-0072 routes fail closed with 401 without owner auth");

    // Communication policy default/validation/version/audit.
    const defaultPolicy = await request(
      host.baseUrl,
      `api/agents/${agentA}/communication/policy`,
      { cookie: cookie.cookie },
    );
    assert(
      defaultPolicy.status === 200
        && defaultPolicy.body?.version === 0
        && defaultPolicy.body?.proactiveEnabled === false
        && defaultPolicy.body?.timeZone === "UTC"
        && defaultPolicy.body?.dailyLimit === 3
        && defaultPolicy.body?.minimumIntervalMinutes === 60
        && defaultPolicy.body?.minimumValue === 0.55
        && defaultPolicy.body?.allowedChannels?.length === 1
        && defaultPolicy.body.allowedChannels[0] === "local-inbox"
        && defaultPolicy.body?.supportedChannels?.length === 1
        && defaultPolicy.body.supportedChannels[0] === "local-inbox",
      `default communication policy: ${defaultPolicy.status} ${defaultPolicy.text}`,
    );

    const invalidPolicies = [
      policyBody({ timeZone: "Not/AZone" }),
      policyBody({ quietStart: "22:00", quietEnd: null }),
      policyBody({ quietStart: "22:00", quietEnd: "22:00" }),
      policyBody({ dailyLimit: -1 }),
      policyBody({ dailyLimit: 101 }),
      policyBody({ minimumIntervalMinutes: -1 }),
      policyBody({ minimumIntervalMinutes: 10_081 }),
      policyBody({ minimumValue: 1.1 }),
      policyBody({ allowedChannels: ["email"] }),
      policyBody({ allowedChannels: [] }),
      policyBody({ mutedTopics: Array.from({ length: 65 }, (_, i) => `topic-${i}`) }),
    ];
    for (const invalid of invalidPolicies) {
      const response = await request(host.baseUrl, `api/agents/${agentA}/communication/policy`, {
        method: "PUT",
        cookie: cookie.cookie,
        origin,
        body: { expectedVersion: 0, ...invalid },
      });
      assert(response.status === 400, `invalid policy accepted: ${response.status} ${response.text}`);
    }
    const unknownFieldPolicy = await request(host.baseUrl, `api/agents/${agentA}/communication/policy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: { expectedVersion: 0, ...policyBody(), ownerUserId: "attacker" },
    });
    assert(unknownFieldPolicy.status === 400, "policy DTO rejects unknown fields");

    const savedPolicy = await putPolicy(host, cookie, origin, agentA, 0, { dailyLimit: 5, minimumIntervalMinutes: 0 });
    assert(savedPolicy.status === 200 && savedPolicy.body?.version === 1,
      `policy save returned ${savedPolicy.status}: ${savedPolicy.text}`);
    policyVersion = 1;
    const stalePolicy = await putPolicy(host, cookie, origin, agentA, 0, { dailyLimit: 4 });
    assert(stalePolicy.status === 409 && stalePolicy.body?.error === "VersionConflict",
      `stale policy update rejected: ${stalePolicy.status} ${stalePolicy.text}`);

    // Default off evaluation decision has no delivery.
    const defaultOffAgent = agentB;
    const offEval = await evaluate(host, cookie, origin, defaultOffAgent, commMessage({ dedupeKey: "off-check" }));
    assert(offEval.status === 200 && offEval.body?.decision === "Inbox"
      && offEval.body?.reason === "proactive disabled" && offEval.body?.notification == null,
    `default-off evaluation: ${offEval.status} ${offEval.text}`);
    const offNotifications = await request(
      host.baseUrl,
      `api/agents/${defaultOffAgent}/communication/notifications`,
      { cookie: cookie.cookie },
    );
    assert(offNotifications.status === 200 && offNotifications.body?.notifications?.length === 0,
      "default-off evaluation stores no local notification");

    // Quiet hours covering current UTC time defer without delivery.
    const now = new Date();
    const quietStart = new Date(now.getTime() - 3_600_000).toISOString().slice(11, 16);
    const quietEnd = new Date(now.getTime() + 3_600_000).toISOString().slice(11, 16);
    const quietPolicy = await putPolicy(host, cookie, origin, agentA, policyVersion, {
      quietStart,
      quietEnd,
    });
    assert(quietPolicy.status === 200 && quietPolicy.body?.version === 2,
      `quiet policy save: ${quietPolicy.status} ${quietPolicy.text}`);
    policyVersion = 2;
    const quietEval = await evaluate(host, cookie, origin, agentA, commMessage({ dedupeKey: "quiet-check" }));
    assert(quietEval.status === 200 && quietEval.body?.decision === "Defer"
      && quietEval.body?.reason === "quiet hours"
      && quietEval.body?.deferUntil != null
      && new Date(quietEval.body.deferUntil).getTime() > Date.now(),
    `quiet hours evaluation defers: ${quietEval.status} ${quietEval.text}`);

    const limitedPolicy = await putPolicy(host, cookie, origin, agentA, policyVersion, {
      quietStart: null,
      quietEnd: null,
      dailyLimit: 1,
      minimumIntervalMinutes: 0,
      mutedTopics: ["noise"],
    });
    assert(limitedPolicy.status === 200 && limitedPolicy.body?.version === 3,
      `limited policy save: ${limitedPolicy.status} ${limitedPolicy.text}`);
    policyVersion = 3;

    const mutedEval = await evaluate(
      host,
      cookie,
      origin,
      agentA,
      commMessage({ dedupeKey: "muted-check", topic: "noise" }),
    );
    assert(mutedEval.status === 200 && mutedEval.body?.decision === "Suppress"
      && mutedEval.body?.reason === "muted topic",
    `muted topic suppresses: ${mutedEval.status} ${mutedEval.text}`);

    const lowEval = await evaluate(host, cookie, origin, agentA, commMessage({
      dedupeKey: "low-check",
      score: {
        relevance: 0.2, novelty: 0.2, importance: 0.2, actionability: 0.2,
        timeliness: 0.2, confidence: 0.2, interruption: 0.2, redundancy: 0.2,
      },
    }));
    assert(lowEval.status === 200 && lowEval.body?.decision === "Inbox"
      && lowEval.body?.reason === "below value threshold",
    `low value goes to Inbox: ${lowEval.status} ${lowEval.text}`);

    const expiredEval = await evaluate(host, cookie, origin, agentA, commMessage({
      dedupeKey: "expired-check",
      createdAt: new Date(Date.now() - 7_200_000).toISOString(),
      expiresAt: new Date(Date.now() - 3_600_000).toISOString(),
    }));
    assert(expiredEval.status === 200 && expiredEval.body?.decision === "Suppress"
      && expiredEval.body?.reason === "expired",
    `expired message suppresses: ${expiredEval.status} ${expiredEval.text}`);

    const channelEval = await evaluate(host, cookie, origin, agentA, commMessage({
      dedupeKey: "channel-check",
      channel: "email",
    }));
    assert(channelEval.status === 200 && channelEval.body?.decision === "Suppress"
      && channelEval.body?.reason === "channel not authorized",
    `unauthorized channel suppresses: ${channelEval.status} ${channelEval.text}`);

    // Eligible local delivery, receipt, notification read, dedupe and daily limit.
    const deliveryBody = commMessage({ dedupeKey: "deliver-check", title: "SW0072 local delivery" });
    const delivered = await evaluate(host, cookie, origin, agentA, deliveryBody);
    assert(delivered.status === 200 && delivered.body?.decision === "Send"
      && delivered.body?.reason === "eligible"
      && delivered.body?.notification?.channel === "local-inbox"
      && delivered.body?.notification?.status === "Delivered"
      && delivered.body?.notification?.receipt?.channel === "local-inbox"
      && delivered.body?.notification?.receipt?.status === "Delivered"
      && delivered.body?.notification?.receipt?.attempts === 1
      && delivered.body?.notification?.receipt?.policyVersion === "3",
    `eligible local delivery: ${delivered.status} ${delivered.text}`);
    const notificationId = delivered.body.notification.notificationId;
    assert(delivered.body.notification.body === PRIVATE_SENTINEL, "local notification stores message body for owner");

    const duplicateEval = await evaluate(host, cookie, origin, agentA, deliveryBody);
    assert(duplicateEval.status === 200 && duplicateEval.body?.decision === "Suppress"
      && duplicateEval.body?.reason === "duplicate" && duplicateEval.body?.notification == null,
    `duplicate suppresses delivery: ${duplicateEval.status} ${duplicateEval.text}`);

    const notifications = await request(
      host.baseUrl,
      `api/agents/${agentA}/communication/notifications`,
      { cookie: cookie.cookie },
    );
    assert(notifications.status === 200 && notifications.body?.notifications?.length === 1
      && notifications.body.notifications[0].notificationId === notificationId
      && notifications.body.notifications[0].status === "Delivered",
    `notifications list: ${notifications.status} ${notifications.text}`);
    const readNotification = await request(
      host.baseUrl,
      `api/agents/${agentA}/communication/notifications/${notificationId}/read`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(readNotification.status === 200 && readNotification.body?.status === "Read"
      && readNotification.body?.readAt != null,
    `notification mark read: ${readNotification.status} ${readNotification.text}`);

    const dailyLimitEval = await evaluate(host, cookie, origin, agentA, commMessage({ dedupeKey: "daily-check" }));
    assert(dailyLimitEval.status === 200 && dailyLimitEval.body?.decision === "Defer"
      && dailyLimitEval.body?.reason === "daily limit" && dailyLimitEval.body?.deferUntil != null,
    `daily limit defers: ${dailyLimitEval.status} ${dailyLimitEval.text}`);
    assert(Number.isFinite(new Date(dailyLimitEval.body.deferUntil).getTime()),
      "daily limit deferUntil is a timestamp");
    pass("communication policy default-off, quiet hours, limits, delivery, dedupe, notification read");

    const spacedPolicy = await putPolicy(host, cookie, origin, agentA, policyVersion, {
      dailyLimit: 5,
      minimumIntervalMinutes: 60,
      mutedTopics: ["noise"],
    });
    assert(spacedPolicy.status === 200 && spacedPolicy.body?.version === 4,
      `spaced policy save: ${spacedPolicy.status} ${spacedPolicy.text}`);
    policyVersion = 4;
    const intervalEval = await evaluate(host, cookie, origin, agentA, commMessage({ dedupeKey: "interval-check" }));
    assert(intervalEval.status === 200 && intervalEval.body?.decision === "Defer"
      && intervalEval.body?.reason === "minimum interval" && intervalEval.body?.deferUntil != null,
    `minimum interval defers: ${intervalEval.status} ${intervalEval.text}`);

    // Paused and revoked Agents never deliver even when their policy is enabled.
    for (const [targetAgent, label, expectedReason, prefix] of [
      [pausedAgent, "paused", "agent paused", "paused"],
      [revokedAgent, "revoked", "agent revoked", "revoked"],
    ]) {
      const enable = await putPolicy(host, cookie, origin, targetAgent, 0, {
        dailyLimit: 5,
        minimumIntervalMinutes: 0,
        mutedTopics: [],
      });
      assert(enable.status === 200, `${label} agent policy enabled: ${enable.status} ${enable.text}`);
      const blocked = await evaluate(host, cookie, origin, targetAgent, commMessage({ dedupeKey: `${prefix}-check` }));
      assert(blocked.status === 200 && blocked.body?.decision === "Suppress"
        && blocked.body?.reason === expectedReason && blocked.body?.notification == null,
      `${label} agent suppresses delivery: ${blocked.status} ${blocked.text}`);
      const notes = await request(
        host.baseUrl,
        `api/agents/${targetAgent}/communication/notifications`,
        { cookie: cookie.cookie },
      );
      assert(notes.status === 200 && notes.body?.notifications?.length === 0,
        `${label} agent stored no local notification`);
    }
    pass("minimum interval, paused/revoked Agent and unauthorized channel fail closed");

    // Evaluations/receipts/audit and audit fail-closed.
    const evaluations = await request(
      host.baseUrl,
      `api/agents/${agentA}/communication/evaluations?limit=50`,
      { cookie: cookie.cookie },
    );
    assert(evaluations.status === 200 && evaluations.body?.evaluations?.length >= 7,
      `evaluation list: ${evaluations.status} ${evaluations.text}`);
    const receipts = await request(
      host.baseUrl,
      `api/agents/${agentA}/communication/receipts`,
      { cookie: cookie.cookie },
    );
    assert(receipts.status === 200 && receipts.body?.receipts?.length === 1
      && receipts.body.receipts[0].messageId === deliveryBody.messageId
      && receipts.body.receipts[0].status === "Delivered",
    `receipt list: ${receipts.status} ${receipts.text}`);
    const commAudit = await request(
      host.baseUrl,
      "api/management/audit?category=communication&limit=200",
      { cookie: cookie.cookie },
    );
    assert(commAudit.status === 200
      && commAudit.body?.events?.some((event) => event.action === "communication.evaluate")
      && commAudit.body.events.some((event) => event.action === "communication.notification.read"),
    "communication evaluation/read audit rows recorded");
    const policyAudit = await request(
      host.baseUrl,
      "api/management/audit?category=management&limit=200",
      { cookie: cookie.cookie },
    );
    assert(policyAudit.status === 200
      && policyAudit.body?.events?.some((event) => event.action === "communication.policy.update"),
    "policy update audit row recorded");

    await psql("ALTER TABLE sereinwhile.host_audit_event RENAME TO host_audit_event_sw0072_bak", database);
    try {
      const auditPolicy = await putPolicy(host, cookie, origin, auditAgent, 0, { dailyLimit: 5 });
      assert(auditPolicy.status === 503 && auditPolicy.body?.error === "AuditUnavailable",
        `policy audit unavailable fail closed: ${auditPolicy.status} ${auditPolicy.text}`);
      const auditEval = await evaluate(host, cookie, origin, auditAgent, commMessage({ dedupeKey: "audit-down" }));
      // Default-off policy would still persist an evaluation; audit failure must stop before any write.
      assert(auditEval.status === 503 && auditEval.body?.error === "AuditUnavailable",
        `evaluation audit unavailable fail closed: ${auditEval.status} ${auditEval.text}`);
    } finally {
      await psql("ALTER TABLE sereinwhile.host_audit_event_sw0072_bak RENAME TO host_audit_event", database);
    }
    const auditDownRows = await psql(
      `SELECT (SELECT count(*) FROM sereinwhile.communication_policy WHERE agent_id = '${auditAgent}')
            + (SELECT count(*) FROM sereinwhile.communication_evaluation WHERE agent_id = '${auditAgent}')
            + (SELECT count(*) FROM sereinwhile.local_notification WHERE agent_id = '${auditAgent}')`,
      database,
    );
    assert(auditDownRows === "0", `audit unavailable wrote no communication rows: ${auditDownRows}`);
    pass("durable evaluations/receipts/audit and audit-unavailable fail closed");

    // ---- Workspace roots/grants/ops ----
    await mkdir(join(workspaceRootPath, "notes", "real"), { recursive: true });
    await mkdir(join(workspaceRootPath, "docs"), { recursive: true });
    await mkdir(join(workDir, "outside"), { recursive: true });
    await writeFile(join(workDir, "outside", "escape.txt"), "outside-secret-content", "utf8");
    await writeFile(join(workspaceRootPath, "notes", ".env"), "SW0072_SECRET=do-not-read", "utf8");
    await writeFile(join(workspaceRootPath, "notes", "real", "inside.txt"), "real inside", "utf8");
    await writeFile(join(workspaceRootPath, "notes", "blob.bin"), Buffer.from([0xff, 0x00, 0xfe, 0x41]));
    await writeFile(join(workspaceRootPath, "notes", "large.txt"), "L".repeat(70_000), "utf8");
    await writeFile(join(workspaceRootPath, "notes", "existing.txt"), "existing content", "utf8");
    const linkType = process.platform === "win32" ? "junction" : "dir";
    await symlink(join(workDir, "outside"), join(workspaceRootPath, "notes", "link-out"), linkType);
    await symlink(join(workspaceRootPath, "notes", "real"), join(workspaceRootPath, "notes", "link-in"), linkType);
    await mkdir(revokeRootPath, { recursive: true });
    await mkdir(join(revokeRootPath, "tmp"), { recursive: true });
    await writeFile(join(revokeRootPath, "tmp", "a.txt"), "revoke root content", "utf8");

    const unauthRoot = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-main",
        rootPath: workspaceRootPath,
        allowedPrefixes: ["notes", "docs"],
        allowedOperations: ["Read", "Write", "Execute"],
      },
    });
    assert(unauthRoot.status === 200 && unauthRoot.body?.root?.version === 1
      && unauthRoot.body.root.state === "Active",
    `register root: ${unauthRoot.status} ${unauthRoot.text}`);
    const duplicateRoot = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-main",
        rootPath: workspaceRootPath,
        allowedPrefixes: ["notes"],
        allowedOperations: ["Read"],
      },
    });
    assert(duplicateRoot.status === 409 && duplicateRoot.body?.error === "Conflict",
      `duplicate root rejected: ${duplicateRoot.status} ${duplicateRoot.text}`);
    const invalidRoot = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-bad",
        rootPath: join(workDir, "missing-root-dir"),
        allowedPrefixes: ["notes"],
        allowedOperations: ["Read"],
      },
    });
    assert(invalidRoot.status === 403 && invalidRoot.body?.error === "DeniedState",
      `missing root rejected: ${invalidRoot.status} ${invalidRoot.text}`);
    const fsRoot = process.platform === "win32"
      ? workspaceRootPath.slice(0, 3)
      : "/";
    const rootFs = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-fs",
        rootPath: fsRoot,
        allowedPrefixes: ["notes"],
        allowedOperations: ["Read"],
      },
    });
    assert(rootFs.status === 400 && rootFs.body?.error === "DeniedInvalid",
      `filesystem root rejected: ${rootFs.status} ${rootFs.text}`);
    const badOperationRoot = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-bad-op",
        rootPath: workspaceRootPath,
        allowedPrefixes: ["../escape"],
        allowedOperations: ["Read"],
      },
    });
    assert(badOperationRoot.status === 400, "invalid root prefix rejected");

    const revokeRoot = await request(host.baseUrl, "api/workspace/roots", {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        workspaceId: "ws-revoke",
        rootPath: revokeRootPath,
        allowedPrefixes: ["tmp"],
        allowedOperations: ["Read"],
      },
    });
    assert(revokeRoot.status === 200 && revokeRoot.body?.root?.version === 1, "second root registered");

    // Root update/lock state and version conflict.
    const lockRoot = await request(host.baseUrl, "api/workspace/roots/ws-main", {
      method: "PUT", cookie: cookie.cookie, origin,
      body: {
        expectedVersion: 1,
        allowedPrefixes: ["notes", "docs"],
        allowedOperations: ["Read", "Write", "Execute"],
        state: "Locked",
      },
    });
    assert(lockRoot.status === 200 && lockRoot.body?.root?.version === 2
      && lockRoot.body.root.state === "Locked",
    `root lock update: ${lockRoot.status} ${lockRoot.text}`);
    const staleRoot = await request(host.baseUrl, "api/workspace/roots/ws-main", {
      method: "PUT", cookie: cookie.cookie, origin,
      body: {
        expectedVersion: 1,
        allowedPrefixes: ["notes"],
        allowedOperations: ["Read"],
        state: "Active",
      },
    });
    assert(staleRoot.status === 409 && staleRoot.body?.error === "VersionConflict",
      "stale root update rejected");

    const grantReadId = randomUUID();
    const grantRWId = randomUUID();
    const grantExecId = randomUUID();
    const grantExpiredId = randomUUID();
    const grantRevokedId = randomUUID();
    const issueGrant = async (grantId, workspaceId, prefixes, operations, expiresAt) => request(
      host.baseUrl,
      `api/agents/${agentA}/workspace/grants`,
      {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: {
          grantId,
          workspaceId,
          relativePrefixes: prefixes,
          operations,
          ...(expiresAt ? { expiresAt } : {}),
        },
      },
    );

    const outsideGrant = await issueGrant(randomUUID(), "ws-main", ["src"], ["Read"]);
    assertDenied(outsideGrant, "DeniedScope", "grant outside root prefixes");
    const noRootGrant = await issueGrant(randomUUID(), "ws-missing", ["notes"], ["Read"]);
    assert(noRootGrant.status === 404 && noRootGrant.body?.error === "WorkspaceNotFound",
      `grant for missing root rejected: ${noRootGrant.status} ${noRootGrant.text}`);
    const badGrantOps = await issueGrant(randomUUID(), "ws-main", ["notes"], ["Delete"]);
    assert(badGrantOps.status === 400, "unknown grant operation rejected");

    const grantRead = await issueGrant(grantReadId, "ws-main", ["notes"], ["Read"]);
    assert(grantRead.status === 200 && grantRead.body?.grant?.version === 1,
      `issue read grant: ${grantRead.status} ${grantRead.text}`);
    const grantRW = await issueGrant(grantRWId, "ws-main", ["notes"], ["Read", "Write"]);
    assert(grantRW.status === 200, `issue read/write grant: ${grantRW.status} ${grantRW.text}`);
    const grantExec = await issueGrant(grantExecId, "ws-main", ["notes"], ["Read", "Write", "Execute"]);
    assert(grantExec.status === 200, `issue execute grant: ${grantExec.status} ${grantExec.text}`);
    const grantExpired = await issueGrant(
      grantExpiredId,
      "ws-main",
      ["notes"],
      ["Read"],
      new Date(Date.now() + 60_000).toISOString(),
    );
    assert(grantExpired.status === 200, `issue expiring grant: ${grantExpired.status} ${grantExpired.text}`);
    const grantRevoked = await issueGrant(grantRevokedId, "ws-main", ["notes"], ["Read"]);
    assert(grantRevoked.status === 200, `issue revocable grant: ${grantRevoked.status} ${grantRevoked.text}`);
    const revokeGrant = await request(
      host.baseUrl,
      `api/agents/${agentA}/workspace/grants/${grantRevokedId}/revoke`,
      { method: "POST", cookie: cookie.cookie, origin, body: { expectedVersion: 1 } },
    );
    assert(revokeGrant.status === 200 && revokeGrant.body?.grant?.version === 2
      && revokeGrant.body.grant.revokedAt != null,
    `grant revoke: ${revokeGrant.status} ${revokeGrant.text}`);
    await psql(
      `UPDATE sereinwhile.workspace_grant
       SET issued_at = now() - interval '2 hours', expires_at = now() - interval '1 minute'
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND grant_id = '${grantExpiredId}'`,
      database,
    );
    const revokeRootGrant = await issueGrant(randomUUID(), "ws-revoke", ["tmp"], ["Read"]);
    assert(revokeRootGrant.status === 200, "grant for revoke root issued");
    const revokeRootGrantId = revokeRootGrant.body.grant.grantId;
    const revokeRootResp = await request(host.baseUrl, "api/workspace/roots/ws-revoke/revoke", {
      method: "POST", cookie: cookie.cookie, origin, body: { expectedVersion: 1 },
    });
    assert(revokeRootResp.status === 200 && revokeRootResp.body?.root?.version === 2
      && revokeRootResp.body.root.revokedAt != null,
    `root revoke: ${revokeRootResp.status} ${revokeRootResp.text}`);
    const revokedRootOp = await workspaceOp(host, cookie, origin, agentA, {
      grantId: revokeRootGrantId,
      operation: "Read",
      relativePath: "tmp/a.txt",
    });
    assertDenied(revokedRootOp, "DeniedRevoked", "revoked root denies operations");

    // Locked root denies, then unlock restores.
    const lockedOp = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assertDenied(lockedOp, "DeniedState", "locked root denies operations");
    const activeRoot = await request(host.baseUrl, "api/workspace/roots/ws-main", {
      method: "PUT", cookie: cookie.cookie, origin,
      body: {
        expectedVersion: 2,
        allowedPrefixes: ["notes", "docs"],
        allowedOperations: ["Read", "Write", "Execute"],
        state: "Active",
      },
    });
    assert(activeRoot.status === 200 && activeRoot.body?.root?.version === 3,
      `root unlock: ${activeRoot.status} ${activeRoot.text}`);
    const missingRoot = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assert(missingRoot.status === 404 && missingRoot.body?.error === "WorkspaceNotFound",
      "missing file returns typed 404");

    // Real write/read/list/stat and hash guards.
    const write1 = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/hello.txt",
      content: "hello workspace v1",
    });
    assert(write1.status === 200 && write1.body?.created === true
      && write1.body?.sizeBytes === 18 && /^[0-9a-f]{64}$/.test(write1.body?.sha256 ?? ""),
    `workspace write: ${write1.status} ${write1.text}`);
    assert((await readFile(join(workspaceRootPath, "notes", "hello.txt"), "utf8")) === "hello workspace v1",
      "workspace write reached real disk");
    const read1 = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assert(read1.status === 200 && read1.body?.content === "hello workspace v1"
      && read1.body?.sha256 === write1.body.sha256,
    `workspace read: ${read1.status} ${read1.text}`);
    const stat1 = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Stat",
      relativePath: "notes/hello.txt",
    });
    assert(stat1.status === 200 && stat1.body?.kind === "file"
      && stat1.body?.sizeBytes === 18 && stat1.body?.sha256 === write1.body.sha256,
    `workspace stat: ${stat1.status} ${stat1.text}`);
    const list1 = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "List",
      relativePath: "notes",
    });
    assert(list1.status === 200
      && list1.body?.entries?.some((entry) => entry.name === "hello.txt")
      && list1.body.entries.some((entry) => entry.name === "real")
      && !list1.body.entries.some((entry) => entry.name === ".env")
      && !list1.body.entries.some((entry) => entry.name === "link-out")
      && !list1.body.entries.some((entry) => entry.name === "link-in"),
    `workspace list skips secrets/links: ${list1.status} ${list1.text}`);

    const overwriteNoHash = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/hello.txt",
      content: "hello workspace v2",
    });
    assert(overwriteNoHash.status === 409 && overwriteNoHash.body?.error === "WorkspaceHashRequired",
      `overwrite without hash rejected: ${overwriteNoHash.status} ${overwriteNoHash.text}`);
    const overwriteBadHash = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/hello.txt",
      content: "hello workspace v2",
      expectedSha256: "0".repeat(64),
    });
    assert(overwriteBadHash.status === 409 && overwriteBadHash.body?.error === "WorkspaceHashMismatch",
      `overwrite with wrong hash rejected: ${overwriteBadHash.status} ${overwriteBadHash.text}`);
    const overwrite = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/hello.txt",
      content: "hello workspace v2",
      expectedSha256: write1.body.sha256,
    });
    assert(overwrite.status === 200 && overwrite.body?.created === false
      && overwrite.body?.sha256 !== write1.body.sha256,
    `overwrite with matching hash: ${overwrite.status} ${overwrite.text}`);
    assert((await readFile(join(workspaceRootPath, "notes", "hello.txt"), "utf8")) === "hello workspace v2",
      "overwrite replaced real file");
    const createOnly = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/hello.txt",
      content: "should not write",
      createOnly: true,
    });
    assert(createOnly.status === 409 && createOnly.body?.error === "WorkspaceAlreadyExists",
      `createOnly existing rejected: ${createOnly.status} ${createOnly.text}`);

    // Operation/scope/revocation/expiry/owner/agent denials with no side effects.
    const writeDenied = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Write",
      relativePath: "notes/denied.txt",
      content: "nope",
    });
    assertDenied(writeDenied, "DeniedOperation", "read-only grant write");
    assert(!existsSync(join(workspaceRootPath, "notes", "denied.txt")), "denied write has no disk side effect");

    const noGrant = await workspaceOp(host, cookie, origin, agentA, {
      grantId: randomUUID(),
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assertDenied(noGrant, "DeniedNoGrant", "unknown grant");
    const wrongAgent = await workspaceOp(host, cookie, origin, agentB, {
      grantId: grantReadId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assertDenied(wrongAgent, "DeniedScope", "grant used by another Agent");
    const expiredGrantOp = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExpiredId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assertDenied(expiredGrantOp, "DeniedExpired", "expired grant");
    const revokedGrantOp = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRevokedId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assertDenied(revokedGrantOp, "DeniedRevoked", "revoked grant");

    for (const [label, relativePath, expected] of [
      ["traversal", "notes/../outside/escape.txt", ["DeniedInvalid", "DeniedEscape"]],
      ["absolute unix", "/etc/passwd", ["DeniedInvalid", "DeniedEscape"]],
      ["absolute windows", "C:\\Windows\\win.ini", ["DeniedInvalid", "DeniedEscape"]],
      ["control char", "notes/bad\u0001.txt", ["DeniedInvalid"]],
      ["backslash traversal", "notes\\..\\outside\\escape.txt", ["DeniedInvalid", "DeniedEscape"]],
      ["out of prefix", "docs/out.txt", ["DeniedEscape"]],
    ]) {
      const response = await workspaceOp(host, cookie, origin, agentA, {
        grantId: grantRWId,
        operation: "Read",
        relativePath,
      });
      assert(
        response.status === 403 && expected.includes(response.body?.error),
        `${label} path denied: ${response.status} ${response.text}`,
      );
    }
    const junctionRead = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Read",
      relativePath: "notes/link-out/escape.txt",
    });
    assertDenied(junctionRead, "DeniedEscape", "junction escaping root read");
    const junctionWrite = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/link-out/new.txt",
      content: "must not escape",
    });
    assertDenied(junctionWrite, "DeniedEscape", "junction escaping root write");
    assert(!existsSync(join(workDir, "outside", "new.txt")), "junction write created no outside file");
    const junctionList = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "List",
      relativePath: "notes/link-out",
    });
    assertDenied(junctionList, "DeniedEscape", "junction list denied");
    const inRootLink = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Read",
      relativePath: "notes/link-in/inside.txt",
    });
    assertDenied(inRootLink, "DeniedEscape", "any link in path denied");
    const secretRead = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Read",
      relativePath: "notes/.env",
    });
    assertDenied(secretRead, "DeniedSecretFile", "secret path denied");
    const binaryRead = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Read",
      relativePath: "notes/blob.bin",
    });
    assert(binaryRead.status === 400 && binaryRead.body?.error === "WorkspaceBinaryUnsupported",
      `binary read rejected: ${binaryRead.status} ${binaryRead.text}`);
    const largeRead = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Read",
      relativePath: "notes/large.txt",
    });
    assert(largeRead.status === 413 && largeRead.body?.error === "WorkspaceFileTooLarge",
      `large read rejected: ${largeRead.status} ${largeRead.text}`);
    const largeWrite = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantRWId,
      operation: "Write",
      relativePath: "notes/large-new.txt",
      content: "Z".repeat(70_000),
    });
    assert(largeWrite.status === 413 && largeWrite.body?.error === "WorkspaceFileTooLarge",
      `large write rejected: ${largeWrite.status} ${largeWrite.text}`);
    assert(!existsSync(join(workspaceRootPath, "notes", "large-new.txt")), "large write created no file");
    pass("workspace roots/grants/version/audit, real write/read/list/stat and hash guards");

    // Execute authorization path, allowlisted commands, caps and denials.
    const executeDenied = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantReadId,
      operation: "Execute",
      relativePath: "notes",
      command: "echo-ok",
      arguments: ["alpha"],
    });
    assertDenied(executeDenied, "DeniedOperation", "Execute denied without grant operation");
    const executed = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "echo-ok",
      arguments: ["alpha"],
    });
    assert(executed.status === 200 && executed.body?.exitCode === 0
      && executed.body?.timedOut === false && executed.body?.outputTruncated === false
      && executed.body.stdout.includes("ok")
      && executed.body.stdout.includes("cwd=notes")
      && executed.body.stdout.includes("args=alpha"),
    `authorized command execution: ${executed.status} ${executed.text}`);
    const badArgs = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "echo-ok",
      arguments: ["rm -rf"],
    });
    assert(badArgs.status === 400 && badArgs.body?.error === "WorkspaceInvalidArguments",
      `disallowed arguments rejected: ${badArgs.status} ${badArgs.text}`);
    const badCommand = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "cmd",
      arguments: [],
    });
    assertDenied(badCommand, "WorkspaceCommandNotAllowed", "unknown command denied");
    const badCwd = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "docs",
      command: "echo-ok",
      arguments: ["alpha"],
    });
    assertDenied(badCwd, "DeniedEscape", "execute cwd outside prefix denied");
    const linkCwd = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes/link-out",
      command: "echo-ok",
      arguments: ["alpha"],
    });
    assertDenied(linkCwd, "DeniedEscape", "execute cwd link denied");
    const timedOut = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "slow",
      arguments: [],
    });
    assert(timedOut.status === 200 && timedOut.body?.timedOut === true
      && timedOut.body?.exitCode == null,
    `slow command timed out: ${timedOut.status} ${timedOut.text}`);
    const flooded = await workspaceOp(host, cookie, origin, agentA, {
      grantId: grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "flood",
      arguments: [],
    });
    assert(flooded.status === 200 && flooded.body?.outputTruncated === true
      && flooded.body.stdout.length <= 256,
    `flood command output capped: ${flooded.status} ${flooded.text.slice(0, 200)}`);
    pass("workspace Execute authorization, allowlist, timeout/output caps and denials");

    // Workspace audit and audit-unavailable fail closed with no side effect.
    const workspaceAudit = await request(
      host.baseUrl,
      "api/management/audit?category=workspace&limit=200",
      { cookie: cookie.cookie },
    );
    const workspaceActions = new Set((workspaceAudit.body?.events ?? []).map((event) => event.action));
    assert(workspaceAudit.status === 200
      && workspaceActions.has("workspace.file.write")
      && workspaceActions.has("workspace.file.read")
      && workspaceActions.has("workspace.file.list")
      && workspaceActions.has("workspace.command.execute"),
    `workspace operations audited: ${[...workspaceActions].join(",")}`);
    const deniedAudit = workspaceAudit.body.events.some((event) => event.outcome === "Failed"
      && event.errorCode === "DeniedEscape");
    assert(deniedAudit, "denied workspace operations audited");

    await psql("ALTER TABLE sereinwhile.host_audit_event RENAME TO host_audit_event_sw0072_bak", database);
    try {
      const auditDownWrite = await workspaceOp(host, cookie, origin, agentA, {
        grantId: grantRWId,
        operation: "Write",
        relativePath: "notes/audit-down.txt",
        content: "must not write",
      });
      assert(auditDownWrite.status === 503 && auditDownWrite.body?.error === "AuditUnavailable",
        `workspace write fails closed without audit: ${auditDownWrite.status} ${auditDownWrite.text}`);
      assert(!existsSync(join(workspaceRootPath, "notes", "audit-down.txt")),
        "workspace audit failure created no file");
    } finally {
      await psql("ALTER TABLE sereinwhile.host_audit_event_sw0072_bak RENAME TO host_audit_event", database);
    }
    pass("workspace operations audited and audit-unavailable fail closed");

    // ---- Richer reviewed Radar + loopback fixture + gating ----
    const sources = await request(host.baseUrl, `api/agents/${agentA}/radar/sources`, {
      cookie: cookie.cookie,
    });
    assert(sources.status === 200 && sources.body?.sources?.length === 2
      && sources.body.sources[0].sourceId === "feed-0"
      && sources.body.sources[1].sourceId === "feed-1"
      && sources.body.sources.every((source) => source.sourceClass === "web-feed" && source.host === "127.0.0.1"),
    `radar source catalog: ${sources.status} ${sources.text}`);

    const future = new Date(Date.now() + 86_400_000).toISOString();
    const invalidRadar = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        question: "Invalid richer topic",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["bad id!"],
        searchTerms: ["ok"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: true,
      },
    });
    assert(invalidRadar.status === 400, "invalid radar source id rejected");
    const invalidTerms = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        question: "Invalid terms topic",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["x".repeat(65)],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: true,
      },
    });
    assert(invalidTerms.status === 400, "invalid radar search term rejected");

    const topic1Id = randomUUID();
    const topic1 = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        topicId: topic1Id,
        question: "Track needle evidence",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["needle"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        minConfidence: 0.5,
        optedIn: true,
      },
    });
    assert(topic1.status === 200 && topic1.body?.topic?.version === 1
      && topic1.body.topic.allowedSourceIds?.[0] === "feed-1"
      && topic1.body.topic.searchTerms?.[0] === "needle",
    `richer radar topic create: ${topic1.status} ${topic1.text}`);

    const updatedTopic = await request(host.baseUrl, `api/agents/${agentA}/radar/topics/${topic1Id}`, {
      method: "PUT", cookie: cookie.cookie, origin,
      body: {
        expectedVersion: 1,
        question: "Track needle evidence updated",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["needle"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        minConfidence: 0.6,
        optedIn: true,
      },
    });
    assert(updatedTopic.status === 200 && updatedTopic.body?.topic?.version === 2
      && updatedTopic.body.topic.minConfidence === 0.6,
    `radar topic update: ${updatedTopic.status} ${updatedTopic.text}`);
    const staleTopic = await request(host.baseUrl, `api/agents/${agentA}/radar/topics/${topic1Id}`, {
      method: "PUT", cookie: cookie.cookie, origin,
      body: {
        expectedVersion: 1,
        question: "stale",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["needle"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: true,
      },
    });
    assert(staleTopic.status === 409 && staleTopic.body?.error === "VersionConflict",
      `stale radar topic update rejected: ${staleTopic.status} ${staleTopic.text}`);
    const staleOptIn = await request(host.baseUrl, `api/agents/${agentA}/radar/topics/${topic1Id}/opted-in`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: { optedIn: false, expectedVersion: 1 },
    });
    assert(staleOptIn.status === 409 && staleOptIn.body?.error === "VersionConflict",
      `stale radar opt-in rejected: ${staleOptIn.status} ${staleOptIn.text}`);
    const optedIn = await request(host.baseUrl, `api/agents/${agentA}/radar/topics/${topic1Id}/opted-in`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: { optedIn: true, expectedVersion: 2 },
    });
    assert(optedIn.status === 200 && optedIn.body?.topic?.version === 3,
      `versioned radar opt-in: ${optedIn.status} ${optedIn.text}`);

    // Enable per-Agent radar autonomy for Available agentA.
    const enableRadar = await setAutonomy(host, cookie, origin, agentA, 0, allOff({ radar: true }));
    assert(enableRadar.status === 200 && enableRadar.body?.settings?.radar === true,
      `enable radar autonomy: ${enableRadar.status} ${enableRadar.text}`);
    const discovery1 = await waitFor(async () => {
      const result = await request(
        host.baseUrl,
        `api/agents/${agentA}/radar/discoveries?topicId=${topic1Id}`,
        { cookie: cookie.cookie },
      );
      return result.body?.discoveries?.length === 1 ? result.body.discoveries[0] : null;
    }, { timeoutMs: 20_000, label: "radar loopback discovery" });
    assert(discovery1.title === "SW0072 feed1 needle release"
      && discovery1.url === "https://127.0.0.1/f1-needle"
      && discovery1.sourceClass === "web-feed"
      && /^[0-9a-f]{64}$/.test(discovery1.contentHash),
    `radar discovery fields: ${JSON.stringify(discovery1)}`);
    assert((radarRequests["/feed0.json"] ?? 0) === 0,
      `unselected feed-0 was requested ${radarRequests["/feed0.json"]} times`);
    assert((radarRequests["/feed1.json"] ?? 0) >= 1, "selected feed-1 was read");
    assert(!JSON.stringify(discovery1).includes("blocked"), "unapproved host item was filtered");

    const radarAudit = await request(
      host.baseUrl,
      "api/management/audit?category=radar&limit=200",
      { cookie: cookie.cookie },
    );
    assert(radarAudit.status === 200
      && radarAudit.body?.events?.some((event) => event.action === "radar.topic.update"),
    "radar topic update audited");

    // Autonomy-off, opt-in-off and paused-agent gating.
    const disableRadar = await setAutonomy(host, cookie, origin, agentA, 1, allOff({ radar: false }));
    assert(disableRadar.status === 200, "radar autonomy disabled");
    const topic2Id = randomUUID();
    const topic2 = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        topicId: topic2Id,
        question: "Track gamma evidence",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["gamma"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: true,
      },
    });
    assert(topic2.status === 200, "topic2 created");
    const requestsBeforeOff = radarRequests["/feed1.json"];
    await sleep(2_500);
    const discoveriesOff = await psql(
      `SELECT count(*) FROM sereinwhile.radar_discovery
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND topic_id = '${topic2Id}'`,
      database,
    );
    assert(discoveriesOff === "0" && radarRequests["/feed1.json"] === requestsBeforeOff,
      "autonomy-off topic does not fetch or create discoveries");

    const enableRadar2 = await setAutonomy(host, cookie, origin, agentA, 2, allOff({ radar: true }));
    assert(enableRadar2.status === 200, "radar autonomy re-enabled");
    await waitFor(async () => {
      const result = await request(
        host.baseUrl,
        `api/agents/${agentA}/radar/discoveries?topicId=${topic2Id}`,
        { cookie: cookie.cookie },
      );
      return result.body?.discoveries?.length === 1;
    }, { timeoutMs: 20_000, label: "gamma discovery after autonomy enable" });

    // Opt-in off topic does not fetch.
    const topic3Id = randomUUID();
    const topic3 = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        topicId: topic3Id,
        question: "Track delta evidence",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["delta"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: false,
      },
    });
    assert(topic3.status === 200, "topic3 opt-out created");
    await sleep(2_500);
    const discoveriesOptOut = await psql(
      `SELECT count(*) FROM sereinwhile.radar_discovery
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND topic_id = '${topic3Id}'`,
      database,
    );
    assert(discoveriesOptOut === "0", "opted-out topic created no discovery");

    // Paused agent topic does not fetch.
    await changeAgentStatus(host, cookie, origin, agentA, "pause", "sw0072-pause-main");
    const topic4Id = randomUUID();
    const topic4 = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
      method: "POST", cookie: cookie.cookie, origin,
      body: {
        topicId: topic4Id,
        question: "Track epsilon evidence",
        allowedSourceClasses: ["web-feed"],
        allowedSourceIds: ["feed-1"],
        searchTerms: ["epsilon"],
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: future,
        optedIn: true,
      },
    });
    assert(topic4.status === 200, "topic4 paused agent created");
    const requestsBeforePaused = radarRequests["/feed1.json"];
    await sleep(2_500);
    const pausedDiscovery = await psql(
      `SELECT count(*) FROM sereinwhile.radar_discovery
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND topic_id = '${topic4Id}'`,
      database,
    );
    assert(pausedDiscovery === "0" && radarRequests["/feed1.json"] === requestsBeforePaused,
      "paused agent Radar topic does not fetch");
    await changeAgentStatus(host, cookie, origin, agentA, "resume", "sw0072-resume-main");
    pass("richer reviewed Radar source/search, per-topic version controls, loopback source and gating");

    // Store IDs needed after restart in env/global for phaseRestart.
    state.main = {
      database,
      cookie,
      origin,
      agentA,
      agentB,
      policyVersion,
      notificationId,
      deliveryMessageId: deliveryBody.messageId,
      topic1Id,
      discoveryId: discovery1.discoveryId,
      grantReadId,
      grantRWId,
      grantExecId,
    };
  } finally {
    await stopHost(host);
  }
}

const state = {};

async function phaseDevNoAuth() {
  const database = DATABASES.dev;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, { SEREINWHILE_DEV_NO_AUTH: "1" }));
  try {
    await waitForHealth(host);
    const roster = await request(host.baseUrl, "api/roster");
    assert(roster.status === 200 && Array.isArray(roster.body?.agents),
      "dev no-auth chat roster remains reachable");
    const fakeAgent = randomUUID();
    for (const [method, path, body] of [
      ["GET", `api/agents/${fakeAgent}/inbox`],
      ["POST", `api/agents/${fakeAgent}/inbox/${randomUUID()}/read`],
      ["GET", `api/agents/${fakeAgent}/communication/policy`],
      ["PUT", `api/agents/${fakeAgent}/communication/policy`, { expectedVersion: 0, ...policyBody() }],
      ["POST", `api/agents/${fakeAgent}/communication/evaluate`, commMessage()],
      ["GET", `api/agents/${fakeAgent}/communication/notifications`],
      ["GET", "api/workspace/commands"],
      ["GET", "api/workspace/roots"],
      ["POST", "api/workspace/roots", {}],
      ["POST", `api/agents/${fakeAgent}/workspace/operations`, {}],
      ["GET", `api/agents/${fakeAgent}/radar/topics`],
      ["GET", `api/agents/${fakeAgent}/radar/sources`],
      ["POST", `api/agents/${fakeAgent}/radar/topics`, {}],
    ]) {
      const denied = await request(host.baseUrl, path, { method, body });
      assert(denied.status === 403 && denied.body?.error === "ManagementRequiresOwnerAuth",
        `dev no-auth ${method} ${path} returned ${denied.status}: ${denied.text}`);
    }
    pass("dev no-auth preserves chat and fails closed 403 for SW-0072 management routes");
  } finally {
    await stopHost(host);
  }
}

async function phaseRestart() {
  const info = state.main;
  const database = info.database;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE: "1000",
    // No Radar env and no workspace command catalog: both stay fail-closed.
  }));
  try {
    await waitForHealth(host);
    const baseUrl = host.baseUrl;
    const restartOrigin = `http://127.0.0.1:${port}`;
    const me = await request(baseUrl, "api/auth/me", { cookie: info.cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "session persists across restart");

    const policy = await request(
      baseUrl,
      `api/agents/${info.agentA}/communication/policy`,
      { cookie: info.cookie.cookie },
    );
    assert(policy.status === 200 && policy.body?.version === info.policyVersion
      && policy.body?.proactiveEnabled === true && policy.body?.minimumIntervalMinutes === 60,
    `policy persists across restart: ${policy.status} ${policy.text}`);
    const notifications = await request(
      baseUrl,
      `api/agents/${info.agentA}/communication/notifications`,
      { cookie: info.cookie.cookie },
    );
    assert(notifications.status === 200 && notifications.body?.notifications?.length === 1
      && notifications.body.notifications[0].notificationId === info.notificationId
      && notifications.body.notifications[0].status === "Read",
    "local notification read state persists across restart");
    const receipts = await request(
      baseUrl,
      `api/agents/${info.agentA}/communication/receipts`,
      { cookie: info.cookie.cookie },
    );
    assert(receipts.status === 200 && receipts.body?.receipts?.length === 1
      && receipts.body.receipts[0].messageId === info.deliveryMessageId,
    "receipt persists across restart");

    const roots = await request(baseUrl, "api/workspace/roots", { cookie: info.cookie.cookie });
    assert(roots.status === 200 && roots.body?.roots?.some((root) => root.workspaceId === "ws-main"
      && root.version === 3 && root.state === "Active"),
    `workspace root persists: ${roots.status} ${roots.text}`);
    const grants = await request(
      baseUrl,
      `api/agents/${info.agentA}/workspace/grants`,
      { cookie: info.cookie.cookie },
    );
    assert(grants.status === 200 && grants.body?.grants?.some((grant) => grant.grantId === info.grantReadId),
      "workspace grant persists across restart");
    const readAfter = await workspaceOp(baseUrl, info.cookie, restartOrigin, info.agentA, {
      grantId: info.grantReadId,
      operation: "Read",
      relativePath: "notes/hello.txt",
    });
    assert(readAfter.status === 200 && readAfter.body?.content === "hello workspace v2",
      `workspace read after restart: ${readAfter.status} ${readAfter.text}`);
    const commands = await request(baseUrl, "api/workspace/commands", { cookie: info.cookie.cookie });
    assert(commands.status === 200 && commands.body?.commands?.length === 0,
      "unconfigured workspace commands list is empty after restart");
    const execUnavailable = await workspaceOp(baseUrl, info.cookie, restartOrigin, info.agentA, {
      grantId: info.grantExecId,
      operation: "Execute",
      relativePath: "notes",
      command: "echo-ok",
      arguments: ["alpha"],
    });
    assert(execUnavailable.status === 409 && execUnavailable.body?.error === "WorkspaceExecutionUnavailable",
      `execute unavailable without host command catalog: ${execUnavailable.status} ${execUnavailable.text}`);

    const topics = await request(
      baseUrl,
      `api/agents/${info.agentA}/radar/topics`,
      { cookie: info.cookie.cookie },
    );
    assert(topics.status === 200 && topics.body?.topics?.some((topic) => topic.topicId === info.topic1Id
      && topic.version === 3 && topic.allowedSourceIds?.[0] === "feed-1"
      && topic.searchTerms?.[0] === "needle"),
    "radar richer topic persists across restart");
    const discoveries = await request(
      baseUrl,
      `api/agents/${info.agentA}/radar/discoveries?topicId=${info.topic1Id}`,
      { cookie: info.cookie.cookie },
    );
    assert(discoveries.status === 200 && discoveries.body?.discoveries?.some((item) => item.discoveryId === info.discoveryId),
      "radar discovery persists across restart");
    const sources = await request(baseUrl, `api/agents/${info.agentA}/radar/sources`, {
      cookie: info.cookie.cookie,
    });
    assert(sources.status === 200 && sources.body?.sources?.length === 0,
      "radar source catalog is empty without Host feed env");

    // Without Host Radar env no new topic fetch occurs even with autonomy on.
    const requestsBefore = radarRequests["/feed1.json"];
    const noEnvTopicId = randomUUID();
    const noEnvTopic = await request(baseUrl, `api/agents/${info.agentA}/radar/topics`, {
      method: "POST", cookie: info.cookie.cookie, origin: restartOrigin,
      body: {
        topicId: noEnvTopicId,
        question: "No env radar topic",
        allowedSourceClasses: ["web-feed"],
        sourceIds: undefined,
        maxSources: 2,
        maxDiscoveries: 5,
        deadline: new Date(Date.now() + 86_400_000).toISOString(),
        optedIn: true,
      },
    });
    // Strict DTO rejects unknown sourceIds field; retry with valid fields.
    if (noEnvTopic.status === 400) {
      const retry = await request(baseUrl, `api/agents/${info.agentA}/radar/topics`, {
        method: "POST", cookie: info.cookie.cookie, origin: restartOrigin,
        body: {
          topicId: noEnvTopicId,
          question: "No env radar topic",
          allowedSourceClasses: ["web-feed"],
          maxSources: 2,
          maxDiscoveries: 5,
          deadline: new Date(Date.now() + 86_400_000).toISOString(),
          optedIn: true,
        },
      });
      assert(retry.status === 200, `no-env topic create: ${retry.status} ${retry.text}`);
    } else {
      assert(noEnvTopic.status === 200, `no-env topic create: ${noEnvTopic.status} ${noEnvTopic.text}`);
    }
    await sleep(2_500);
    const noEnvDiscoveries = await psql(
      `SELECT count(*) FROM sereinwhile.radar_discovery
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${info.agentA}' AND topic_id = '${noEnvTopicId}'`,
      database,
    );
    assert(noEnvDiscoveries === "0" && radarRequests["/feed1.json"] === requestsBefore,
      "Restart without Radar Host env keeps Radar loop off");
    pass("restart persistence and Host env opt-in gating for communication, Radar and workspace");
  } finally {
    await stopHost(host);
  }
}

async function scanSecrets() {
  for (const entry of hostOutputs) {
    const logs = entry.output();
    for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME, PRIVATE_SENTINEL]) {
      assert(!logs.includes(needle), `Host ${entry.database} output leaked '${needle}'`);
    }
  }
  const auditLeaks = await psql(
    `SELECT count(*) FROM sereinwhile.host_audit_event
     WHERE strpos(to_jsonb(host_audit_event)::text, '${PRIVATE_SENTINEL}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_VALUE}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_NAME}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${CREDENTIAL}') > 0`,
    DATABASES.main,
  );
  assert(auditLeaks === "0", `audit leaked ${auditLeaks} secret/private rows`);
  assert(!(await psql(
    `SELECT count(*) FROM sereinwhile.host_audit_event
     WHERE strpos(to_jsonb(host_audit_event)::text, '${workspaceRootPath.replace(/'/g, "''")}') > 0`,
    DATABASES.main,
  )).match(/^[1-9]/), "workspace audit does not store absolute root paths");
  pass("Host logs and audit contain no secrets, private message body or absolute workspace root");
}

async function phaseBrowser() {
  const database = DATABASES.browser;
  const port = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${port}/`;
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_WEB_ROOT: join(WEB, "dist"),
    SEREINWHILE_WORKSPACE_COMMANDS_FILE: commandsPath,
    SEREINWHILE_RADAR_FEEDS: "https://feeds.example.org/rss.xml",
  }));
  try {
    await waitForHealth(host);
    const setupCode = setupCodeFrom(host.output());
    const env = cleanedHostEnv({
      SW0072_BASE_URL: baseUrl,
      SW0072_SCREENSHOTS: SCREENSHOTS,
      SW0072_SETUP_CODE: setupCode,
      SW0072_CREDENTIAL: CREDENTIAL,
      SW0072_OWNER: OWNER,
      SW0072_WORKSPACE_ROOT: browserWorkspacePath,
    });
    const python = process.env.SW0072_PYTHON ?? "py";
    const args = python.toLowerCase().endsWith("py")
      ? ["-3", VERIFY, "--phase", "browser"]
      : [VERIFY, "--phase", "browser"];
    const browser = await run(python, args, { env, timeout: 900_000 });
    process.stdout.write(browser.stdout);
    process.stderr.write(browser.stderr);
    if (browser.timedOut || browser.code !== 0) {
      throw new Error(
        `SW-0072 browser phase failed (${browser.timedOut ? "timed out" : browser.code}):\n`
          + `${browser.stderr || browser.stdout || "no output"}`.slice(-3_000),
      );
    }
    if (host.output().includes(SECRET_VALUE) || host.output().includes(CREDENTIAL)) {
      throw new Error("browser Host output printed a secret");
    }
    pass("communication/Radar/workspace owner UI desktop/mobile light/dark/reduced-motion/zh-CN passed");
  } finally {
    await stopHost(host);
  }
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0072: running deterministic C# checks and building Host/Web");
  await runChecked(
    "dotnet",
    ["run", "--project", CHECKS_PROJECT, "-c", "Release"],
    undefined,
    "deterministic checks",
  );
  await runChecked("dotnet", ["build", HOST_PROJECT, "-c", "Release", "--nologo"], undefined, "Host build");
  await runChecked(process.execPath, npmArgs(["run", "build"]), { cwd: WEB }, "Web build");

  baseDir = await mkdtemp(join(tmpdir(), "sw0072-"));
  workDir = await mkdtemp(join(tmpdir(), "sw0072-files-"));
  assertDisposableDir(baseDir, { prefix: "sw0072-" });
  workspaceRootPath = join(workDir, "workspace-root");
  revokeRootPath = join(workDir, "revoke-root");
  browserWorkspacePath = join(workDir, "browser-workspace");
  await mkdir(join(browserWorkspacePath, "notes"), { recursive: true });
  await writeFile(join(browserWorkspacePath, "notes", "seed.txt"), "seed content", "utf8");
  commandsPath = join(workDir, "workspace-commands.json");
  await writeFile(
    commandsPath,
    JSON.stringify({
      commands: [
        {
          name: "echo-ok",
          executable: process.execPath,
          fixedArguments: [COMMAND_FIXTURE, "ok"],
          allowedArguments: ["alpha", "beta"],
          maxExecutionSeconds: 5,
          maxOutputBytes: 256,
        },
        {
          name: "slow",
          executable: process.execPath,
          fixedArguments: [COMMAND_FIXTURE, "slow"],
          allowedArguments: [],
          maxExecutionSeconds: 1,
          maxOutputBytes: 256,
        },
        {
          name: "flood",
          executable: process.execPath,
          fixedArguments: [COMMAND_FIXTURE, "flood"],
          allowedArguments: [],
          maxExecutionSeconds: 5,
          maxOutputBytes: 256,
        },
      ],
    }),
    "utf8",
  );
  cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await startRadarFixture();
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }
    await phaseMain();
    await phaseDevNoAuth();
    await phaseRestart();
    await scanSecrets();
    await phaseBrowser();

    await cluster.stop();
    started = false;
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0072: cluster did not report stopped (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0072-" });
    await rm(disposable, { recursive: true, force: true });
    const files = assertDisposableDir(workDir, { prefix: "sw0072-files-" });
    await rm(files, { recursive: true, force: true });
    console.log("SW-0072 communication, richer Radar, workspace and UI checks passed.");
  } finally {
    if (radarFixture) {
      await new Promise((resolveClose) => radarFixture.close(() => resolveClose()));
    }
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
        console.error(`SW-0072: cluster stop failed; leaving ${baseDir} for inspection: ${error.message}`);
      }
    }
    for (const dir of [workDir]) {
      if (dir) {
        try {
          await rm(dir, { recursive: true, force: true });
        } catch {
          // Best effort only.
        }
      }
    }
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
