// SW-0070 per-Agent autonomy settings, opt-in loops and model-driven cognition.
// Uses a disposable PostgreSQL cluster, loopback synthetic provider and real Host
// binary. No live/paid call, real secret, Docker volume or external network is
// used. Browser UI evidence is produced by verify.py in the browser phase.

import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { existsSync } from "node:fs";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer as createTcpServer } from "node:net";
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
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");

const OWNER = "owner-sw0070";
const CREDENTIAL = "sw0070-owner-passphrase-SECRET";
const SECRET_NAME = "SEREINWHILE_SW0070_API_KEY";
const SECRET_VALUE = "sw0070-provider-secret-sentinel";
const MALFORMED_SENTINEL = "PRIVATE_REASONING_SENTINEL";
const VALID_OUTCOME_SENTINEL = "SYNTHETIC_VALID_OUTCOME_SENTINEL";
const DATABASES = {
  api: "sw0070_api",
  dev: "sw0070_dev",
  noProvider: "sw0070_noprovider",
  loops: "sw0070_loops",
  model: "sw0070_model",
  fail: "sw0070_fail",
  browser: "sw0070_browser",
};

const children = new Set();
const hostOutputs = [];
let cluster;
let baseDir;
let workDir;
let providerPort;
let providerCapturePath;
let providerModePath;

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
    if (key.startsWith("SEREINWHILE_") || key.startsWith("SW0070_")) {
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
    SEREINWHILE_DEADLINE_SECONDS: "10",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
    ...overrides,
  });
}

function redactOutput(text) {
  let result = text;
  for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME, MALFORMED_SENTINEL]) {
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
      SW0070_PROVIDER_PORT: String(providerPort),
      SW0070_PROVIDER_CAPTURE: providerCapturePath,
      SW0070_PROVIDER_MODE: providerModePath,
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
    return { count: 0, maxOutputTokens: null, messageCount: 0, requestChars: 0 };
  }
}

