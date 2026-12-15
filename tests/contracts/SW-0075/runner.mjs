// SW-0075 opt-in model tool-calling and reviewed memory extraction.
// Uses a disposable PostgreSQL cluster, loopback synthetic provider, local mock
// MCP stdio fixture and real Host binary. No live/paid call, real secret, Docker
// volume or external network is used. Browser UI evidence is produced by
// verify.py in the browser phase.

import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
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
const PROVIDER = join(HERE, "synthetic-provider.mjs");
const MOCK_MCP = join(HERE, "mock-mcp-server.mjs");
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");

const OWNER = "owner-sw0075";
const CREDENTIAL = "sw0075-owner-passphrase-SECRET";
const SECRET_NAME = "SEREINWHILE_SW0075_API_KEY";
const SECRET_VALUE = "sw0075-provider-secret-sentinel";
const PRIVATE_SENTINEL = "PRIVATE_REASONING_SENTINEL";
const TOOL_OUTPUT_SENTINEL = "SW0075_TOOL_OUTPUT_SENTINEL";
const CANDIDATE_SENTINEL = "SW0075_CANDIDATE_GREEN_TEA";
const CHAT_REPLY_SENTINEL = "SW0075_CHAT_REPLY_SENTINEL";
const DATABASES = {
  api: "sw0075_api",
  noProvider: "sw0075_noprovider",
  dev: "sw0075_dev",
  tool: "sw0075_tool",
  memory: "sw0075_memory",
  browser: "sw0075_browser",
};

const children = new Set();
const hostOutputs = [];
let cluster;
let baseDir;
let workDir;
let providerPort;
let providerCapturePath;
let providerModePath;
let mcpConfigPath;
let mcpLogPath;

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
    if (key.startsWith("SEREINWHILE_") || key.startsWith("SW0075_")) {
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

function providerRouteEnv(port = providerPort, includeSecret = true) {
  const env = {
    SEREINWHILE_PROVIDER: "synthetic",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: `http://127.0.0.1:${port}/v1/chat/completions`,
    SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
    SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
  };
  if (includeSecret) {
    env[SECRET_NAME] = SECRET_VALUE;
  }
  return env;
}

function hostEnv(database, port, overrides = {}) {
  return cleanedHostEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
    SEREINWHILE_PORT: String(port),
    SEREINWHILE_DEADLINE_SECONDS: "15",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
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
  return {
    child,
    state,
    output,
    baseUrl: `http://127.0.0.1:${port}/`,
  };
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

async function startSyntheticProvider() {
  const child = track(spawn(process.execPath, [PROVIDER], {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env: cleanedHostEnv({
      SW0075_PROVIDER_PORT: String(providerPort),
      SW0075_PROVIDER_CAPTURE: providerCapturePath,
      SW0075_PROVIDER_MODE: providerModePath,
    }),
    cwd: ROOT,
  }));
  let output = "";
  child.stdout.on("data", (chunk) => {
    output += chunk;
  });
  child.stderr.on("data", (chunk) => {
    output += chunk;
  });
  const deadline = Date.now() + 15_000;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) {
      throw new Error(`Synthetic provider exited early (${child.exitCode}).\n${redactOutput(output)}`);
    }
    try {
      const response = await fetch(`http://127.0.0.1:${providerPort}/health`, {
        redirect: "error",
        signal: AbortSignal.timeout(1_000),
      });
      if (response.ok) {
        return child;
      }
    } catch {
      // Retry until deadline.
    }
    await sleep(150);
  }
  throw new Error(`Synthetic provider did not become healthy.\n${redactOutput(output)}`);
}

async function setProviderMode(mode) {
  await writeFile(providerModePath, mode, "utf8");
}

async function providerCapture() {
  try {
    return JSON.parse(await readFile(providerCapturePath, "utf8"));
  } catch {
    return { total: 0, chat: 0, tool: 0, memory: 0 };
  }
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
    "-X",
    "-q",
    "-t",
    "-A",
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

function managementAgentBody(agentId, commandId, name, budgetLimitUnits) {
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

async function createManagedAgent(host, cookie, origin, body) {
  const created = await request(host.baseUrl, "api/management/agents", {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body,
  });
  assert(created.status === 200, `create Agent returned ${created.status}: ${created.text}`);
  return created.body;
}

async function getAutonomy(host, cookie, agentId) {
  return request(host.baseUrl, `api/agents/${agentId}/autonomy`, { cookie: cookie.cookie });
}

async function putAutonomy(host, cookie, origin, agentId, expectedVersion, settings) {
  return request(host.baseUrl, `api/agents/${agentId}/autonomy`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: { expectedVersion, settings },
  });
}

async function getManagementAgent(host, cookie, agentId) {
  const result = await request(host.baseUrl, `api/management/agents/${agentId}`, {
    cookie: cookie.cookie,
  });
  assert(result.status === 200, `management agent detail returned ${result.status}: ${result.text}`);
  return result.body;
}

async function managementStatus(host, cookie, origin, agentId, action, commandId) {
  const detail = await getManagementAgent(host, cookie, agentId);
  const result = await request(host.baseUrl, `api/management/agents/${agentId}/${action}`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { commandId, expectedVersion: detail.version },
  });
  assert(result.status === 200, `${action} Agent returned ${result.status}: ${result.text}`);
  return result.body;
}

async function createTask(host, cookie, origin, agentId, title, { start = true } = {}) {
  const taskId = randomUUID();
  const created = await request(host.baseUrl, `api/agents/${agentId}/tasks`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      taskId,
      title,
      steps: [{ stepId: "step-1", description: "Complete the bounded fixture task." }],
      deadline: new Date(Date.now() + 3_600_000).toISOString(),
      maxCheckpoints: 1,
    },
  });
  assert(created.status === 200, `task create returned ${created.status}: ${created.text}`);
  if (start) {
    const started = await request(host.baseUrl, `api/agents/${agentId}/tasks/${taskId}/start`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
    });
    assert(started.status === 200, `task start returned ${started.status}: ${started.text}`);
  }
  return taskId;
}