async function providerCount() {
  return (await providerCapture()).count ?? 0;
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
  throw new Error(
    `Timed out waiting for ${label}${lastError ? `: ${lastError.message}` : ""}`,
  );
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

function readDrives(jsonText) {
  return JSON.parse(jsonText);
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

    const unauthGet = await request(host.baseUrl, `api/agents/${randomUUID()}/autonomy`);
    assert(unauthGet.status === 401 && unauthGet.body?.error === "Unauthorized",
      `unauthenticated autonomy GET must fail closed: ${unauthGet.status} ${unauthGet.text}`);
    const unauthPut = await request(host.baseUrl, `api/agents/${randomUUID()}/autonomy`, {
      method: "PUT",
      origin,
      body: { expectedVersion: 0, settings: allOff({ dreaming: true }) },
    });
    assert(unauthPut.status === 401 && unauthPut.body?.error === "Unauthorized",
      `unauthenticated autonomy PUT must fail closed: ${unauthPut.status} ${unauthPut.text}`);

    const createdA = await createManagedAgent(
      host,
      cookie,
      origin,
      managementAgentBody(agentA, "sw0070-create-a", "Autonomy Agent A", 100_000),
    );
    assert(createdA.agentId === agentA, "Agent A created");

    const defaults = await getAutonomy(host, cookie, agentA);
    assert(defaults.status === 200
      && defaults.body?.agentId === agentA
      && defaults.body?.status === "Available"
      && defaults.body?.version === 0
      && defaults.body?.settings?.dreaming === false
      && defaults.body?.settings?.cognitive === false
      && defaults.body?.settings?.modelCognition === false
      && defaults.body?.settings?.radar === false
      && defaults.body?.settings?.worldWatch === false
      && defaults.body?.updatedAt == null
      && defaults.body?.modelCognitionPrerequisites?.providerRouteReady === true
      && defaults.body?.modelCognitionPrerequisites?.modelGrantActive === true
      && defaults.body?.modelCognitionPrerequisites?.budgetAllocated === true
      && defaults.body?.modelCognitionPrerequisites?.ready === true,
    `autonomy defaults are all false and prerequisites ready: ${defaults.status} ${defaults.text}`);

    const unknown = await getAutonomy(host, cookie, randomUUID());
    assert(unknown.status === 404 && unknown.body?.error === "AgentNotFound",
      `unknown Agent autonomy returns 404: ${unknown.status} ${unknown.text}`);

    const missingVersion = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT", cookie: cookie.cookie, origin, body: { settings: allOff() },
    });
    assert(missingVersion.status === 400 && missingVersion.body?.error === "InvalidRequest",
      `missing expectedVersion rejected: ${missingVersion.status} ${missingVersion.text}`);
    const partialSettings = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: { expectedVersion: 0, settings: { dreaming: true } },
    });
    assert(partialSettings.status === 400 && partialSettings.body?.error === "InvalidRequest",
      `incomplete settings rejected: ${partialSettings.status} ${partialSettings.text}`);
    const wrongOrigin = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin: "http://evil.example",
      body: { expectedVersion: 0, settings: allOff({ dreaming: true }) },
    });
    assert(wrongOrigin.status === 403 && wrongOrigin.body?.error === "OriginRejected",
      `cross-origin autonomy mutation rejected: ${wrongOrigin.status} ${wrongOrigin.text}`);

    const saved = await putAutonomy(host, cookie, origin, agentA, 0, allOff({ dreaming: true, radar: true }));
    assert(saved.status === 200
      && saved.body?.version === 1
      && saved.body?.settings?.dreaming === true
      && saved.body?.settings?.radar === true
      && saved.body?.settings?.modelCognition === false
      && saved.body?.updatedAt != null,
    `autonomy PUT persists flags/version/timestamps: ${saved.status} ${saved.text}`);
    const reloaded = await getAutonomy(host, cookie, agentA);
    assert(reloaded.status === 200 && reloaded.body?.version === 1
      && reloaded.body?.settings?.dreaming === true && reloaded.body?.settings?.radar === true,
    `autonomy GET reflects persisted settings: ${reloaded.status} ${reloaded.text}`);

    const conflict = await putAutonomy(host, cookie, origin, agentA, 0, allOff());
    assert(conflict.status === 409 && conflict.body?.error === "VersionConflict",
      `stale expectedVersion rejected: ${conflict.status} ${conflict.text}`);

    // Store an unrelated owner's row directly to prove owner isolation.
    const otherOwner = "owner-sw0070-other";
    const otherAgent = randomUUID();
    await psql(
      `INSERT INTO sereinwhile.agent_instance
         (owner_user_id, agent_id, name, status, version, policy_version,
          model_provider, model_id, secret_key_name, created_at, updated_at)
       VALUES ('${otherOwner}', '${otherAgent}', 'Other Agent', 'Available', 1, 1,
          'synthetic', 'fixture-model', '${SECRET_NAME}', now(), now());
       INSERT INTO sereinwhile.agent_autonomy_setting
         (owner_user_id, agent_id, dreaming, cognitive, model_cognition, radar, world_watch,
          version, created_at, updated_at)
       VALUES ('${otherOwner}', '${otherAgent}', true, true, true, true, true, 7, now(), now());
       INSERT INTO sereinwhile.host_audit_event
         (audit_id, owner_user_id, agent_id, occurred_at, category, action, outcome)
       VALUES ('audit-sw0070-other', '${otherOwner}', NULL, now(), 'management', 'autonomy.update', 'Succeeded');`,
      database,
    );
    const isolated = await getAutonomy(host, cookie, agentA);
    assert(isolated.status === 200 && isolated.body?.version === 1
      && isolated.body?.settings?.dreaming === true,
    "autonomy row for another owner is not visible");
    const otherLookup = await getAutonomy(host, cookie, otherAgent);
    assert(otherLookup.status === 404, "another owner's Agent is not reachable");

    const enabledModel = await putAutonomy(host, cookie, origin, agentA, 1, allOff({ modelCognition: true }));
    assert(enabledModel.status === 200
      && enabledModel.body?.version === 2
      && enabledModel.body?.settings?.modelCognition === true
      && enabledModel.body?.modelCognitionPrerequisites?.ready === true,
    `ModelCognition can be enabled when prerequisites exist: ${enabledModel.status} ${enabledModel.text}`);

    // Grant-missing prerequisite.
    const agentB = randomUUID();
    await createManagedAgent(host, cookie, origin, managementAgentBody(agentB, "sw0070-create-b", "No Grant Agent", 100_000));
    await psql(
      `UPDATE sereinwhile.agent_grant SET revoked = true
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}'`,
      database,
    );
    const noGrant = await getAutonomy(host, cookie, agentB);
    assert(noGrant.status === 200
      && noGrant.body?.modelCognitionPrerequisites?.providerRouteReady === true
      && noGrant.body?.modelCognitionPrerequisites?.modelGrantActive === false
      && noGrant.body?.modelCognitionPrerequisites?.ready === false,
    `revoked grant is reported missing: ${noGrant.status} ${noGrant.text}`);
    const deniedGrant = await putAutonomy(host, cookie, origin, agentB, 0, allOff({ modelCognition: true }));
    assert(deniedGrant.status === 409 && deniedGrant.body?.error === "ModelGrantMissing",
      `ModelCognition enable rejected without grant: ${deniedGrant.status} ${deniedGrant.text}`);

    // Budget-missing prerequisite.
    const agentC = randomUUID();
    await createManagedAgent(host, cookie, origin, managementAgentBody(agentC, "sw0070-create-c", "No Budget Agent", 100_000));
    await psql(
      `UPDATE sereinwhile.agent_budget_allocation SET limit_units = 0
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentC}' AND category = 'UserInteraction'`,
      database,
    );
    const noBudget = await getAutonomy(host, cookie, agentC);
    assert(noBudget.status === 200
      && noBudget.body?.modelCognitionPrerequisites?.budgetAllocated === false,
    `zero budget allocation is reported missing: ${noBudget.status} ${noBudget.text}`);
    const deniedBudget = await putAutonomy(host, cookie, origin, agentC, 0, allOff({ modelCognition: true }));
    assert(deniedBudget.status === 409 && deniedBudget.body?.error === "BudgetAllocationMissing",
      `ModelCognition enable rejected without budget: ${deniedBudget.status} ${deniedBudget.text}`);

    // Paused and revoked Agents may store settings.
    const agentPaused = randomUUID();
    const createdPaused = await createManagedAgent(
      host,
      cookie,
      origin,
      managementAgentBody(agentPaused, "sw0070-create-paused", "Paused Settings Agent", 100_000),
    );
    const paused = await request(host.baseUrl, `api/management/agents/${agentPaused}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0070-pause", expectedVersion: createdPaused.version },
    });
    assert(paused.status === 200, `pause Agent returned ${paused.status}: ${paused.text}`);
    const pausedState = await getAutonomy(host, cookie, agentPaused);
    assert(pausedState.status === 200 && pausedState.body?.status === "Paused",
      `paused status visible on autonomy: ${pausedState.status} ${pausedState.text}`);
    const pausedSave = await putAutonomy(host, cookie, origin, agentPaused, 0, allOff({ dreaming: true }));
    assert(pausedSave.status === 200 && pausedSave.body?.version === 1
      && pausedSave.body?.settings?.dreaming === true,
    `paused Agent can store autonomy settings: ${pausedSave.status} ${pausedSave.text}`);

    const agentRevoked = randomUUID();
    const createdRevoked = await createManagedAgent(
      host,
      cookie,
      origin,
      managementAgentBody(agentRevoked, "sw0070-create-revoked", "Revoked Settings Agent", 100_000),
    );
    const revoked = await request(host.baseUrl, `api/management/agents/${agentRevoked}/revoke`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0070-revoke", expectedVersion: createdRevoked.version },
    });
    assert(revoked.status === 200, `revoke Agent returned ${revoked.status}: ${revoked.text}`);
    const revokedSave = await putAutonomy(host, cookie, origin, agentRevoked, 0, allOff({ cognitive: true }));
    assert(revokedSave.status === 200 && revokedSave.body?.version === 1
      && revokedSave.body?.status === "Revoked"
      && revokedSave.body?.settings?.cognitive === true,
    `revoked Agent can store autonomy settings: ${revokedSave.status} ${revokedSave.text}`);

    const audit = await request(host.baseUrl, "api/management/audit?category=management&limit=200", {
      cookie: cookie.cookie,
    });
    assert(audit.status === 200 && Array.isArray(audit.body?.events), `audit returned ${audit.status}`);
    const events = audit.body.events;
    assert(events.some((event) => event.action === "autonomy.update"
      && event.outcome === "Succeeded" && event.agentId === agentA),
    "audit records successful autonomy update");
    assert(events.some((event) => event.action === "autonomy.update"
      && event.outcome === "Failed" && event.errorCode === "VersionConflict"),
    "audit records failed version conflict");
    assert(events.some((event) => event.action === "autonomy.update"
      && event.outcome === "Failed" && event.errorCode === "ModelGrantMissing"),
    "audit records failed grant prerequisite");
    assert(events.some((event) => event.action === "autonomy.update"
      && event.outcome === "Failed" && event.errorCode === "BudgetAllocationMissing"),
    "audit records failed budget prerequisite");
    assert(!events.some((event) => event.auditId === "audit-sw0070-other"),
      "audit read is owner-scoped");
    const auditLeak = await psql(
      `SELECT count(*) FROM sereinwhile.host_audit_event
       WHERE strpos(to_jsonb(host_audit_event)::text, '${SECRET_VALUE}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_NAME}') > 0
          OR strpos(to_jsonb(host_audit_event)::text, '${CREDENTIAL}') > 0`,
      database,
    );
    assert(auditLeak === "0", `audit table leaked ${auditLeak} secret rows`);
    pass("autonomy API defaults, auth/owner scope, version guard, prerequisites and audit");
  } finally {
    await stopHost(host);
  }
}

async function phaseProviderNotReady() {
  const database = DATABASES.noProvider;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, providerRouteEnv(providerPort, false)));
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    const agentId = randomUUID();
    const created = await createManagedAgent(
      host,
      setup.cookie,
      setup.origin,
      managementAgentBody(agentId, "sw0070-noprovider-create", "Provider Pending Agent", 100_000),
    );
    assert(created.agentId === agentId, "provider-pending Agent created");
    const state = await getAutonomy(host, setup.cookie, agentId);
    assert(state.status === 200
      && state.body?.modelCognitionPrerequisites?.providerRouteReady === false
      && state.body?.modelCognitionPrerequisites?.ready === false,
    `provider route missing secret reports not ready: ${state.status} ${state.text}`);
    const nonModel = await putAutonomy(host, setup.cookie, setup.origin, agentId, 0, allOff({ dreaming: true }));
    assert(nonModel.status === 200 && nonModel.body?.version === 1,
      `non-model autonomy can still be saved while provider pending: ${nonModel.status} ${nonModel.text}`);
    const denied = await putAutonomy(host, setup.cookie, setup.origin, agentId, 1, allOff({ modelCognition: true }));
    assert(denied.status === 409 && denied.body?.error === "ProviderNotReady",
      `ModelCognition enable rejected while provider pending: ${denied.status} ${denied.text}`);
    const audit = await request(host.baseUrl, "api/management/audit?category=management&limit=50", {
      cookie: setup.cookie.cookie,
    });
    assert(audit.status === 200 && audit.body.events.some((event) =>
      event.action === "autonomy.update" && event.outcome === "Failed" && event.errorCode === "ProviderNotReady"),
    "audit records ProviderNotReady prerequisite failure");
    pass("ModelCognition enable fails closed with ProviderNotReady and records audit");
  } finally {
    await stopHost(host);
  }
}

async function phaseDevNoAuth() {
  const database = DATABASES.dev;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    SEREINWHILE_DEV_NO_AUTH: "1",
  }));
  try {
    await waitForHealth(host);
    const agentId = randomUUID();
    const get = await request(host.baseUrl, `api/agents/${agentId}/autonomy`);
    assert(get.status === 403 && get.body?.error === "ManagementRequiresOwnerAuth",
      `dev-no-auth autonomy GET fails closed: ${get.status} ${get.text}`);
    const put = await request(host.baseUrl, `api/agents/${agentId}/autonomy`, {
      method: "PUT",
      body: { expectedVersion: 0, settings: allOff({ dreaming: true }) },
    });
    assert(put.status === 403 && put.body?.error === "ManagementRequiresOwnerAuth",
      `dev-no-auth autonomy PUT fails closed: ${put.status} ${put.text}`);
    pass("dev no-auth mode denies autonomy reads and writes with typed error");
  } finally {
    await stopHost(host);
  }
}

async function phaseLoops() {
  const database = DATABASES.loops;
  const agentId = randomUUID();
  const watchRoot = join(workDir, "loops-watch");
  const watchDocs = join(watchRoot, "docs");
  await mkdir(watchDocs, { recursive: true });
  const watchConfigPath = join(workDir, "loops-watch.json");
  await writeFile(
    watchConfigPath,
    JSON.stringify({
      watches: [{
        id: "loops-watch",
        agentId,
        projectId: "loops-proj",
        rootPath: watchRoot,
        relativePrefixes: ["docs"],
        includeExtensions: [".txt"],
        recursive: true,
      }],
    }),
    "utf8",
  );

  const radarPort = await pickFreePort();
  let radarConnections = 0;
  const radarServer = createTcpServer((socket) => {
    radarConnections += 1;
    socket.destroy();
  });
  await new Promise((resolveListen, rejectListen) => {
    radarServer.once("error", rejectListen);
    radarServer.listen(radarPort, "127.0.0.1", resolveListen);
  });

  const loopEnv = {
    ...providerRouteEnv(),
    SEREINWHILE_DREAMING_INTERVAL_SECONDS: "1",
    SEREINWHILE_COGNITIVE_INTERVAL_SECONDS: "1",
    SEREINWHILE_RADAR_INTERVAL_SECONDS: "1",
    SEREINWHILE_RADAR_FEEDS: `https://127.0.0.1:${radarPort}/feed`,
    SEREINWHILE_RADAR_ALLOWED_HOSTS: "127.0.0.1",
    SEREINWHILE_WORLD_WATCH_CONFIG_FILE: watchConfigPath,
  };
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, loopEnv));
  let cookie;
  let origin;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(agentId, "sw0070-loops-create", "Loops Agent", 100_000),
    );

    const facts = [
      { id: randomUUID(), validFrom: new Date(Date.now() - 1_800_000).toISOString(), value: "green" },
      { id: randomUUID(), validFrom: new Date(Date.now() - 600_000).toISOString(), value: "green" },
    ];
    for (const fact of facts) {
      const remembered = await request(host.baseUrl, `api/agents/${agentId}/memory`, {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: {
          memoryId: fact.id,
          subject: "project.status",
          predicate: "status",
          value: fact.value,
          validFrom: fact.validFrom,
          sourceId: "sw0070-loop",
          sourceKind: "fixture",
          sourceReference: "sw0070",
          confidence: 0.9,
        },
      });
      assert(remembered.status === 200, `loop memory seed returned ${remembered.status}: ${remembered.text}`);
    }
    const topic = await request(host.baseUrl, `api/agents/${agentId}/radar/topics`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        topicId: randomUUID(),
        question: "Synthetic radar loop topic",
        allowedSourceClasses: ["web-feed"],
        maxSources: 1,
        maxDiscoveries: 1,
        deadline: new Date(Date.now() + 3_600_000).toISOString(),
        minConfidence: 0.5,
        optedIn: true,
      },
    });
    assert(topic.status === 200, `loop radar topic create returned ${topic.status}: ${topic.text}`);

    const beforeFile = join(watchDocs, "before.txt");
    await writeFile(beforeFile, "before-opt-in", "utf8");
    await sleep(2_500);
    const countsOff = {
      checkpoints: Number(await psql(
        `SELECT count(*) FROM sereinwhile.scheduler_checkpoint WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      summaries: Number(await psql(
        `SELECT count(*) FROM sereinwhile.memory_fact
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}' AND predicate = 'status.summary'`,
        database,
      )),
      events: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      commits: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_commit WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      claims: Number(await psql(
        `SELECT count(*) FROM sereinwhile.world_claim WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      radarConnections,
    };
    assert(countsOff.checkpoints === 0 && countsOff.summaries === 0
      && countsOff.events === 0 && countsOff.commits === 0
      && countsOff.claims === 0 && countsOff.radarConnections === 0,
    `Host env opt-in alone must not run loops: ${JSON.stringify(countsOff)}`);

    const optedIn = await putAutonomy(host, cookie, origin, agentId, 0, allOff({
      dreaming: true,
      cognitive: true,
      radar: true,
      worldWatch: true,
    }));
    assert(optedIn.status === 200 && optedIn.body?.version === 1,
      `loops opt-in returned ${optedIn.status}: ${optedIn.text}`);

    await waitFor(async () => {
      const checkpoints = Number(await psql(
        `SELECT count(*) FROM sereinwhile.scheduler_checkpoint WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      ));
      const summaries = Number(await psql(
        `SELECT count(*) FROM sereinwhile.memory_fact
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}' AND predicate = 'status.summary'`,
        database,
      ));
      const commits = Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_commit WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      ));
      return checkpoints >= 1 && summaries >= 1 && commits >= 1 && radarConnections >= 1;
    }, { timeoutMs: 20_000, intervalMs: 400, label: "opt-in Dreaming/Cognitive/Radar loops" });

    const afterFile = join(watchDocs, "after.txt");
    await writeFile(afterFile, "after-opt-in", "utf8");
    await waitFor(() => psql(
      `SELECT count(*) FROM sereinwhile.world_claim
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}' AND subject = 'docs/after.txt'`,
      database,
    ).then((value) => Number(value) >= 1), {
      timeoutMs: 20_000,
      intervalMs: 300,
      label: "opt-in World watch claim",
    });
    pass("all four loops require per-Agent opt-in in addition to Host env and Available status");

    const agent = await getManagementAgent(host, cookie, agentId);
    const paused = await request(host.baseUrl, `api/management/agents/${agentId}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0070-loops-pause", expectedVersion: agent.version },
    });
    assert(paused.status === 200, `pause loops Agent returned ${paused.status}: ${paused.text}`);
    await sleep(1_500);
    const snapshotAfterPause = {
      checkpoints: Number(await psql(
        `SELECT count(*) FROM sereinwhile.scheduler_checkpoint WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      events: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      radarConnections,
    };
    await writeFile(join(watchDocs, "paused.txt"), "paused", "utf8");
    await sleep(2_500);
    const snapshotPaused = {
      checkpoints: Number(await psql(
        `SELECT count(*) FROM sereinwhile.scheduler_checkpoint WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      events: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      )),
      radarConnections,
      pausedClaims: Number(await psql(
        `SELECT count(*) FROM sereinwhile.world_claim
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}' AND subject = 'docs/paused.txt'`,
        database,
      )),
    };
    assert(snapshotPaused.checkpoints === snapshotAfterPause.checkpoints
      && snapshotPaused.events === snapshotAfterPause.events
      && snapshotPaused.radarConnections === snapshotAfterPause.radarConnections
      && snapshotPaused.pausedClaims === 0,
    `paused Agent runs no loops: ${JSON.stringify(snapshotPaused)}`);
    pass("pause stops all per-Agent loops while settings remain stored");
  } finally {
    const forced = await stopHost(host);
    assert(!forced, "loops Host stops within the explicit timeout");
  }

  // Host env opt-in is still required even when the per-Agent flags persist true.
  const port2 = await pickFreePort();
  const restarted = startHost(database, port2, hostEnv(database, port2, providerRouteEnv()));
  try {
    await waitForHealth(restarted);
    const me = await request(restarted.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "session persists across loop Host restart");
    const persisted = await getAutonomy(restarted, cookie, agentId);
    assert(persisted.status === 200
      && persisted.body?.version === 1
      && persisted.body?.status === "Paused"
      && persisted.body?.settings?.dreaming === true
      && persisted.body?.settings?.cognitive === true
      && persisted.body?.settings?.radar === true
      && persisted.body?.settings?.worldWatch === true,
    `autonomy settings persist across Host restart: ${persisted.status} ${persisted.text}`);
    const before = Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
      database,
    ));
    await sleep(2_000);
    const after = Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
      database,
    ));
    const readiness = await request(restarted.baseUrl, "api/readiness");
    assert(readiness.status === 200
      && readiness.body?.checks?.loops?.dreamingEnabled === false
      && readiness.body?.checks?.loops?.cognitiveEnabled === false
      && readiness.body?.checks?.loops?.radarEnabled === false
      && readiness.body?.checks?.loops?.worldWatchEnabled === false
      && before === after,
    `Host env opt-in remains required after restart: ${readiness.text}`);
    pass("Host env opt-in remains required when per-Agent flags persist across restart");
  } finally {
    await stopHost(restarted);
    await new Promise((resolveClose) => radarServer.close(resolveClose));
  }
}

async function phaseModel() {
  const database = DATABASES.model;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_COGNITIVE_INTERVAL_SECONDS: "3",
  }));
  let cookie;
  let origin;
  let agentA;
  let agentB;
  let malformedVersion;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;
    await setProviderMode("valid");

    agentA = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(agentA, "sw0070-model-create-a", "Model Agent A", 100_000),
    );
    const baseCount = await providerCount();
    await sleep(1_800);
    assert((await providerCount()) === baseCount,
      "default-off ModelCognition makes no provider call");
    const defaultState = await getAutonomy(host, cookie, agentA);
    assert(defaultState.status === 200 && defaultState.body?.settings?.modelCognition === false,
      "new Agent ModelCognition defaults off");

    const enabled = await putAutonomy(host, cookie, origin, agentA, 0, allOff({ modelCognition: true }));
    assert(enabled.status === 200 && enabled.body?.version === 1,
      `ModelCognition enable returned ${enabled.status}: ${enabled.text}`);

    const committedState = await waitFor(async () => {
      if ((await providerCount()) <= baseCount) {
        return null;
      }
      const status = await request(host.baseUrl, `api/agents/${agentA}/cognition`, { cookie: cookie.cookie });
      if (status.status === 200 && status.body?.committed?.action
        && status.body.committed.action !== "Rest") {
        return status.body;
      }
      return null;
    }, { timeoutMs: 20_000, intervalMs: 200, label: "model-driven cognitive commit" });
    assert(committedState.committed.action === "Learn"
      && committedState.committed.scope === "memory"
      && committedState.committed.expectedOutcome === VALID_OUTCOME_SENTINEL,
    `model proposal validated and committed: ${JSON.stringify(committedState.committed)}`);

    const disabled = await putAutonomy(host, cookie, origin, agentA, 1, allOff());
    assert(disabled.status === 200 && disabled.body?.version === 2,
      `ModelCognition disable returned ${disabled.status}: ${disabled.text}`);
    const disabledCount = await providerCount();
    const disabledStatus = await request(host.baseUrl, `api/agents/${agentA}/cognition`, {
      cookie: cookie.cookie,
    });

    const capture = await providerCapture();
    assert(capture.count === baseCount + 1
      && capture.maxOutputTokens === 256
      && capture.messageCount === 2
      && capture.requestChars > 0 && capture.requestChars < 6000,
    `model request is bounded: ${JSON.stringify(capture)}`);

    const budget = await request(host.baseUrl, `api/agents/${agentA}/budget`, { cookie: cookie.cookie });
    assert(budget.status === 200
      && budget.body?.budget?.settledActualUnits === 40
      && budget.body?.budget?.reservedUnits === 0
      && budget.body?.budget?.availableUnits === 99_960,
    `model cycle settled through durable ledger: ${budget.status} ${budget.text}`);
    const reservation = await psql(
      `SELECT state || '|' || actual_units || '|' || idempotency_key || '|' || category
              || '|' || capability || '|' || operation || '|' || purpose
       FROM sereinwhile.budget_reservation
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'
       ORDER BY created_at DESC LIMIT 1`,
      database,
    );
    assert(reservation.startsWith("Settled|40|model-cognition:")
      && reservation.includes("|UserInteraction|model.completion|invoke|user-interaction"),
    `ledger reservation/settlement row is valid: ${reservation}`);

    const motivationRow = await waitFor(async () => {
      const row = await psql(
        `SELECT version || '|' || pending_reflections || '|' || drives::text
         FROM sereinwhile.cognitive_motivation
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
        database,
      );
      return row.includes("|") ? row : null;
    }, { timeoutMs: 8000, intervalMs: 150, label: "persisted motivation snapshot" });
    const [motivationVersionText, pendingText, drivesText] = motivationRow.split("|", 3);
    const drives = readDrives(drivesText);
    const learning = drives.find((drive) => drive.drive === "Learning");
    const maintenance = drives.find((drive) => drive.drive === "Maintenance");
    assert(Number(motivationVersionText) >= 1
      && pendingText === "0"
      && Array.isArray(drives) && drives.length === 7
      && learning && learning.level < 0.8
      && maintenance && learning.level < maintenance.level,
    `durable motivation snapshot applies verified satisfaction only on commit: ${motivationRow}`);
    await waitFor(() => psql(
      `SELECT count(*) FROM sereinwhile.host_audit_event
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'
         AND category = 'management' AND action = 'cognition.model_cycle'
         AND outcome = 'Succeeded'`,
      database,
    ).then((value) => Number(value) >= 1), {
      timeoutMs: 8000,
      intervalMs: 150,
      label: "model cycle audit",
    });

    await sleep(3_700);
    assert((await providerCount()) === disabledCount,
      "ModelCognition opt-out stops model provider calls");
    const afterDisable = await request(host.baseUrl, `api/agents/${agentA}/cognition`, {
      cookie: cookie.cookie,
    });
    assert(afterDisable.body?.version === disabledStatus.body?.version
      && afterDisable.body?.committed?.proposalId === disabledStatus.body?.committed?.proposalId,
    "ModelCognition opt-out stops further cognitive commits");
    pass("opt-in model cognition parses strict JSON, commits, settles ledger and persists motivation");

    // Malformed model output fails closed to Rest and persists pending reflection.
    agentB = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(agentB, "sw0070-model-create-b", "Model Agent B", 100_000),
    );
    await setProviderMode("malformed");
    const enabledB = await putAutonomy(host, cookie, origin, agentB, 0, allOff({ modelCognition: true }));
    assert(enabledB.status === 200 && enabledB.body?.version === 1,
      `malformed fixture Agent enable returned ${enabledB.status}: ${enabledB.text}`);
    const malformedState = await waitFor(async () => {
      const status = await request(host.baseUrl, `api/agents/${agentB}/cognition`, { cookie: cookie.cookie });
      return status.status === 200 && status.body?.pendingReflections === 1 ? status.body : null;
    }, { timeoutMs: 20_000, intervalMs: 200, label: "malformed model cycle to Rest" });
    assert(malformedState.committed == null,
      `malformed model output commits no action: ${JSON.stringify(malformedState)}`);
    // Stop the Host before the next interval tick so exactly one malformed cycle persists.
    await stopHost(host);
    await waitFor(() => psql(
      `SELECT count(*) FROM sereinwhile.host_audit_event
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}'
         AND category = 'management' AND action = 'cognition.model_cycle'
         AND outcome = 'Rest' AND error_code = 'MalformedResponse'`,
      database,
    ).then((value) => Number(value) >= 1), {
      timeoutMs: 8000,
      intervalMs: 150,
      label: "malformed cycle audit",
    });
    const malformedMotivation = await psql(
      `SELECT version || '|' || pending_reflections || '|' || drives::text
       FROM sereinwhile.cognitive_motivation
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}'`,
      database,
    );
    const [malformedVersionText, malformedPending, malformedDrivesText] = malformedMotivation.split("|", 3);
    malformedVersion = Number(malformedVersionText);
    const malformedDrives = readDrives(malformedDrivesText);
    const malformedLearning = malformedDrives.find((drive) => drive.drive === "Learning");
    assert(malformedVersion >= 1 && malformedPending === "1"
      && malformedLearning && malformedLearning.level > 0.85,
    `malformed output persists pending reflection without fake satisfaction: ${malformedMotivation}`);
    const budgetB = await psql(
      `SELECT settled_actual_units || '|' || reserved_units
       FROM sereinwhile.budget_partition
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}' AND category = 'UserInteraction'`,
      database,
    );
    assert(budgetB === "40|0",
      `malformed cycle still settles validated provider usage: ${budgetB}`);
  } finally {
    await stopHost(host);
  }

  // Restart without Host loop env: pending reflection and settings persist.
  const portPending = await pickFreePort();
  const pendingHost = startHost(database, portPending, hostEnv(database, portPending, providerRouteEnv()));
  try {
    await waitForHealth(pendingHost);
    const pending = await request(pendingHost.baseUrl, `api/agents/${agentB}/cognition`, {
      cookie: cookie.cookie,
    });
    assert(pending.status === 200 && pending.body?.pendingReflections === 1,
      `pending reflection persists across Host restart: ${pending.status} ${pending.text}`);
    const state = await getAutonomy(pendingHost, cookie, agentB);
    assert(state.status === 200 && state.body?.version === 1
      && state.body?.settings?.modelCognition === true,
    "ModelCognition opt-in persists across Host restart");
    const version = await psql(
      `SELECT version || '|' || pending_reflections FROM sereinwhile.cognitive_motivation
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}'`,
      database,
    );
    assert(version === `${malformedVersion}|1`, `stored pending state is unchanged while Host env is off: ${version}`);
  } finally {
    await stopHost(pendingHost);
  }

  // Restart with Host loop env and valid provider: load/advance/save committed state.
  const portNext = await pickFreePort();
  const nextHost = startHost(database, portNext, hostEnv(database, portNext, {
    ...providerRouteEnv(),
    SEREINWHILE_COGNITIVE_INTERVAL_SECONDS: "3",
  }));
  try {
    await setProviderMode("valid");
    await waitForHealth(nextHost);
    const committedB = await waitFor(async () => {
      const status = await request(nextHost.baseUrl, `api/agents/${agentB}/cognition`, {
        cookie: cookie.cookie,
      });
      return status.status === 200
        && status.body?.pendingReflections === 0
        && status.body?.committed?.action && status.body.committed.action !== "Rest"
        ? status.body
        : null;
    }, { timeoutMs: 20_000, intervalMs: 200, label: "post-restart model commit clears pending" });
    assert(committedB.committed.action === "Learn"
      && committedB.committed.expectedOutcome === VALID_OUTCOME_SENTINEL,
    `post-restart model cycle commits validated proposal: ${JSON.stringify(committedB.committed)}`);
    const disabledB = await request(nextHost.baseUrl, `api/agents/${agentB}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin: `http://127.0.0.1:${portNext}`,
      body: { expectedVersion: 1, settings: allOff() },
    });
    assert(disabledB.status === 200 && disabledB.body?.version === 2,
      `post-restart ModelCognition disable returned ${disabledB.status}: ${disabledB.text}`);
    const nextRow = await waitFor(async () => {
      const row = await psql(
        `SELECT version || '|' || pending_reflections || '|' || drives::text
         FROM sereinwhile.cognitive_motivation
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentB}'`,
        database,
      );
      return row.includes("|") ? row : null;
    }, { timeoutMs: 8000, intervalMs: 150, label: "post-restart motivation snapshot" });
    const [nextVersionText, nextPending, nextDrivesText] = nextRow.split("|", 3);
    const nextDrives = readDrives(nextDrivesText);
    const nextLearning = nextDrives.find((drive) => drive.drive === "Learning");
    assert(Number(nextVersionText) > malformedVersion
      && nextPending === "0"
      && nextLearning && nextLearning.level < 0.8,
    `motivation snapshot advances across restart and applies satisfaction on commit: ${nextRow}`);
    const budgetB = await request(nextHost.baseUrl, `api/agents/${agentB}/budget`, { cookie: cookie.cookie });
    assert(budgetB.status === 200
      && budgetB.body?.budget?.settledActualUnits === 80
      && budgetB.body?.budget?.reservedUnits === 0,
    `post-restart cycle settles second validated usage: ${budgetB.status} ${budgetB.text}`);
    pass("durable motivation, pending reflections and committed action persist across Host restarts");
  } finally {
    await stopHost(nextHost);
  }
}