async function issueGrant(host, cookie, origin, agentId, toolName, resourcePrefix, toolClass) {
  const result = await request(host.baseUrl, `api/agents/${agentId}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { toolName, resourcePrefix, class: toolClass, expiresInSeconds: 3600 },
  });
  assert(result.status === 200 && result.body?.grant?.grantId, `issue grant returned ${result.status}: ${result.text}`);
  return result.body.grant;
}

async function postToolRun(host, cookie, origin, agentId, taskId, commandId) {
  return request(host.baseUrl, `api/agents/${agentId}/tasks/${taskId}/tool-runs`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { commandId },
  });
}

async function getToolRun(host, cookie, agentId, runId) {
  return request(host.baseUrl, `api/agents/${agentId}/tool-runs/${runId}`, {
    cookie: cookie.cookie,
  });
}

async function mcpCalls() {
  try {
    const text = await readFile(mcpLogPath, "utf8");
    return text
      .split(/\r?\n/)
      .filter((line) => line.trim().length > 0)
      .map((line) => JSON.parse(line));
  } catch {
    return [];
  }
}

async function createConversation(host, cookie, origin, agentId) {
  const conversationId = randomUUID();
  const created = await request(host.baseUrl, `api/agents/${agentId}/conversations`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { conversationId, title: "SW-0075 fixture" },
  });
  assert(created.status === 200, `conversation create returned ${created.status}: ${created.text}`);
  return conversationId;
}

async function sendChat(host, cookie, origin, agentId, conversationId, text, key) {
  const messageId = randomUUID();
  const result = await request(host.baseUrl, `api/conversations/${conversationId}/messages`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { messageId, text, idempotencyKey: key },
  });
  assert(result.status === 200 && result.text.includes("\"type\":\"completed\""),
    `chat turn did not complete: ${result.status} ${result.text.slice(0, 500)}`);
  return messageId;
}

async function readConversation(host, cookie, conversationId) {
  const result = await request(host.baseUrl, `api/conversations/${conversationId}`, {
    cookie: cookie.cookie,
  });
  assert(result.status === 200, `conversation read returned ${result.status}: ${result.text}`);
  return result.body;
}

function seedCompletedTurnSql(agentId, prefix) {
  const conversationId = randomUUID();
  const userMessageId = randomUUID();
  const assistantMessageId = randomUUID();
  const turnId = randomUUID();
  const sql = `
    INSERT INTO sereinwhile.conversation
      (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
    VALUES ('${OWNER}', '${agentId}', '${conversationId}', '${prefix} seeded', now(), now());
    INSERT INTO sereinwhile.chat_message
      (owner_user_id, agent_id, conversation_id, message_id, role, content, created_at)
    VALUES
      ('${OWNER}', '${agentId}', '${conversationId}', '${userMessageId}', 'User', 'I prefer ${prefix} tea.', now()),
      ('${OWNER}', '${agentId}', '${conversationId}', '${assistantMessageId}', 'Assistant', 'Noted.', now());
    INSERT INTO sereinwhile.chat_turn
      (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
       user_message_id, assistant_message_id, status, error, reservation_id,
       reservation_retained, input_tokens, output_tokens, actual_units, created_at, updated_at)
    VALUES
      ('${turnId}', '${OWNER}', '${agentId}', '${conversationId}', 'seed-${prefix}',
       '${userMessageId}', '${assistantMessageId}', 'Completed', 'None', NULL,
       false, 20, 10, 40, now() + interval '2 seconds', now() + interval '2 seconds');
  `;
  return sql;
}

async function enableAgentForToolCalling(host, cookie, origin, agentId, commandId, name, budget = 100_000) {
  await createManagedAgent(host, cookie, origin, managementAgentBody(agentId, commandId, name, budget));
  const enabled = await putAutonomy(host, cookie, origin, agentId, 0, allOff({
    modelCognition: true,
    toolCalling: true,
  }));
  assert(enabled.status === 200 && enabled.body?.version === 1,
    `enable tool calling returned ${enabled.status}: ${enabled.text}`);
}

async function phaseApi() {
  const database = DATABASES.api;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, providerRouteEnv()));
  const agentA = randomUUID();
  let cookie;
  let origin;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;

    const migration = await psql(
      "SELECT version || ':' || name FROM sereinwhile.schema_migration WHERE version = 16",
      database,
    );
    assert(migration === "16:tool-memory-autonomy", `migration 16 is applied: ${migration}`);
    const columns = await psql(
      `SELECT count(*) FROM information_schema.columns
       WHERE table_schema = 'sereinwhile' AND table_name = 'agent_autonomy_setting'
         AND column_name IN ('tool_calling', 'memory_extraction')
         AND column_default = 'false'`,
      database,
    );
    assert(columns === "2", `new autonomy columns default false: ${columns}`);
    const tables = await psql(
      `SELECT count(*) FROM information_schema.tables
       WHERE table_schema = 'sereinwhile'
         AND table_name IN ('tool_call_run', 'memory_extraction_cycle', 'memory_extraction_candidate')`,
      database,
    );
    assert(tables === "3", `new durable tables exist: ${tables}`);

    await createManagedAgent(
      host, cookie, origin, managementAgentBody(agentA, "sw0075-api-create-a", "SW-0075 API Agent", 100_000),
    );
    const defaults = await getAutonomy(host, cookie, agentA);
    assert(defaults.status === 200
      && defaults.body?.version === 0
      && defaults.body?.settings?.dreaming === false
      && defaults.body?.settings?.cognitive === false
      && defaults.body?.settings?.modelCognition === false
      && defaults.body?.settings?.radar === false
      && defaults.body?.settings?.worldWatch === false
      && defaults.body?.settings?.toolCalling === false
      && defaults.body?.settings?.memoryExtraction === false
      && defaults.body?.modelCognitionPrerequisites?.ready === true,
    `autonomy defaults include new flags false: ${defaults.status} ${defaults.text}`);

    const unauthGet = await request(host.baseUrl, `api/agents/${agentA}/autonomy`);
    assert(unauthGet.status === 401 && unauthGet.body?.error === "Unauthorized",
      `unauthenticated autonomy GET fails closed: ${unauthGet.status}`);
    const unauthRoutes = [
      ["GET", `api/agents/${agentA}/memory/candidates`],
      ["DELETE", `api/agents/${agentA}/memory/candidates/${randomUUID()}`],
      ["POST", `api/agents/${agentA}/tasks/${randomUUID()}/tool-runs`, { commandId: "unauth" }],
      ["GET", `api/agents/${agentA}/tool-runs/${randomUUID()}`],
    ];
    for (const [method, path, body] of unauthRoutes) {
      const response = await request(host.baseUrl, path, { method, body });
      assert(response.status === 401, `unauthenticated ${method} ${path} returned ${response.status}`);
    }
    const unauthAccept = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${randomUUID()}/accept`,
      { method: "POST", origin },
    );
    assert(unauthAccept.status === 401 && unauthAccept.body?.error === "Unauthorized",
      `unauthenticated candidate accept fails closed: ${unauthAccept.status}`);

    const missingVersion = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT", cookie: cookie.cookie, origin, body: { settings: allOff() },
    });
    assert(missingVersion.status === 400 && missingVersion.body?.error === "InvalidRequest",
      `missing expectedVersion rejected: ${missingVersion.status}`);
    const partialSettings = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: { expectedVersion: 0, settings: { dreaming: true } },
    });
    assert(partialSettings.status === 400 && partialSettings.body?.error === "InvalidRequest",
      `incomplete settings rejected: ${partialSettings.status}`);
    const wrongOrigin = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin: "http://evil.example",
      body: { expectedVersion: 0, settings: allOff({ dreaming: true }) },
    });
    assert(wrongOrigin.status === 403 && wrongOrigin.body?.error === "OriginRejected",
      `cross-origin autonomy mutation rejected: ${wrongOrigin.status}`);

    const requiresModel = await putAutonomy(host, cookie, origin, agentA, 0, allOff({ toolCalling: true }));
    assert(requiresModel.status === 409 && requiresModel.body?.error === "ModelCognitionRequired",
      `toolCalling without modelCognition rejected: ${requiresModel.status} ${requiresModel.text}`);

    const memoryOnly = await putAutonomy(host, cookie, origin, agentA, 0, allOff({ memoryExtraction: true }));
    assert(memoryOnly.status === 200
      && memoryOnly.body?.version === 1
      && memoryOnly.body?.settings?.memoryExtraction === true
      && memoryOnly.body?.settings?.toolCalling === false,
    `memoryExtraction can be enabled without modelCognition: ${memoryOnly.status} ${memoryOnly.text}`);
    const conflict = await putAutonomy(host, cookie, origin, agentA, 0, allOff());
    assert(conflict.status === 409 && conflict.body?.error === "VersionConflict",
      `stale expectedVersion rejected: ${conflict.status}`);
    const unknown = await getAutonomy(host, cookie, randomUUID());
    assert(unknown.status === 404 && unknown.body?.error === "AgentNotFound",
      `unknown Agent autonomy returns 404: ${unknown.status}`);

    const otherOwner = "owner-sw0075-other";
    const otherAgent = randomUUID();
    await psql(
      `INSERT INTO sereinwhile.agent_instance
         (owner_user_id, agent_id, name, status, version, policy_version,
          model_provider, model_id, secret_key_name, created_at, updated_at)
       VALUES ('${otherOwner}', '${otherAgent}', 'Other Agent', 'Available', 1, 1,
          'synthetic', 'fixture-model', '${SECRET_NAME}', now(), now());
       INSERT INTO sereinwhile.agent_autonomy_setting
         (owner_user_id, agent_id, dreaming, cognitive, model_cognition, radar, world_watch,
          tool_calling, memory_extraction, version, created_at, updated_at)
       VALUES ('${otherOwner}', '${otherAgent}', true, true, true, true, true,
          true, true, 7, now(), now());`,
      database,
    );
    const isolated = await getAutonomy(host, cookie, agentA);
    assert(isolated.status === 200 && isolated.body?.version === 1
      && isolated.body?.settings?.memoryExtraction === true,
    "autonomy row for another owner is not visible");
    assert((await getAutonomy(host, cookie, otherAgent)).status === 404,
      "another owner's Agent is not reachable");

    // Host env gating: memory extraction flag is on, but no loop env is configured.
    const baseProvider = await providerCapture();
    const conversationId = await createConversation(host, cookie, origin, agentA);
    await sendChat(host, cookie, origin, agentA, conversationId, "Remember that I like green tea.", "sw0075-api-chat");
    await sleep(1_400);
    const afterChat = await providerCapture();
    assert(afterChat.chat === baseProvider.chat + 1
      && afterChat.memory === baseProvider.memory,
    `Host env off prevents automatic memory extraction: ${JSON.stringify(afterChat)}`);
    const noCycles = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    assert(noCycles === "0", `no extraction cycles without host env: ${noCycles}`);

    const enabledTool = await putAutonomy(host, cookie, origin, agentA, 1, allOff({
      modelCognition: true,
      toolCalling: true,
    }));
    assert(enabledTool.status === 200 && enabledTool.body?.version === 2
      && enabledTool.body?.settings?.modelCognition === true
      && enabledTool.body?.settings?.toolCalling === true
      && enabledTool.body?.settings?.memoryExtraction === false,
    `toolCalling can be enabled with modelCognition: ${enabledTool.status} ${enabledTool.text}`);
    const taskId = await createTask(host, cookie, origin, agentA, "Env off task");
    const envOffRun = await postToolRun(host, cookie, origin, agentA, taskId, "env-off-run");
    assert(envOffRun.status === 409 && envOffRun.body?.error === "HostToolCallingDisabled",
      `tool calling requires Host env opt-in: ${envOffRun.status} ${envOffRun.text}`);
    const afterEnvOff = await providerCapture();
    assert(afterEnvOff.tool === baseProvider.tool, "env-off tool run made no provider call");
    assert((await mcpCalls()).length === 0, "env-off tool run made no MCP call");

    const pausedAgent = randomUUID();
    const pausedCreated = await createManagedAgent(
      host, cookie, origin, managementAgentBody(pausedAgent, "sw0075-api-paused", "Paused New Flags", 100_000),
    );
    await request(host.baseUrl, `api/management/agents/${pausedAgent}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0075-api-pause", expectedVersion: pausedCreated.version },
    });
    const pausedSave = await putAutonomy(host, cookie, origin, pausedAgent, 0, allOff({ memoryExtraction: true }));
    assert(pausedSave.status === 200 && pausedSave.body?.status === "Paused"
      && pausedSave.body?.settings?.memoryExtraction === true,
    `paused Agent may store new flags: ${pausedSave.status} ${pausedSave.text}`);

    const candidatesEmpty = await request(host.baseUrl, `api/agents/${agentA}/memory/candidates`, {
      cookie: cookie.cookie,
    });
    assert(candidatesEmpty.status === 200 && Array.isArray(candidatesEmpty.body?.candidates)
      && candidatesEmpty.body.candidates.length === 0,
    `candidate list works with empty state: ${candidatesEmpty.status} ${candidatesEmpty.text}`);
    const badStatus = await request(host.baseUrl, `api/agents/${agentA}/memory/candidates?status=Bogus`, {
      cookie: cookie.cookie,
    });
    assert(badStatus.status === 400 && badStatus.body?.error === "InvalidRequest",
      `invalid candidate filter rejected: ${badStatus.status}`);
    const acceptMissing = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${randomUUID()}/accept`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(acceptMissing.status === 404 && acceptMissing.body?.error === "NotFound",
      `accept missing candidate returns 404: ${acceptMissing.status}`);

    const audit = await request(host.baseUrl, "api/management/audit?category=management&limit=200", {
      cookie: cookie.cookie,
    });
    assert(audit.status === 200 && Array.isArray(audit.body?.events), `audit returned ${audit.status}`);
    const events = audit.body.events;
    assert(events.some((event) => event.action === "autonomy.update"
      && event.outcome === "Failed" && event.errorCode === "ModelCognitionRequired"),
    "audit records ModelCognitionRequired");
    assert(events.some((event) => event.action === "autonomy.update" && event.outcome === "Succeeded"),
      "audit records successful autonomy update");
    const toolAudit = await request(host.baseUrl, "api/management/audit?category=tool&limit=200", {
      cookie: cookie.cookie,
    });
    assert(toolAudit.status === 200 && toolAudit.body?.events.some((event) =>
      event.action === "tool.model_run" && event.outcome === "Failed"
      && event.errorCode === "HostToolCallingDisabled"),
    "audit records HostToolCallingDisabled tool run");
    pass("migration 16, autonomy flags/defaults/prerequisites/auth/audit and env gating");
  } finally {
    await stopHost(host);
  }
}

async function phaseNoProvider() {
  const database = DATABASES.noProvider;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, providerRouteEnv(providerPort, false)));
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    const agentId = randomUUID();
    await createManagedAgent(
      host, setup.cookie, setup.origin, managementAgentBody(agentId, "sw0075-noprovider-create", "Pending Agent", 100_000),
    );
    const memory = await putAutonomy(host, setup.cookie, setup.origin, agentId, 0, allOff({ memoryExtraction: true }));
    assert(memory.status === 409 && memory.body?.error === "ProviderNotReady",
      `memoryExtraction enable rejected while provider pending: ${memory.status} ${memory.text}`);
    const tool = await putAutonomy(host, setup.cookie, setup.origin, agentId, 0, allOff({
      modelCognition: true,
      toolCalling: true,
    }));
    assert(tool.status === 409 && tool.body?.error === "ProviderNotReady",
      `toolCalling enable rejected while provider pending: ${tool.status} ${tool.text}`);
    const state = await getAutonomy(host, setup.cookie, agentId);
    assert(state.status === 200 && state.body?.version === 0,
      "provider-pending prerequisite failures do not mutate settings");
    const audit = await request(host.baseUrl, "api/management/audit?category=management&limit=50", {
      cookie: setup.cookie.cookie,
    });
    assert(audit.body.events.some((event) =>
      event.action === "autonomy.update" && event.outcome === "Failed" && event.errorCode === "ProviderNotReady"),
    "audit records ProviderNotReady for new flags");
    pass("new flags fail closed with ProviderNotReady while provider is pending");
  } finally {
    await stopHost(host);
  }
}

async function phaseDevNoAuth() {
  const database = DATABASES.dev;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, { SEREINWHILE_DEV_NO_AUTH: "1" }));
  try {
    await waitForHealth(host);
    const agentId = randomUUID();
    const taskId = randomUUID();
    const candidateId = randomUUID();
    const checks = [
      ["GET", `api/agents/${agentId}/autonomy`],
      ["PUT", `api/agents/${agentId}/autonomy`],
      ["GET", `api/agents/${agentId}/memory/candidates`],
      ["POST", `api/agents/${agentId}/memory/candidates/${candidateId}/accept`],
      ["POST", `api/agents/${agentId}/memory/candidates/${candidateId}/reject`],
      ["DELETE", `api/agents/${agentId}/memory/candidates/${candidateId}`],
      ["POST", `api/agents/${agentId}/tasks/${taskId}/tool-runs`],
      ["GET", `api/agents/${agentId}/tool-runs/${randomUUID()}`],
    ];
    for (const [method, path] of checks) {
      const body = method === "PUT"
        ? { expectedVersion: 0, settings: allOff({ memoryExtraction: true }) }
        : method === "POST" && path.endsWith("/tool-runs")
          ? { commandId: "dev-run" }
          : method === "POST"
            ? {}
            : undefined;
      const response = await request(host.baseUrl, path, { method, body });
      assert(response.status === 403 && response.body?.error === "ManagementRequiresOwnerAuth",
        `dev-no-auth ${method} ${path} returned ${response.status}: ${response.text}`);
    }
    pass("dev no-auth mode denies new management/candidate/tool-run routes with typed error");
  } finally {
    await stopHost(host);
  }
}