async function phaseFailClosed() {
  const database = DATABASES.fail;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(),
    SEREINWHILE_COGNITIVE_INTERVAL_SECONDS: "3",
  }));
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    const cookie = setup.cookie;
    const origin = setup.origin;
    await setProviderMode("valid");

    const pausedId = randomUUID();
    const pausedAgent = await createManagedAgent(
      host, cookie, origin, managementAgentBody(pausedId, "sw0070-fail-paused", "Paused Loop Agent", 100_000),
    );
    const pausedEnable = await putAutonomy(host, cookie, origin, pausedId, 0, allOff({ modelCognition: true }));
    assert(pausedEnable.status === 200, "paused Agent ModelCognition enabled before pause");
    const pauseResult = await request(host.baseUrl, `api/management/agents/${pausedId}/pause`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0070-fail-pause", expectedVersion: pausedAgent.version },
    });
    assert(pauseResult.status === 200, `pause returned ${pauseResult.status}: ${pauseResult.text}`);

    const revokedId = randomUUID();
    const revokedAgent = await createManagedAgent(
      host, cookie, origin, managementAgentBody(revokedId, "sw0070-fail-revoked", "Revoked Loop Agent", 100_000),
    );
    const revokedEnable = await putAutonomy(host, cookie, origin, revokedId, 0, allOff({ modelCognition: true }));
    assert(revokedEnable.status === 200, "revoked Agent ModelCognition enabled before revoke");
    const revokeResult = await request(host.baseUrl, `api/management/agents/${revokedId}/revoke`, {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { commandId: "sw0070-fail-revoke", expectedVersion: revokedAgent.version },
    });
    assert(revokeResult.status === 200, `revoke returned ${revokeResult.status}: ${revokeResult.text}`);

    const grantId = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(grantId, "sw0070-fail-grant", "Grant Missing Agent", 100_000),
    );
    const grantEnable = await putAutonomy(host, cookie, origin, grantId, 0, allOff({ modelCognition: true }));
    assert(grantEnable.status === 200, "grant test Agent enabled");
    await psql(
      `UPDATE sereinwhile.agent_grant SET revoked = true
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${grantId}'`,
      database,
    );

    const budgetId = randomUUID();
    await createManagedAgent(
      host, cookie, origin, managementAgentBody(budgetId, "sw0070-fail-budget", "Budget Denied Agent", 1),
    );
    const budgetEnable = await putAutonomy(host, cookie, origin, budgetId, 0, allOff({ modelCognition: true }));
    assert(budgetEnable.status === 200, "budget test Agent enabled with positive 1 unit allocation");

    const baseCount = await providerCount();
    await waitFor(async () => {
      const grantAudit = await psql(
        `SELECT count(*) FROM sereinwhile.host_audit_event
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${grantId}'
           AND category = 'management' AND action = 'cognition.model_cycle'
           AND outcome = 'Failed' AND error_code = 'PolicyDenied'`,
        database,
      );
      const budgetAudit = await psql(
        `SELECT count(*) FROM sereinwhile.host_audit_event
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${budgetId}'
           AND category = 'management' AND action = 'cognition.model_cycle'
           AND outcome = 'Failed' AND error_code = 'BudgetDenied'`,
        database,
      );
      return Number(grantAudit) >= 1 && Number(budgetAudit) >= 1;
    }, { timeoutMs: 15_000, intervalMs: 300, label: "grant/budget fail-closed audits" });
    assert((await providerCount()) === baseCount,
      "paused/revoked/grant-missing/budget-denied cycles make no provider call");

    for (const [label, agentId] of [["paused", pausedId], ["revoked", revokedId], ["grant", grantId], ["budget", budgetId]]) {
      const events = Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      ));
      const motivation = Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_motivation WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      ));
      const commits = Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_commit WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentId}'`,
        database,
      ));
      assert(motivation === 0 && commits === 0,
        `${label} fail-closed path created no motivation/commit: events=${events}, motivation=${motivation}, commits=${commits}`);
      if (label === "paused" || label === "revoked") {
        assert(events === 0, `${label} Agent recorded no model cycle event`);
      }
    }
    const budgetReservationGrant = await psql(
      `SELECT count(*) FROM sereinwhile.budget_reservation
       WHERE owner_user_id = '${OWNER}' AND agent_id IN ('${grantId}', '${budgetId}')`,
      database,
    );
    assert(budgetReservationGrant === "0", "denied cycles created no budget reservation");
    pass("paused, revoked, grant-missing and budget-denied model cycles fail closed with no provider call");
  } finally {
    await stopHost(host);
  }
}