async function phaseToolCalling() {
  const database = DATABASES.tool;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_TOOL_CALLING: "1",
    SEREINWHILE_MCP_CONFIG_FILE: mcpConfigPath,
  }));
  let cookie;
  let origin;
  let agentA;
  let roRunId;
  let extRunId;
  let extTaskId;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;
    await setProviderMode("tool-readonly");

    agentA = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, agentA, "sw0075-tool-create-a", "Tool Agent A");
    const roGrant = await issueGrant(host, cookie, origin, agentA, "mock:echo", "docs", "ReadOnly");
    await issueGrant(host, cookie, origin, agentA, "mock:echo", "outbox", "External");
    await issueGrant(host, cookie, origin, agentA, "mock:echo", "notes", "Mutating");

    // Read-only tool with active grant executes automatically through the bounded path.
    const roTask = await createTask(host, cookie, origin, agentA, "Read-only tool task");
    const beforeRo = await providerCapture();
    const mcpBeforeRo = (await mcpCalls()).length;
    const roRun = await postToolRun(host, cookie, origin, agentA, roTask, "sw0075-ro-1");
    assert(roRun.status === 200 && roRun.body?.state === "Completed"
      && roRun.body?.stopReason === "Finished"
      && roRun.body?.errorCode == null
      && roRun.body?.steps?.length === 1
      && roRun.body.steps[0].action === "CallTool"
      && roRun.body.steps[0].toolName === "mock:echo"
      && roRun.body.steps[0].toolClass === "ReadOnly"
      && roRun.body.steps[0].outcome === "Succeeded",
    `read-only tool run completed: ${roRun.status} ${roRun.text}`);
    roRunId = roRun.body.runId;
    const afterRo = await providerCapture();
    assert(afterRo.tool === beforeRo.tool + 2,
      `read-only run made two bounded model calls: ${JSON.stringify(afterRo)}`);
    const roCalls = (await mcpCalls()).slice(mcpBeforeRo);
    assert(roCalls.length === 1 && roCalls[0].name === "echo"
      && roCalls[0].arguments?.text === TOOL_OUTPUT_SENTINEL,
    `read-only tool executed once with bounded arguments: ${JSON.stringify(roCalls)}`);
    const budgetAfter = await request(host.baseUrl, `api/agents/${agentA}/budget`, { cookie: cookie.cookie });
    assert(budgetAfter.status === 200
      && budgetAfter.body?.budget?.settledActualUnits === 80
      && budgetAfter.body?.budget?.reservedUnits === 0,
    `tool run settled two model calls through ledger: ${budgetAfter.status} ${budgetAfter.text}`);
    const ledger = await psql(
      `SELECT count(*) || '|' || coalesce(sum(actual_units), 0) || '|' || string_agg(DISTINCT state, ',')
       FROM sereinwhile.budget_reservation
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'
         AND idempotency_key LIKE 'toolrun:%'`,
      database,
    );
    assert(ledger === "2|80|Settled", `tool-run ledger rows are settled: ${ledger}`);
    const persistedRun = await psql(
      `SELECT count(*) FROM sereinwhile.tool_call_run
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND run_id = '${roRunId}'
         AND strpos(to_jsonb(tool_call_run)::text, '${TOOL_OUTPUT_SENTINEL}') > 0`,
      database,
    );
    assert(persistedRun === "0", "run state does not persist tool arguments/results");

    const replay = await postToolRun(host, cookie, origin, agentA, roTask, "sw0075-ro-1");
    assert(replay.status === 200 && replay.body?.runId === roRunId
      && replay.body?.state === "Completed",
    `same commandId replays stored run: ${replay.status} ${replay.text}`);
    assert((await providerCapture()).tool === afterRo.tool, "idempotent replay made no provider call");
    assert((await mcpCalls()).length === mcpBeforeRo + 1, "idempotent replay made no tool call");
    const fetchedRun = await getToolRun(host, cookie, agentA, roRunId);
    assert(fetchedRun.status === 200 && fetchedRun.body?.runId === roRunId,
      `run state is readable by owner: ${fetchedRun.status} ${fetchedRun.text}`);
    const roTask2 = await createTask(host, cookie, origin, agentA, "Other task");
    const conflict = await postToolRun(host, cookie, origin, agentA, roTask2, "sw0075-ro-1");
    assert(conflict.status === 409 && conflict.body?.error === "IdempotencyConflict",
      `commandId reuse for another task conflicts: ${conflict.status} ${conflict.text}`);

    // Task ownership and running-state preflight.
    const createdOnly = await createTask(host, cookie, origin, agentA, "Created task", { start: false });
    const beforePreflight = await providerCapture();
    const missingTask = await postToolRun(host, cookie, origin, agentA, randomUUID(), "sw0075-missing-task");
    assert(missingTask.status === 404 && missingTask.body?.error === "TaskNotFound",
      `missing task fails closed: ${missingTask.status} ${missingTask.text}`);
    const notRunning = await postToolRun(host, cookie, origin, agentA, createdOnly, "sw0075-created-task");
    assert(notRunning.status === 409 && notRunning.body?.error === "TaskNotRunning",
      `created task fails closed: ${notRunning.status} ${notRunning.text}`);
    const wrongOwnerAgent = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, wrongOwnerAgent, "sw0075-tool-create-b", "Tool Agent B");
    const wrongTask = await postToolRun(host, cookie, origin, wrongOwnerAgent, roTask, "sw0075-wrong-task");
    assert(wrongTask.status === 404 && wrongTask.body?.error === "TaskNotFound",
      `task ownership mismatch fails closed: ${wrongTask.status} ${wrongTask.text}`);
    assert((await providerCapture()).tool === beforePreflight.tool,
      "preflight task failures made no provider call");

    // Per-Agent flag off, paused and revoked fail closed before provider/tool work.
    const beforeClosed = await providerCapture();
    const mcpBeforeClosed = (await mcpCalls()).length;
    const flagOffAgent = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(flagOffAgent, "sw0075-tool-flagoff", "Tool Off Agent", 100_000),
    );
    assert((await putAutonomy(host, cookie, origin, flagOffAgent, 0, allOff({ modelCognition: true }))).status === 200,
      "flag-off agent has model cognition only");
    const flagOffTask = await createTask(host, cookie, origin, flagOffAgent, "Flag off task");
    const flagOffRun = await postToolRun(host, cookie, origin, flagOffAgent, flagOffTask, "sw0075-flag-off");
    assert(flagOffRun.status === 409 && flagOffRun.body?.error === "ToolCallingNotEnabled",
      `toolCalling flag off fails closed: ${flagOffRun.status} ${flagOffRun.text}`);

    const pausedAgent = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, pausedAgent, "sw0075-tool-paused", "Paused Tool Agent");
    const pausedTask = await createTask(host, cookie, origin, pausedAgent, "Paused task");
    await managementStatus(host, cookie, origin, pausedAgent, "pause", "sw0075-tool-pause");
    const pausedRun = await postToolRun(host, cookie, origin, pausedAgent, pausedTask, "sw0075-paused-run");
    assert(pausedRun.status === 403 && pausedRun.body?.error === "AgentUnavailable",
      `paused Agent fails closed: ${pausedRun.status} ${pausedRun.text}`);

    const revokedAgent = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, revokedAgent, "sw0075-tool-revoked", "Revoked Tool Agent");
    const revokedTask = await createTask(host, cookie, origin, revokedAgent, "Revoked task");
    await managementStatus(host, cookie, origin, revokedAgent, "revoke", "sw0075-tool-revoke");
    const revokedRun = await postToolRun(host, cookie, origin, revokedAgent, revokedTask, "sw0075-revoked-run");
    assert(revokedRun.status === 403 && revokedRun.body?.error === "AgentUnavailable",
      `revoked Agent fails closed: ${revokedRun.status} ${revokedRun.text}`);

    const grantAgent = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, grantAgent, "sw0075-tool-grant", "Grant Tool Agent");
    await psql(
      `UPDATE sereinwhile.agent_grant SET revoked = true
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${grantAgent}'`,
      database,
    );
    const grantTask = await createTask(host, cookie, origin, grantAgent, "Grant task");
    const grantRun = await postToolRun(host, cookie, origin, grantAgent, grantTask, "sw0075-grant-run");
    assert(grantRun.status === 409 && grantRun.body?.error === "ModelGrantMissing",
      `revoked model grant fails closed: ${grantRun.status} ${grantRun.text}`);
    assert((await providerCapture()).tool === beforeClosed.tool
      && (await mcpCalls()).length === mcpBeforeClosed,
    "flag-off/paused/revoked/revoked-grant preflight made no provider or tool calls");

    const budgetAgent = randomUUID();
    await enableAgentForToolCalling(host, cookie, origin, budgetAgent, "sw0075-tool-budget", "Budget Tool Agent", 1);
    const budgetTask = await createTask(host, cookie, origin, budgetAgent, "Budget task");
    const beforeBudget = await providerCapture();
    const mcpBeforeBudget = (await mcpCalls()).length;
    const budgetRun = await postToolRun(host, cookie, origin, budgetAgent, budgetTask, "sw0075-budget-run");
    assert(budgetRun.status === 409 && budgetRun.body?.error === "BudgetDenied",
      `budget-denied run fails closed: ${budgetRun.status} ${budgetRun.text}`);
    assert((await providerCapture()).tool === beforeBudget.tool
      && (await mcpCalls()).length === mcpBeforeBudget,
    "budget-denied tool run made no provider or tool call");

    // Malformed model output fails closed with no tool call and no private reasoning persisted.
    const malformedTask = await createTask(host, cookie, origin, agentA, "Malformed task");
    await setProviderMode("tool-malformed");
    const beforeMalformed = await providerCapture();
    const mcpBeforeMalformed = (await mcpCalls()).length;
    const malformedRun = await postToolRun(host, cookie, origin, agentA, malformedTask, "sw0075-malformed-1");
    assert(malformedRun.status === 502 && malformedRun.body?.error === "MalformedResponse",
      `malformed tool proposal fails closed: ${malformedRun.status} ${malformedRun.text}`);
    assert((await providerCapture()).tool === beforeMalformed.tool + 1
      && (await mcpCalls()).length === mcpBeforeMalformed,
    "malformed proposal made no tool call");
    const malformedRow = await psql(
      `SELECT state || '|' || error_code || '|' || (strpos(to_jsonb(tool_call_run)::text, '${PRIVATE_SENTINEL}') > 0)
       FROM sereinwhile.tool_call_run
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND command_id = 'sw0075-malformed-1'`,
      database,
    );
    assert(malformedRow === "Failed|MalformedResponse|false",
      `malformed run is persisted safely: ${malformedRow}`);

    // External proposal creates an approval request only; owner approval + existing execution path runs it.
    const extTask = await createTask(host, cookie, origin, agentA, "External tool task");
    extTaskId = extTask;
    await setProviderMode("tool-external");
    const beforeExt = await providerCapture();
    const mcpBeforeExt = (await mcpCalls()).length;
    const extRun = await postToolRun(host, cookie, origin, agentA, extTask, "sw0075-ext-1");
    assert(extRun.status === 200 && extRun.body?.state === "AwaitingApproval"
      && extRun.body?.stopReason === "ApprovalRequired"
      && typeof extRun.body?.approvalId === "string"
      && extRun.body?.steps?.length === 1
      && extRun.body.steps[0].outcome === "ApprovalRequired",
    `external tool proposal waits for approval: ${extRun.status} ${extRun.text}`);
    extRunId = extRun.body.runId;
    const approvalId = extRun.body.approvalId;
    assert((await providerCapture()).tool === beforeExt.tool + 1,
      "external proposal used one bounded model call");
    assert((await mcpCalls()).length === mcpBeforeExt, "external proposal did not execute tool");

    const detail = await request(host.baseUrl, `api/agents/${agentA}/tasks/${extTask}`, {
      cookie: cookie.cookie,
    });
    assert(detail.status === 200
      && detail.body?.task?.approvals?.some((approval) => approval.approvalId === approvalId
        && approval.state === "Pending"
        && approval.scope.toolName === "mock:echo"
        && approval.scope.resource === "outbox/message"
        && approval.scope.class === "External"),
    `exact-scope approval card is attached: ${detail.status} ${detail.text}`);
    const executeBefore = await request(host.baseUrl, `api/agents/${agentA}/tasks/${extTask}/tools/execute`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        toolName: "mock:echo",
        resource: "outbox/message",
        class: "External",
        arguments: { text: "external-payload" },
      },
    });
    assert(executeBefore.status === 403, `external execution without approval denied: ${executeBefore.status}`);
    assert((await mcpCalls()).length === mcpBeforeExt, "unapproved external call did not run tool");
    const decided = await request(
      host.baseUrl,
      `api/agents/${agentA}/tasks/${extTask}/approvals/${approvalId}/decision`,
      {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: { decision: "Approved" },
      },
    );
    assert(decided.status === 200 && decided.body?.approval?.state === "Approved",
      `owner approved external request: ${decided.status} ${decided.text}`);
    const executeAfter = await request(host.baseUrl, `api/agents/${agentA}/tasks/${extTask}/tools/execute`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        toolName: "mock:echo",
        resource: "outbox/message",
        class: "External",
        approvalId,
        arguments: { text: "external-payload" },
      },
    });
    assert(executeAfter.status === 200 && executeAfter.body?.toolName === "mock:echo"
      && executeAfter.body?.isError === false,
    `approved external call executes through existing path: ${executeAfter.status} ${executeAfter.text}`);
    assert((await mcpCalls()).length === mcpBeforeExt + 1, "approved external call executed once");
    assert((await providerCapture()).tool === beforeExt.tool + 1,
      "owner approval/execution made no additional model call");

    // Mutating proposal also requires approval and never auto-executes.
    const mutTask = await createTask(host, cookie, origin, agentA, "Mutating tool task");
    await setProviderMode("tool-mutating");
    const beforeMut = await providerCapture();
    const mcpBeforeMut = (await mcpCalls()).length;
    const mutRun = await postToolRun(host, cookie, origin, agentA, mutTask, "sw0075-mut-1");
    assert(mutRun.status === 200 && mutRun.body?.state === "AwaitingApproval"
      && typeof mutRun.body?.approvalId === "string",
    `mutating proposal creates approval only: ${mutRun.status} ${mutRun.text}`);
    assert((await providerCapture()).tool === beforeMut.tool + 1
      && (await mcpCalls()).length === mcpBeforeMut,
    "mutating proposal never auto-executes");

    // Revoked tool grant denies the proposed call with no tool execution.
    await setProviderMode("tool-readonly");
    const revokeGrant = await request(
      host.baseUrl,
      `api/agents/${agentA}/tool-grants/${roGrant.grantId}/revoke`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(revokeGrant.status === 200, `revoke grant returned ${revokeGrant.status}`);
    const grantDeniedTask = await createTask(host, cookie, origin, agentA, "Revoked grant task");
    const beforeGrantDenied = await providerCapture();
    const mcpBeforeGrantDenied = (await mcpCalls()).length;
    const grantDenied = await postToolRun(host, cookie, origin, agentA, grantDeniedTask, "sw0075-grant-denied");
    assert(grantDenied.status === 403 && grantDenied.body?.error === "GrantDenied",
      `revoked tool grant fails closed: ${grantDenied.status} ${grantDenied.text}`);
    assert((await providerCapture()).tool === beforeGrantDenied.tool + 1
      && (await mcpCalls()).length === mcpBeforeGrantDenied,
    "revoked tool grant made no tool call");
    const grantDeniedRow = await psql(
      `SELECT state || '|' || error_code FROM sereinwhile.tool_call_run
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND command_id = 'sw0075-grant-denied'`,
      database,
    );
    assert(grantDeniedRow === "Failed|GrantDenied", `grant-denied run state persisted: ${grantDeniedRow}`);

    const audit = await request(host.baseUrl, "api/management/audit?category=tool&limit=200", {
      cookie: cookie.cookie,
    });
    assert(audit.status === 200
      && audit.body.events.some((event) => event.action === "tool.model_run"
        && event.outcome === "Failed" && event.errorCode === "MalformedResponse")
      && audit.body.events.some((event) => event.action === "tool.model_run"
        && event.outcome === "AwaitingApproval")
      && audit.body.events.some((event) => event.action === "tool.execute"
        && event.outcome === "Failed" && event.errorCode === "GrantDenied"),
    "tool run/execution outcomes are audited");
    pass("tool-calling loop preflight, read-only execution, approvals, grant denial and malformed fail-closed");
  } finally {
    await stopHost(host);
  }

  // Restart persistence and Host env recheck.
  const restartPort = await pickFreePort();
  const restarted = startHost(database, restartPort, hostEnv(database, restartPort, {
    ...providerRouteEnv(),
    SEREINWHILE_MCP_CONFIG_FILE: mcpConfigPath,
  }));
  try {
    await waitForHealth(restarted);
    const me = await request(restarted.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "session persists across restart");
    const persistedAutonomy = await getAutonomy(restarted, cookie, agentA);
    assert(persistedAutonomy.status === 200
      && persistedAutonomy.body?.version === 1
      && persistedAutonomy.body?.settings?.toolCalling === true
      && persistedAutonomy.body?.settings?.modelCognition === true,
    `tool calling autonomy persists: ${persistedAutonomy.status} ${persistedAutonomy.text}`);
    const persistedRo = await getToolRun(restarted, cookie, agentA, roRunId);
    assert(persistedRo.status === 200 && persistedRo.body?.state === "Completed",
      `completed run persists: ${persistedRo.status} ${persistedRo.text}`);
    const persistedExt = await getToolRun(restarted, cookie, agentA, extRunId);
    assert(persistedExt.status === 200 && persistedExt.body?.state === "AwaitingApproval"
      && persistedExt.body?.approvalId != null,
    `awaiting-approval run persists: ${persistedExt.status} ${persistedExt.text}`);
    const restartOrigin = `http://127.0.0.1:${restartPort}`;
    const envOffTask = await createTask(restarted, cookie, restartOrigin, agentA, "Restart env off");
    const envOffPost = await postToolRun(
      restarted,
      cookie,
      restartOrigin,
      agentA,
      envOffTask,
      "sw0075-after-restart",
    );
    assert(envOffPost.status === 409 && envOffPost.body?.error === "HostToolCallingDisabled",
      `Host env opt-in remains required after restart: ${envOffPost.status} ${envOffPost.text}`);
    pass("tool-call run state and autonomy persist across restart while Host env stays required");
  } finally {
    await stopHost(restarted);
  }
}