async function scanSecrets() {
  for (const database of [DATABASES.api, DATABASES.model, DATABASES.fail]) {
    const logs = hostOutputs
      .filter((entry) => entry.database === database)
      .map((entry) => entry.output())
      .join("\n");
    for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME, MALFORMED_SENTINEL, VALID_OUTCOME_SENTINEL]) {
      assert(!logs.includes(needle), `Host ${database} output leaked '${needle}'`);
    }
  }
  const auditLeaks = await psql(
    `SELECT count(*) FROM sereinwhile.host_audit_event
     WHERE strpos(to_jsonb(host_audit_event)::text, '${MALFORMED_SENTINEL}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${VALID_OUTCOME_SENTINEL}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_VALUE}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${SECRET_NAME}') > 0
        OR strpos(to_jsonb(host_audit_event)::text, '${CREDENTIAL}') > 0`,
    DATABASES.model,
  );
  assert(auditLeaks === "0", `host audit leaked ${auditLeaks} private/secret rows`);
  const malformedLeaks = await psql(
    `SELECT
       (SELECT count(*) FROM sereinwhile.cognitive_event
        WHERE strpos(to_jsonb(cognitive_event)::text, '${MALFORMED_SENTINEL}') > 0)
       + (SELECT count(*) FROM sereinwhile.cognitive_motivation
        WHERE strpos(to_jsonb(cognitive_motivation)::text, '${MALFORMED_SENTINEL}') > 0)
       + (SELECT count(*) FROM sereinwhile.cognitive_state
        WHERE strpos(to_jsonb(cognitive_state)::text, '${MALFORMED_SENTINEL}') > 0)`,
    DATABASES.model,
  );
  assert(malformedLeaks === "0", `malformed private reasoning leaked into ${malformedLeaks} rows`);
  pass("Host logs, audit and cognitive/motivation storage contain no secrets or malformed private reasoning");
}