async function phaseMemory() {
  const database = DATABASES.memory;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS: "1",
  }));
  let cookie;
  let origin;
  let agentA;
  let conversationId;
  let acceptedCandidateId;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;
    await setProviderMode("memory-valid");

    agentA = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(agentA, "sw0075-memory-create-a", "Memory Agent A", 100_000),
    );
    conversationId = await createConversation(host, cookie, origin, agentA);
    const baseProvider = await providerCapture();
    await sendChat(
      host, cookie, origin, agentA, conversationId, "Default-off fixture turn.", "sw0075-mem-chat-off",
    );
    await sleep(1_600);
    assert((await providerCapture()).memory === baseProvider.memory,
      "default-off memory extraction makes no extraction model call");
    const cyclesOff = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    const factsOff = await psql(
      `SELECT count(*) FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    assert(cyclesOff === "0" && factsOff === "0",
      `default-off memory extraction wrote no cycles/facts: ${cyclesOff}/${factsOff}`);

    const enabled = await putAutonomy(host, cookie, origin, agentA, 0, allOff({ memoryExtraction: true }));
    assert(enabled.status === 200 && enabled.body?.version === 1,
      `memoryExtraction enable returned ${enabled.status}: ${enabled.text}`);
    const chatMessageId = await sendChat(
      host, cookie, origin, agentA, conversationId, "I like green tea and my timezone is Asia/Shanghai.", "sw0075-mem-chat-1",
    );
    await waitFor(async () => {
      const cycles = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND status = 'Succeeded'`,
        database,
      );
      const candidates = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_candidate
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND status = 'Pending'`,
        database,
      );
      return Number(cycles) >= 1 && Number(candidates) === 2 ? { cycles, candidates } : null;
    }, { timeoutMs: 15_000, intervalMs: 250, label: "memory extraction pending candidates" });
    assert((await providerCapture()).memory === baseProvider.memory + 1,
      "enabled extraction made one bounded model call");
    const conversation = await readConversation(host, cookie, conversationId);
    const userMessage = conversation.messages.find((message) => message.messageId === chatMessageId);
    const assistantMessage = conversation.messages
      .filter((message) => message.role === "assistant")
      .at(-1);
    assert(userMessage?.role === "user" && assistantMessage?.messageId,
      "chat messages persisted for provenance");
    const candidateList = await request(host.baseUrl, `api/agents/${agentA}/memory/candidates`, {
      cookie: cookie.cookie,
    });
    assert(candidateList.status === 200 && candidateList.body?.candidates?.length === 2,
      `pending candidates listed with provenance: ${candidateList.status} ${candidateList.text}`);
    const candidates = candidateList.body.candidates;
    assert(candidates.every((candidate) => candidate.status === "Pending"
      && candidate.sourceConversationId === conversationId
      && candidate.sourceUserMessageId === chatMessageId
      && candidate.sourceAssistantMessageId === assistantMessage.messageId
      && candidate.cycleId && candidate.modelProvider === "synthetic"
      && candidate.modelId === "fixture-model"
      && typeof candidate.confidence === "number"),
    `candidate provenance fields are complete: ${JSON.stringify(candidates)}`);
    assert(candidates.every((candidate) => !candidate.value.includes("hunter2")
      && !candidate.predicate.includes("password")),
    "sensitive candidates were dropped before storage");
    const autoFacts = await psql(
      `SELECT count(*) FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    const profileFacts = await psql(
      `SELECT count(*) FROM sereinwhile.profile_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    assert(autoFacts === "0" && profileFacts === "0",
      `candidates were not auto-committed: memory=${autoFacts} profile=${profileFacts}`);

    const candidateA = candidates.find((candidate) => candidate.value.includes(CANDIDATE_SENTINEL));
    const candidateB = candidates.find((candidate) => candidate.value === "Asia/Shanghai");
    assert(candidateA && candidateB, "expected valid candidates were extracted");
    acceptedCandidateId = candidateA.candidateId;
    const accepted = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${candidateA.candidateId}/accept`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(accepted.status === 200 && accepted.body?.status === "Accepted"
      && accepted.body?.committedMemoryId === candidateA.candidateId
      && accepted.body?.reviewedBy === OWNER && accepted.body?.reviewedAt,
    `candidate accept commits through memory path: ${accepted.status} ${accepted.text}`);
    const factRow = await psql(
      `SELECT status || '|' || source_kind || '|' || source_reference || '|' || subject || '|' || predicate || '|' || value
       FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND memory_id = '${candidateA.candidateId}'`,
      database,
    );
    assert(factRow.includes(`Active|chat-extraction|`)
      && factRow.includes(conversationId)
      && factRow.includes(assistantMessage.messageId)
      && factRow.includes(CANDIDATE_SENTINEL),
    `accepted fact stores provenance: ${factRow}`);
    const recall = await request(host.baseUrl, `api/agents/${agentA}/memory?query=green`, {
      cookie: cookie.cookie,
    });
    assert(recall.status === 200
      && recall.body?.hits?.some((hit) => hit.fact.memoryId === candidateA.candidateId),
    `accepted fact is recallable through existing path: ${recall.status} ${recall.text}`);
    const acceptedList = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates?status=Accepted`,
      { cookie: cookie.cookie },
    );
    assert(acceptedList.status === 200 && acceptedList.body?.candidates?.length === 1
      && acceptedList.body.candidates[0].candidateId === candidateA.candidateId,
    `reviewed accepted candidate remains listable with provenance: ${acceptedList.status}`);

    // Conflict on accepting a candidate must not overwrite or commit; reject then delete removes.
    const seedConflict = await request(host.baseUrl, `api/agents/${agentA}/memory`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        memoryId: randomUUID(),
        subject: "user.timezone",
        predicate: "is",
        value: "Europe/Paris",
        validFrom: new Date(Date.now() - 3_600_000).toISOString(),
        sourceId: "sw0075-seed",
        sourceKind: "owner",
        sourceReference: "sw0075",
        confidence: 0.9,
      },
    });
    assert(seedConflict.status === 200, `conflict fixture fact stored: ${seedConflict.status} ${seedConflict.text}`);
    const conflictAccept = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${candidateB.candidateId}/accept`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(conflictAccept.status === 409 && conflictAccept.body?.error === "Conflict",
      `conflicting accept fails closed: ${conflictAccept.status} ${conflictAccept.text}`);
    const stillPending = await psql(
      `SELECT status FROM sereinwhile.memory_extraction_candidate
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND candidate_id = '${candidateB.candidateId}'`,
      database,
    );
    assert(stillPending === "Pending", `conflicting candidate remains pending: ${stillPending}`);
    const rejected = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${candidateB.candidateId}/reject`,
      { method: "POST", cookie: cookie.cookie, origin },
    );
    assert(rejected.status === 200 && rejected.body?.status === "Rejected"
      && rejected.body?.reviewedAt,
    `candidate dismiss/reject works: ${rejected.status} ${rejected.text}`);
    const pendingAfterReject = await request(host.baseUrl, `api/agents/${agentA}/memory/candidates`, {
      cookie: cookie.cookie,
    });
    assert(pendingAfterReject.status === 200 && pendingAfterReject.body?.candidates?.length === 0,
      "dismissed candidate is removed from pending list");
    const rejectedList = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates?status=Rejected`,
      { cookie: cookie.cookie },
    );
    assert(rejectedList.status === 200 && rejectedList.body?.candidates?.length === 1,
      "rejected candidate remains listable for review history");
    const deleted = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates/${candidateB.candidateId}`,
      { method: "DELETE", cookie: cookie.cookie, origin },
    );
    assert(deleted.status === 204, `candidate delete returned ${deleted.status}: ${deleted.text}`);
    const deletedRow = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_candidate
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}' AND candidate_id = '${candidateB.candidateId}'`,
      database,
    );
    const rejectedAfterDelete = await request(
      host.baseUrl,
      `api/agents/${agentA}/memory/candidates?status=Rejected`,
      { cookie: cookie.cookie },
    );
    assert(deletedRow === "0" && rejectedAfterDelete.body?.candidates?.length === 0,
      "deleted candidate row is removed from storage and lists");

    // Disabling memory extraction stops further automatic extraction.
    const disabled = await putAutonomy(host, cookie, origin, agentA, 1, allOff());
    assert(disabled.status === 200 && disabled.body?.version === 2
      && disabled.body?.settings?.memoryExtraction === false,
    `memory extraction disable returned ${disabled.status}: ${disabled.text}`);
    const beforeDisabledChat = await providerCapture();
    await sendChat(
      host, cookie, origin, agentA, conversationId, "Second chat after disabling extraction.", "sw0075-mem-chat-2",
    );
    await sleep(1_600);
    const afterDisabledChat = await providerCapture();
    assert(afterDisabledChat.chat === beforeDisabledChat.chat + 1
      && afterDisabledChat.memory === beforeDisabledChat.memory,
    `disabled memory extraction makes no extraction call: ${JSON.stringify(afterDisabledChat)}`);
    const cyclesAfterDisable = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
      database,
    );
    assert(cyclesAfterDisable === "1", `disable keeps extraction cycle count stable: ${cyclesAfterDisable}`);

    // Malformed extraction output fails closed without candidates or private reasoning.
    const malformedAgent = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(malformedAgent, "sw0075-memory-malformed", "Malformed Memory Agent", 100_000),
    );
    assert((await putAutonomy(host, cookie, origin, malformedAgent, 0, allOff({ memoryExtraction: true }))).status === 200,
      "malformed extraction agent enabled");
    await setProviderMode("memory-malformed");
    const malformedConv = await createConversation(host, cookie, origin, malformedAgent);
    const beforeMalformed = await providerCapture();
    await sendChat(host, cookie, origin, malformedAgent, malformedConv, "Malformed fixture turn.", "sw0075-mem-malformed-chat");
    await waitFor(() => psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${malformedAgent}'
         AND status = 'Failed' AND error_code = 'MalformedResponse'`,
      database,
    ).then((value) => Number(value) >= 1), {
      timeoutMs: 15_000,
      intervalMs: 250,
      label: "malformed extraction cycle",
    });
    const malformedCandidates = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_candidate
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${malformedAgent}'`,
      database,
    );
    assert((await providerCapture()).memory === beforeMalformed.memory + 1
      && malformedCandidates === "0",
    `malformed extraction created no candidates and leaked no private reasoning: ${malformedCandidates}`);
    await setProviderMode("memory-valid");

    // Paused and revoked Agents never run extraction for seeded completed turns.
    const pausedAgent = randomUUID();
    const pausedCreated = await createManagedAgent(
      host, cookie, origin, managementAgentBody(pausedAgent, "sw0075-memory-paused", "Paused Memory Agent", 100_000),
    );
    await request(host.baseUrl, `api/management/agents/${pausedAgent}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0075-memory-pause", expectedVersion: pausedCreated.version },
    });
    assert((await putAutonomy(host, cookie, origin, pausedAgent, 0, allOff({ memoryExtraction: true }))).status === 200,
      "paused memory agent can store flag");
    await psql(seedCompletedTurnSql(pausedAgent, "paused"), database);

    const revokedAgent = randomUUID();
    const revokedCreated = await createManagedAgent(
      host, cookie, origin, managementAgentBody(revokedAgent, "sw0075-memory-revoked", "Revoked Memory Agent", 100_000),
    );
    assert((await putAutonomy(host, cookie, origin, revokedAgent, 0, allOff({ memoryExtraction: true }))).status === 200,
      "revoked memory agent flag enabled before revoke");
    await request(host.baseUrl, `api/management/agents/${revokedAgent}/revoke`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0075-memory-revoke", expectedVersion: revokedCreated.version },
    });
    await psql(seedCompletedTurnSql(revokedAgent, "revoked"), database);

    // Model grant revoked and budget denied fail closed before any provider call.
    const grantAgent = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(grantAgent, "sw0075-memory-grant", "Grant Memory Agent", 100_000),
    );
    assert((await putAutonomy(host, cookie, origin, grantAgent, 0, allOff({ memoryExtraction: true }))).status === 200,
      "grant memory agent enabled");
    await psql(
      `UPDATE sereinwhile.agent_grant SET revoked = true
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${grantAgent}'`,
      database,
    );
    await psql(seedCompletedTurnSql(grantAgent, "grant"), database);
    const budgetAgent = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(budgetAgent, "sw0075-memory-budget", "Budget Memory Agent", 1),
    );
    assert((await putAutonomy(host, cookie, origin, budgetAgent, 0, allOff({ memoryExtraction: true }))).status === 200,
      "budget memory agent enabled with positive allocation");
    await psql(seedCompletedTurnSql(budgetAgent, "budget"), database);

    const beforeFailClosed = await providerCapture();
    await waitFor(async () => {
      const pausedCycles = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${pausedAgent}'`,
        database,
      );
      const revokedCycles = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${revokedAgent}'`,
        database,
      );
      const grantFailed = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${grantAgent}'
           AND status = 'Failed' AND error_code = 'PolicyDenied'`,
        database,
      );
      const budgetFailed = await psql(
        `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${budgetAgent}'
           AND status = 'Failed' AND error_code = 'BudgetDenied'`,
        database,
      );
      return pausedCycles === "0" && revokedCycles === "0"
        && Number(grantFailed) >= 1 && Number(budgetFailed) >= 1;
    }, { timeoutMs: 15_000, intervalMs: 300, label: "paused/revoked/grant/budget memory fail-closed" });
    assert((await providerCapture()).memory === beforeFailClosed.memory,
      "paused/revoked/grant/budget memory paths made no provider call");
    const failClosedCandidates = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_candidate
       WHERE owner_user_id = '${OWNER}'
         AND agent_id IN ('${pausedAgent}', '${revokedAgent}', '${grantAgent}', '${budgetAgent}')`,
      database,
    );
    assert(failClosedCandidates === "0", `fail-closed memory paths stored no candidates: ${failClosedCandidates}`);
    pass("memory extraction candidates, provenance, accept/conflict/reject/delete, disable and fail-closed paths");
  } finally {
    await stopHost(host);
  }

  // Restart without Host env: persisted review state remains and no extraction runs.
  const hostEnvOffAgent = randomUUID();
  const tempPort = await pickFreePort();
  const tempHost = startHost(database, tempPort, hostEnv(database, tempPort, {
    ...providerRouteEnv(),
    SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS: "1",
  }));
  try {
    await waitForHealth(tempHost);
    const tempOrigin = `http://127.0.0.1:${tempPort}`;
    const me = await request(tempHost.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "session persists across memory Host restart");
    await createManagedAgent(
      tempHost,
      cookie,
      tempOrigin,
      managementAgentBody(hostEnvOffAgent, "sw0075-memory-envoff", "Env Off Memory Agent", 100_000),
    );
    const enabled = await putAutonomy(
      tempHost,
      cookie,
      tempOrigin,
      hostEnvOffAgent,
      0,
      allOff({ memoryExtraction: true }),
    );
    assert(enabled.status === 200, `env-off restart agent enabled: ${enabled.status} ${enabled.text}`);
  } finally {
    await stopHost(tempHost);
  }

  const portFinal = await pickFreePort();
  const finalHost = startHost(database, portFinal, hostEnv(database, portFinal, providerRouteEnv()));
  try {
    await waitForHealth(finalHost);
    const candidatesAfterRestart = await request(
      finalHost.baseUrl,
      `api/agents/${agentA}/memory/candidates?status=Accepted`,
      { cookie: cookie.cookie },
    );
    assert(candidatesAfterRestart.status === 200
      && candidatesAfterRestart.body?.candidates?.length === 1
      && candidatesAfterRestart.body.candidates[0].candidateId === acceptedCandidateId,
    `reviewed candidates persist across restart: ${candidatesAfterRestart.status} ${candidatesAfterRestart.text}`);
    const autonomyA = await getAutonomy(finalHost, cookie, agentA);
    assert(autonomyA.status === 200 && autonomyA.body?.version === 2
      && autonomyA.body?.settings?.memoryExtraction === false,
    "memory extraction setting persists across restart");
    const beforeEnvOff = await providerCapture();
    await psql(seedCompletedTurnSql(hostEnvOffAgent, "envoff"), database);
    await sleep(2_200);
    const cyclesEnvOff = await psql(
      `SELECT count(*) FROM sereinwhile.memory_extraction_cycle
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${hostEnvOffAgent}'`,
      database,
    );
    assert((await providerCapture()).memory === beforeEnvOff.memory && cyclesEnvOff === "0",
      `Host env opt-in remains required after restart: ${cyclesEnvOff}`);
    const persistedAutonomyB = await getAutonomy(finalHost, cookie, hostEnvOffAgent);
    assert(persistedAutonomyB.status === 200
      && persistedAutonomyB.body?.settings?.memoryExtraction === true,
    "per-Agent flag persists even while Host env keeps extraction off");
    pass("memory extraction review state persists across restart while Host env stays required");
  } finally {
    await stopHost(finalHost);
  }
}

async function scanSecrets() {
  for (const database of Object.values(DATABASES)) {
    const logs = hostOutputs
      .filter((entry) => entry.database === database)
      .map((entry) => entry.output())
      .join("\n");
    for (const needle of [
      CREDENTIAL,
      SECRET_VALUE,
      SECRET_NAME,
      PRIVATE_SENTINEL,
      TOOL_OUTPUT_SENTINEL,
      CANDIDATE_SENTINEL,
      CHAT_REPLY_SENTINEL,
    ]) {
      assert(!logs.includes(needle), `Host ${database} output leaked '${needle}'`);
    }
  }
  for (const database of Object.values(DATABASES)) {
    const tables = await psql(
      `SELECT count(*) FROM information_schema.tables
       WHERE table_schema = 'sereinwhile' AND table_name = 'host_audit_event'`,
      database,
    );
    if (tables !== "1") {
      continue;
    }
    const auditLeaks = await psql(
      `SELECT count(*) FROM sereinwhile.host_audit_event
       WHERE strpos(to_jsonb(host_audit_event)::text, '${PRIVATE_SENTINEL}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${TOOL_OUTPUT_SENTINEL}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${CANDIDATE_SENTINEL}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_VALUE}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_NAME}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${CREDENTIAL}') > 0`,
      database,
    );
    assert(auditLeaks === "0", `${database} audit leaked ${auditLeaks} secret/private rows`);
  }
  const toolRunLeak = await psql(
    `SELECT count(*) FROM sereinwhile.tool_call_run
     WHERE strpos(to_jsonb(tool_call_run)::text, '${PRIVATE_SENTINEL}') > 0
        OR strpos(to_jsonb(tool_call_run)::text, '${TOOL_OUTPUT_SENTINEL}') > 0
        OR strpos(to_jsonb(tool_call_run)::text, '${SECRET_VALUE}') > 0`,
    DATABASES.tool,
  );
  assert(toolRunLeak === "0", `tool_call_run leaked ${toolRunLeak} private/secret rows`);
  const memoryLeak = await psql(
    `SELECT
       (SELECT count(*) FROM sereinwhile.memory_extraction_cycle
        WHERE strpos(to_jsonb(memory_extraction_cycle)::text, '${PRIVATE_SENTINEL}') > 0)
       + (SELECT count(*) FROM sereinwhile.memory_extraction_candidate
          WHERE strpos(to_jsonb(memory_extraction_candidate)::text, '${PRIVATE_SENTINEL}') > 0
             OR strpos(to_jsonb(memory_extraction_candidate)::text, '${SECRET_VALUE}') > 0)`,
    DATABASES.memory,
  );
  assert(memoryLeak === "0", `memory extraction storage leaked ${memoryLeak} private/secret rows`);
  pass("Host logs, audit and durable run/cycle storage contain no secrets or private reasoning");
}