async function phaseBrowser() {
  await setProviderMode("valid");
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
    const capture = await providerCapture();
    const env = cleanedHostEnv({
      SW0070_BASE_URL: baseUrl,
      SW0070_SCREENSHOTS: SCREENSHOTS,
      SW0070_SETUP_CODE: setupCode,
      SW0070_CREDENTIAL: CREDENTIAL,
      SW0070_SECRET_NAME: SECRET_NAME,
      SW0070_SECRET_VALUE: SECRET_VALUE,
      SW0070_OWNER: OWNER,
      SW0070_PG_BIN: cluster.pgBin.psql,
      SW0070_PG_HOST: "127.0.0.1",
      SW0070_PG_PORT: String(cluster.port),
      SW0070_PG_DB: database,
      SW0070_PG_USER: cluster.superuser,
      SW0070_PG_PASSWORD: cluster.password,
      SW0070_PROVIDER_PORT: String(providerPort),
      SW0070_PROVIDER_CAPTURE_COUNT: String(capture.count ?? 0),
    });
    const python = process.env.SW0070_PYTHON ?? "py";
    const args = python.toLowerCase().endsWith("py")
      ? ["-3", VERIFY, "--phase", "browser"]
      : [VERIFY, "--phase", "browser"];
    const browser = await run(python, args, { env, timeout: 900_000 });
    process.stdout.write(browser.stdout);
    process.stderr.write(browser.stderr);
    if (browser.timedOut || browser.code !== 0) {
      throw new Error(
        `SW-0070 browser phase failed (${browser.timedOut ? "timed out" : browser.code}):\n`
          + `${browser.stderr || browser.stdout || "no output"}`.slice(-3_000),
      );
    }
    if (host.output().includes(SECRET_VALUE) || host.output().includes(CREDENTIAL)) {
      throw new Error("browser Host output printed a secret");
    }
    pass("Cognition UI desktop/mobile light/dark/reduced-motion/zh-CN autonomy controls and screenshots passed");
  } finally {
    await stopHost(host);
  }
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0070: building Host and Web client");
  await runChecked("dotnet", ["build", HOST_PROJECT, "-c", "Release", "--nologo"], undefined, "Host build");
  await runChecked(process.execPath, npmArgs(["run", "build"]), { cwd: WEB }, "Web build");

  baseDir = await mkdtemp(join(tmpdir(), "sw0070-"));
  workDir = await mkdtemp(join(tmpdir(), "sw0070-files-"));
  assertDisposableDir(baseDir, { prefix: "sw0070-" });
  cluster = new PgCluster({ pgBin, baseDir });
  providerPort = await pickFreePort();
  providerCapturePath = join(workDir, "provider-capture.json");
  providerModePath = join(workDir, "provider-mode.txt");
  await writeFile(providerModePath, "valid", "utf8");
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
    await phaseProviderNotReady();
    await phaseDevNoAuth();
    await phaseLoops();
    await phaseModel();
    await phaseFailClosed();
    await scanSecrets();
    await phaseBrowser();

    await cluster.stop();
    started = false;
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0070: cluster did not report stopped (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0070-" });
    await rm(disposable, { recursive: true, force: true });
    const files = assertDisposableDir(workDir, { prefix: "sw0070-files-" });
    await rm(files, { recursive: true, force: true });
    console.log("SW-0070 autonomy, model cognition and UI checks passed.");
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
        console.error(`SW-0070: cluster stop failed; leaving ${baseDir} for inspection: ${error.message}`);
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