async function phaseBrowser() {
  await setProviderMode("memory-valid");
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
      SW0075_BASE_URL: baseUrl,
      SW0075_SCREENSHOTS: SCREENSHOTS,
      SW0075_SETUP_CODE: setupCode,
      SW0075_CREDENTIAL: CREDENTIAL,
      SW0075_SECRET_NAME: SECRET_NAME,
      SW0075_SECRET_VALUE: SECRET_VALUE,
      SW0075_OWNER: OWNER,
      SW0075_PG_BIN: cluster.pgBin.psql,
      SW0075_PG_HOST: "127.0.0.1",
      SW0075_PG_PORT: String(cluster.port),
      SW0075_PG_DB: database,
      SW0075_PG_USER: cluster.superuser,
      SW0075_PG_PASSWORD: cluster.password,
      SW0075_PROVIDER_PORT: String(providerPort),
    });
    const python = process.env.SW0075_PYTHON ?? "py";
    const args = python.toLowerCase().endsWith("py")
      ? ["-3", VERIFY, "--phase", "browser"]
      : [VERIFY, "--phase", "browser"];
    const browser = await run(python, args, { env, timeout: 900_000 });
    process.stdout.write(browser.stdout);
    process.stderr.write(browser.stderr);
    if (browser.timedOut || browser.code !== 0) {
      throw new Error(
        `SW-0075 browser phase failed (${browser.timedOut ? "timed out" : browser.code}):\n`
          + `${browser.stderr || browser.stdout || "no output"}`.slice(-3_000),
      );
    }
    if (host.output().includes(SECRET_VALUE) || host.output().includes(CREDENTIAL)) {
      throw new Error("browser Host output printed a secret");
    }
    pass("autonomy switches and memory review UI desktop/mobile light/dark/reduced-motion/zh-CN passed");
  } finally {
    await stopHost(host);
  }
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0075: building Host and Web client");
  await runChecked("dotnet", ["build", HOST_PROJECT, "-c", "Release", "--nologo"], undefined, "Host build");
  await runChecked(process.execPath, npmArgs(["run", "build"]), { cwd: WEB }, "Web build");

  baseDir = await mkdtemp(join(tmpdir(), "sw0075-"));
  workDir = await mkdtemp(join(tmpdir(), "sw0075-files-"));
  assertDisposableDir(baseDir, { prefix: "sw0075-" });
  cluster = new PgCluster({ pgBin, baseDir });
  providerPort = await pickFreePort();
  providerCapturePath = join(workDir, "provider-capture.json");
  providerModePath = join(workDir, "provider-mode.txt");
  mcpLogPath = join(workDir, "mcp-calls.jsonl");
  mcpConfigPath = join(workDir, "mcp-config.json");
  await writeFile(providerModePath, "default", "utf8");
  await writeFile(
    mcpConfigPath,
    JSON.stringify({
      servers: [{
        id: "mock",
        command: process.execPath,
        allowedTools: ["echo", "fail"],
        arguments: [MOCK_MCP],
        environmentVariables: {
          ...(process.env.SystemRoot ? { SystemRoot: process.env.SystemRoot } : {}),
          SW0075_MCP_LOG: mcpLogPath,
        },
        requestTimeoutSeconds: 20,
      }],
    }),
    "utf8",
  );
  let started = false;
  try {
    await startSyntheticProvider();
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }

    await phaseApi();
    await phaseNoProvider();
    await phaseDevNoAuth();
    await phaseToolCalling();
    await phaseMemory();
    await scanSecrets();
    await phaseBrowser();

    await cluster.stop();
    started = false;
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0075: cluster did not report stopped (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0075-" });
    await rm(disposable, { recursive: true, force: true });
    const files = assertDisposableDir(workDir, { prefix: "sw0075-files-" });
    await rm(files, { recursive: true, force: true });
    console.log("SW-0075 tool calling, reviewed memory extraction and UI checks passed.");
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
        console.error(`SW-0075: cluster stop failed; leaving ${baseDir} for inspection: ${error.message}`);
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
