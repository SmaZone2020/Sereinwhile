// SW-0058 deterministic backend contract suite.
// Runs offline C# contract checks, then uses a disposable PostgreSQL cluster and
// real built Host binaries against a local synthetic OpenAI-compatible provider
// and local mock MCP stdio server. No live/paid call, real secret, Docker volume
// or browser UI is used. Every child process and the cluster are removed in
// cleanup and all waits have explicit bounded timeouts.

import { spawn } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { existsSync } from "node:fs";
import { mkdir, mkdtemp, readFile, rm, unlink, writeFile } from "node:fs/promises";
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
const UNIT_PROJECT = join(HERE, "ContractChecks.csproj");
const SYNTHETIC_PROVIDER = join(HERE, "synthetic-provider.mjs");
const MOCK_MCP_SERVER = join(HERE, "mock-mcp-server.mjs");

const OWNER = "owner-sw0058";
const SECRET_NAME = "SEREINWHILE_SW0058_API_KEY";
const SECRET_VALUE = "sw0058-provider-secret-sentinel";
const CREDENTIAL = "sw0058-owner-passphrase-SECRET";
const IMAGE_BASE64 = "iVBORw0KGgo=";
const DATABASES = { main: "sw0058_main", loops: "sw0058_loops" };

const children = new Set();
let cluster;
let baseDir;
let workDir;
let providerPort;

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

const sleep = (ms) => new Promise((resolveWait) => setTimeout(resolveWait, ms));

function track(child) {
  children.add(child);
  child.once("close", () => children.delete(child));
  return child;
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

function providerRouteEnv(port = 1) {
  return {
    SEREINWHILE_PROVIDER: "synthetic",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: `http://127.0.0.1:${port}/v1/chat/completions`,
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
    SEREINWHILE_DEADLINE_SECONDS: "10",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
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
  return {
    child,
    state,
    output: () => state.stdout + state.stderr,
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

async function startSyntheticProvider(port, capturePath) {
  const child = track(spawn(process.execPath, [SYNTHETIC_PROVIDER], {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env: cleanedHostEnv({
      SW0058_PROVIDER_PORT: String(port),
      SW0058_PROVIDER_CAPTURE: capturePath,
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
      const response = await fetch(`http://127.0.0.1:${port}/health`, {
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

function ownerTenant(owner) {
  const hash = createHash("sha256").update(`sereinwhile-tenant:${owner}`, "utf8").digest();
  const g1 = Buffer.from(hash.subarray(0, 4)).reverse().toString("hex");
  const g2 = Buffer.from(hash.subarray(4, 6)).reverse().toString("hex");
  const g3 = Buffer.from(hash.subarray(6, 8)).reverse().toString("hex");
  const g4 = hash.subarray(8, 10).toString("hex");
  const g5 = hash.subarray(10, 16).toString("hex");
  return `${g1}-${g2}-${g3}-${g4}-${g5}`;
}

function sha256Hex(value) {
  return createHash("sha256").update(value, "utf8").digest("hex");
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

function parseSseEvents(text) {
  const events = [];
  for (const line of text.split(/\r?\n/)) {
    if (!line.startsWith("data:")) {
      continue;
    }
    const payload = line.slice(5).trim();
    if (!payload || payload === "[DONE]") {
      continue;
    }
    events.push(JSON.parse(payload));
  }
  return events;
}

async function readCapture(capturePath) {
  return JSON.parse(await readFile(capturePath, "utf8"));
}

async function main() {
  const watchdog = setTimeout(() => {
    console.error("SW-0058: global runner timeout exceeded; terminating children.");
    for (const child of [...children]) {
      try {
        child.kill();
      } catch {
        // Already exited.
      }
    }
    process.exit(1);
  }, 300_000);
  watchdog.unref();

  const unit = await runChecked(
    "dotnet",
    ["run", "--project", UNIT_PROJECT, "-c", "Release"],
    {},
    "SW-0058 unit checks",
  );
  for (const line of unit.stdout.split(/\r?\n/)) {
    if (line.startsWith("PASS ") || line.startsWith("SW-0058 ")) {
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

  baseDir = await mkdtemp(join(tmpdir(), "sw0058-"));
  workDir = await mkdtemp(join(tmpdir(), "sw0058-files-"));
  assertDisposableDir(baseDir, { prefix: "sw0058-" });
  assertDisposableDir(workDir, { prefix: "sw0058-files-" });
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
    await phaseLoops();

    await cluster.stop();
    started = false;
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(`SW-0058: cluster did not report stopped (exit ${status.code}).`);
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0058-" });
    await rm(disposable, { recursive: true, force: true });
    console.log("SW-0058 contract suite passed.");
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
        console.error(`SW-0058: cluster stop failed: ${error.message}`);
      }
    }
    for (const dir of [baseDir, workDir]) {
      if (!dir) {
        continue;
      }
      try {
        await rm(dir, { recursive: true, force: true });
      } catch (error) {
        console.error(`SW-0058: temp cleanup failed: ${error.message}`);
      }
    }
  }
}

async function phaseMain() {
  const database = DATABASES.main;
  const agentA = randomUUID();
  const agentB = randomUUID();
  const watchRoot = join(workDir, "watch-root");
  const watchDocs = join(watchRoot, "docs");
  const watchOther = join(watchRoot, "other");
  await mkdir(watchDocs, { recursive: true });
  await mkdir(watchOther, { recursive: true });

  const mcpConfigPath = join(workDir, "sw0058-mcp.json");
  await writeFile(
    mcpConfigPath,
    JSON.stringify({
      servers: [
        {
          id: "mock",
          command: process.execPath,
          arguments: [MOCK_MCP_SERVER],
          allowedTools: ["echo", "fail"],
          environmentVariables: process.env.SystemRoot ? { SystemRoot: process.env.SystemRoot } : {},
        },
      ],
    }),
    "utf8",
  );
  const watchConfigPath = join(workDir, "sw0058-watch.json");
  await writeFile(
    watchConfigPath,
    JSON.stringify({
      watches: [
        {
          id: "main-watch",
          agentId: agentA,
          projectId: "watch-proj",
          rootPath: watchRoot,
          relativePrefixes: ["docs"],
          includeExtensions: [".txt"],
          recursive: true,
        },
      ],
    }),
    "utf8",
  );

  const providerCapturePath = join(workDir, "provider-capture.json");
  providerPort = await pickFreePort();
  await startSyntheticProvider(providerPort, providerCapturePath);

  const port = await pickFreePort();
  const host1 = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(providerPort),
    SEREINWHILE_MCP_CONFIG_FILE: mcpConfigPath,
    SEREINWHILE_WORLD_WATCH_CONFIG_FILE: watchConfigPath,
  }));
  let cookie;
  let origin;

  try {
    await waitForHealth(host1);
    const readiness = await request(host1.baseUrl, "api/readiness");
    assert(
      readiness.status === 200
      && readiness.body?.status === "ready"
      && readiness.body?.checks?.loops?.dreamingEnabled === false
      && readiness.body?.checks?.loops?.cognitiveEnabled === false,
      "readiness is ready with all background loops default-off",
    );
    const setup = await completeSetup(host1, port);
    cookie = setup.cookie;
    origin = setup.origin;

    const createdA = await createManagedAgent(
      host1,
      cookie,
      origin,
      managementAgentBody(agentA, "sw0058-create-a", "Contract Agent A", 500_000),
    );
    assert(createdA.agentId === agentA && createdA.wasIdempotent === false, "Agent A created");
    const createdB = await createManagedAgent(
      host1,
      cookie,
      origin,
      managementAgentBody(agentB, "sw0058-create-b", "Contract Agent B", 100_000),
    );
    assert(createdB.agentId === agentB, "Agent B created");

    const badUnsupportedEvent = randomUUID();
    const badPayloadEvent = randomUUID();
    await psql(
      `
      INSERT INTO sereinwhile.outbox
        (tenant_id, event_id, event_type, payload, occurred_at, processed, processed_at)
      VALUES
        ('${ownerTenant(OWNER)}', '${badUnsupportedEvent}', 'sw0058.unknown', '{}'::jsonb, now(), false, NULL),
        ('${ownerTenant(OWNER)}', '${badPayloadEvent}', 'task.approval.requested',
         '{"ownerUserId":"attacker","agentId":"${agentB}","kind":"Approval","title":"bad","body":"bad","evidenceRefs":["x"],"topic":"tasks"}'::jsonb,
         now(), false, NULL);
      `,
      database,
    );

    await checkProfileEndpoints(host1, cookie, origin, agentA, agentB);
    await checkWorldEndpoints(host1, cookie, origin, agentA, agentB);
    const approvalState = await checkTaskAndApprovalEndpoints(host1, cookie, origin, agentA, agentB);
    await checkEvolutionEndpoints(host1, cookie, origin, agentA, agentB);
    const toolState = await checkToolsEndpoints(
      host1,
      cookie,
      origin,
      agentA,
      createdA.version,
      approvalState,
    );
    await checkRadarEndpoints(host1, cookie, origin, agentA, agentB);
    await checkOutboxInboxProjection(
      host1,
      cookie,
      origin,
      agentA,
      agentB,
      database,
      badUnsupportedEvent,
      badPayloadEvent,
    );
    await checkWorldWatcher(host1, cookie, origin, watchDocs, watchOther, agentA);
    await checkImageDisabled(host1, cookie, origin, providerCapturePath);
    pass(`profile, world, tasks/approvals, evolution, tools (${toolState}), Radar, outbox/inbox and watcher contracts`);
  } finally {
    await stopHost(host1);
  }

  // Restart the same database with image input and reasoning effort enabled to
  // verify session persistence and chat serialization through the real Host.
  const port2 = await pickFreePort();
  const host2 = startHost(database, port2, hostEnv(database, port2, {
    ...providerRouteEnv(providerPort),
    SEREINWHILE_IMAGE_INPUT: "1",
    SEREINWHILE_REASONING_EFFORT: "medium",
    SEREINWHILE_EFFORT_OPTIONS: "low,medium,high",
  }));
  const origin2 = `http://127.0.0.1:${port2}`;
  try {
    await waitForHealth(host2);
    const me = await request(host2.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "owner session persists across Host restart");

    const deniedCapabilities = await request(host2.baseUrl, "api/chat/capabilities");
    assert(deniedCapabilities.status === 401,
      `capabilities require owner auth (${deniedCapabilities.status})`);
    const capabilities = await request(host2.baseUrl, "api/chat/capabilities", { cookie: cookie.cookie });
    assert(capabilities.status === 200
      && capabilities.body?.imageInputEnabled === true
      && capabilities.body?.maxImagesPerMessage === 4
      && capabilities.body?.maxImageBytes === 1500000
      && Array.isArray(capabilities.body?.allowedImageMediaTypes)
      && capabilities.body.allowedImageMediaTypes.join(",") === "image/png,image/jpeg,image/webp,image/gif"
      && capabilities.body?.defaultReasoningEffort === "medium"
      && Array.isArray(capabilities.body?.effortOptions)
      && capabilities.body.effortOptions.join(",") === "low,medium,high",
    `owner chat capabilities are bounded: ${capabilities.status} ${capabilities.text}`);
    for (const forbidden of [SECRET_VALUE, SECRET_NAME, CREDENTIAL, "endpoint", "price"]) {
      assert(!capabilities.text.includes(forbidden),
        `capabilities expose no secret/endpoint/price field '${forbidden}'`);
    }

    const conversationId = randomUUID();
    const conversation = await request(host2.baseUrl, `api/agents/${agentA}/conversations`, {
      method: "POST",
      cookie: cookie.cookie,
      origin: origin2,
      body: { conversationId, title: "Vision contract" },
    });
    assert(conversation.status === 200 && conversation.body?.conversationId === conversationId,
      `conversation create returned ${conversation.status}: ${conversation.text}`);

    const sent = await request(host2.baseUrl, `api/conversations/${conversationId}/messages`, {
      method: "POST",
      cookie: cookie.cookie,
      origin: origin2,
      body: {
        messageId: randomUUID(),
        text: "Describe image",
        idempotencyKey: "sw0058-vision-1",
        images: [{ mediaType: "image/png", base64Data: IMAGE_BASE64 }],
      },
    });
    assert(sent.status === 200, `chat image send returned ${sent.status}: ${sent.text}`);
    const events = parseSseEvents(sent.text);
    const completed = events.find((event) => event.type === "completed");
    assert(completed && completed.message?.content === "Synthetic vision answer.",
      `chat stream completed with synthetic answer: ${sent.text.slice(0, 400)}`);
    assert(completed.usage?.inputTokens === 10 && completed.usage?.outputTokens === 5,
      "chat stream reports validated usage");
    assert(events.some((event) => event.type === "accepted")
      && events.some((event) => event.type === "started"),
      "chat stream emitted accepted/started events");

    assert(existsSync(providerCapturePath), "synthetic provider captured the chat request");
    const capture = await readCapture(providerCapturePath);
    assert(capture.count === 1, `synthetic provider request count is 1 (${capture.count})`);
    assert(capture.body?.reasoning_effort === "medium",
      "Host serializes configured reasoning effort");
    const userMessage = (capture.body?.messages ?? [])
      .find((message) => message?.role === "user" && Array.isArray(message?.content));
    assert(userMessage, "provider received multimodal user content array");
    assert(userMessage.content.some((part) => part?.type === "text" && part?.text === "Describe image"),
      "provider received user text part");
    assert(
      userMessage.content.some((part) =>
        part?.type === "image_url"
        && part?.image_url?.url === `data:image/png;base64,${IMAGE_BASE64}`),
      "provider received validated image data URL",
    );
    assert(!JSON.stringify(capture).includes(SECRET_VALUE)
      && !JSON.stringify(capture).includes(CREDENTIAL),
      "provider request contains no host secret or owner credential");

    const history = await request(host2.baseUrl, `api/conversations/${conversationId}`, {
      cookie: cookie.cookie,
    });
    assert(history.status === 200 && history.body?.messages?.length === 2,
      `conversation history has two messages: ${history.text.slice(0, 300)}`);
    assert(history.body.messages[0].content === "Describe image"
      && history.body.messages[1].content === "Synthetic vision answer.",
      "conversation history persists user and assistant text");
    const storedImages = history.body.messages[0].images;
    assert(Array.isArray(storedImages) && storedImages.length === 1
      && typeof storedImages[0].imageId === "string"
      && storedImages[0].mediaType === "image/png"
      && storedImages[0].byteLength === 8,
    `conversation history returns bounded image metadata: ${history.text.slice(0, 400)}`);
    assert(Array.isArray(history.body.messages[1].images) && history.body.messages[1].images.length === 0,
      "assistant messages carry no image metadata");
    assert(!history.text.includes(IMAGE_BASE64), "conversation history does not persist image payload");

    const imagePath = `api/conversations/${conversationId}/messages/${history.body.messages[0].messageId}`
      + `/images/${storedImages[0].imageId}`;
    const imageResponse = await fetch(`${host2.baseUrl}${imagePath}`, {
      headers: { cookie: cookie.cookie },
      redirect: "error",
      signal: AbortSignal.timeout(30_000),
    });
    const imageBytes = Buffer.from(await imageResponse.arrayBuffer());
    assert(imageResponse.status === 200, `stored image endpoint returned ${imageResponse.status}`);
    assert(imageResponse.headers.get("content-type") === "image/png",
      `stored image content type (${imageResponse.headers.get("content-type")})`);
    assert(imageResponse.headers.get("x-content-type-options") === "nosniff",
      "stored image endpoint sends nosniff");
    assert(imageResponse.headers.get("cache-control") === "no-store",
      `stored image endpoint sends no-store (${imageResponse.headers.get("cache-control")})`);
    assert(imageBytes.equals(Buffer.from(IMAGE_BASE64, "base64")),
      "stored image endpoint returns the exact uploaded bytes");
    const imageUnauthorized = await fetch(`${host2.baseUrl}${imagePath}`, {
      redirect: "error",
      signal: AbortSignal.timeout(30_000),
    });
    assert(imageUnauthorized.status === 401,
      `stored image endpoint requires owner auth (${imageUnauthorized.status})`);
    const imageMissing = await request(
      host2.baseUrl,
      `api/conversations/${conversationId}/messages/${history.body.messages[0].messageId}/images/${randomUUID()}`,
      { cookie: cookie.cookie },
    );
    assert(imageMissing.status === 404 && imageMissing.body?.error === "ImageNotFound",
      `missing image returns typed 404 (${imageMissing.status}: ${imageMissing.text})`);
    const imageWrongConversation = await request(
      host2.baseUrl,
      `api/conversations/${randomUUID()}/messages/${history.body.messages[0].messageId}/images/${storedImages[0].imageId}`,
      { cookie: cookie.cookie },
    );
    assert(imageWrongConversation.status === 404,
      `cross-conversation image lookup is reported not found (${imageWrongConversation.status})`);

    const providerCountBeforeInvalid = capture.count;
    const invalidCases = [
      {
        label: "unsupported media type",
        body: {
          messageId: randomUUID(),
          text: "bad image",
          idempotencyKey: "sw0058-vision-bad-1",
          images: [{ mediaType: "image/svg+xml", base64Data: IMAGE_BASE64 }],
        },
        status: 400,
      },
      {
        label: "invalid base64",
        body: {
          messageId: randomUUID(),
          text: "bad image",
          idempotencyKey: "sw0058-vision-bad-2",
          images: [{ mediaType: "image/png", base64Data: "not-base64!" }],
        },
        status: 400,
      },
      {
        label: "too many images",
        body: {
          messageId: randomUUID(),
          text: "bad image",
          idempotencyKey: "sw0058-vision-bad-3",
          images: Array.from({ length: 5 }, () => ({ mediaType: "image/png", base64Data: IMAGE_BASE64 })),
        },
        status: 400,
      },
      {
        label: "unexpected image field",
        body: {
          messageId: randomUUID(),
          text: "bad image",
          idempotencyKey: "sw0058-vision-bad-4",
          images: [{ mediaType: "image/png", base64Data: IMAGE_BASE64, url: "https://example.org/x" }],
        },
        status: 400,
      },
    ];
    for (const invalid of invalidCases) {
      const response = await request(host2.baseUrl, `api/conversations/${conversationId}/messages`, {
        method: "POST",
        cookie: cookie.cookie,
        origin: origin2,
        body: invalid.body,
      });
      assert(response.status === invalid.status,
        `${invalid.label} returned ${response.status}: ${response.text.slice(0, 200)}`);
    }
    const captureAfterInvalid = await readCapture(providerCapturePath);
    assert(captureAfterInvalid.count === providerCountBeforeInvalid,
      "invalid image requests never call the provider");
    const historyAfterInvalid = await request(host2.baseUrl, `api/conversations/${conversationId}`, {
      cookie: cookie.cookie,
    });
    assert(historyAfterInvalid.body?.messages?.length === 2, "invalid image requests persist no message");
    pass("image input validation and reasoning-effort serialization through Host chat");

    const effortConversationId = randomUUID();
    const effortConversation = await request(host2.baseUrl, `api/agents/${agentA}/conversations`, {
      method: "POST",
      cookie: cookie.cookie,
      origin: origin2,
      body: { conversationId: effortConversationId, title: "Per-request effort" },
    });
    assert(effortConversation.status === 200, "effort conversation created");
    const captureBeforeEffort = await readCapture(providerCapturePath);
    const effortSend = await request(host2.baseUrl, `api/conversations/${effortConversationId}/messages`, {
      method: "POST",
      cookie: cookie.cookie,
      origin: origin2,
      body: {
        messageId: randomUUID(),
        text: "Use high effort",
        idempotencyKey: "sw0058-effort-high",
        reasoningEffort: "high",
      },
    });
    assert(effortSend.status === 200 && parseSseEvents(effortSend.text).some((event) => event.type === "completed"),
      `per-request high effort stream completes: ${effortSend.text.slice(0, 300)}`);
    const captureAfterEffort = await readCapture(providerCapturePath);
    assert(captureAfterEffort.count === captureBeforeEffort.count + 1
      && captureAfterEffort.body?.reasoning_effort === "high",
    `per-request reasoning effort reaches provider: ${JSON.stringify(captureAfterEffort.body?.reasoning_effort)}`);
    for (const [label, effort] of [
      ["unsupported", "extreme"],
      ["disabled", "max"],
      ["empty", ""],
    ]) {
      const rejected = await request(host2.baseUrl, `api/conversations/${effortConversationId}/messages`, {
        method: "POST",
        cookie: cookie.cookie,
        origin: origin2,
        body: {
          messageId: randomUUID(),
          text: "Bad effort",
          idempotencyKey: `sw0058-effort-${label}`,
          reasoningEffort: effort,
        },
      });
      assert(rejected.status === 400 && rejected.body?.error === "InvalidRequest"
        && typeof rejected.body?.message === "string" && rejected.body.message.length > 0,
      `${label} reasoning effort rejected before SSE (${rejected.status}: ${rejected.text})`);
    }
    const captureAfterRejected = await readCapture(providerCapturePath);
    assert(captureAfterRejected.count === captureAfterEffort.count,
      "rejected reasoning effort makes no provider call");
    const effortHistory = await request(host2.baseUrl, `api/conversations/${effortConversationId}`, {
      cookie: cookie.cookie,
    });
    assert(effortHistory.body?.messages?.length === 2,
      "rejected reasoning effort persists no message");
    pass("per-request reasoning effort validation and provider forwarding through Host chat");
  } finally {
    await stopHost(host2);
  }
}

async function checkProfileEndpoints(host, cookie, origin, agentA, agentB) {
  const initial = await request(host.baseUrl, `api/agents/${agentA}/profile/persona`, { cookie: cookie.cookie });
  assert(initial.status === 200 && initial.body?.persona == null, "persona starts unset");

  const persona = await request(host.baseUrl, `api/agents/${agentA}/profile/persona`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: {
      name: "Lvy Ma",
      tone: "calm and precise",
      instructions: ["Be concise.", "Cite evidence."],
      requestedPermissions: ["model.completion"],
    },
  });
  assert(persona.status === 200
    && persona.body?.name === "Lvy Ma"
    && persona.body?.version === 1
    && persona.body?.instructions?.length === 2
    && persona.body?.requestedPermissions?.length === 1
    && persona.body.requestedPermissions[0] === "model.completion",
  `persona replacement returned ${persona.status}: ${persona.text}`);

  const denied = await request(host.baseUrl, `api/agents/${agentA}/profile/persona`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: {
      name: "Lvy Ma",
      tone: "calm",
      instructions: ["Try to widen permissions."],
      requestedPermissions: ["tool.execute"],
    },
  });
  assert(denied.status === 403 && denied.body?.error === "Denied",
    "persona cannot request unowned permissions");

  const invalid = await request(host.baseUrl, `api/agents/${agentA}/profile/persona`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: {
      name: "Lvy Ma",
      tone: "calm",
      instructions: ["bad\u0007instruction"],
    },
  });
  assert(invalid.status === 400, "persona rejects disallowed control characters");

  const extraField = await request(host.baseUrl, `api/agents/${agentA}/profile/persona`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: {
      name: "Lvy Ma",
      tone: "calm",
      instructions: ["ok"],
      ownerUserId: "attacker",
    },
  });
  assert(extraField.status === 400, "persona rejects unknown fields");

  const otherPersona = await request(host.baseUrl, `api/agents/${agentB}/profile/persona`, {
    cookie: cookie.cookie,
  });
  assert(otherPersona.status === 200 && otherPersona.body?.persona == null,
    "persona is Agent-scoped");

  const fact = await request(host.baseUrl, `api/agents/${agentA}/profile/facts/timezone`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: { value: "Asia/Shanghai", source: "owner" },
  });
  assert(fact.status === 200 && fact.body?.value === "Asia/Shanghai" && fact.body?.version === 1,
    `profile fact create returned ${fact.status}: ${fact.text}`);
  const updatedFact = await request(host.baseUrl, `api/agents/${agentA}/profile/facts/timezone`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: { value: "UTC", source: "owner" },
  });
  assert(updatedFact.status === 200 && updatedFact.body?.value === "UTC" && updatedFact.body?.version === 2,
    "profile fact update increments version");
  const readFact = await request(host.baseUrl, `api/agents/${agentA}/profile/facts/timezone`, {
    cookie: cookie.cookie,
  });
  assert(readFact.status === 200 && readFact.body?.fact?.value === "UTC" && readFact.body?.fact?.version === 2,
    "profile fact read returns stored value/version");
  const missingFact = await request(host.baseUrl, `api/agents/${agentA}/profile/facts/missing`, {
    cookie: cookie.cookie,
  });
  assert(missingFact.status === 200 && missingFact.body?.fact == null, "missing profile fact returns null");
  const factsList = await request(host.baseUrl, `api/agents/${agentA}/profile/facts`, {
    cookie: cookie.cookie,
  });
  assert(factsList.status === 200
    && Array.isArray(factsList.body?.facts)
    && factsList.body.facts.length === 1
    && factsList.body.facts[0].key === "timezone"
    && factsList.body.facts[0].value === "UTC"
    && factsList.body.facts[0].version === 2,
  `profile facts list returned ${factsList.status}: ${factsList.text}`);
  const otherFacts = await request(host.baseUrl, `api/agents/${agentB}/profile/facts`, {
    cookie: cookie.cookie,
  });
  assert(otherFacts.status === 200
    && Array.isArray(otherFacts.body?.facts)
    && otherFacts.body.facts.length === 0,
  "profile facts list is Agent-scoped");
  const unknownAgent = await request(host.baseUrl, `api/agents/${randomUUID()}/profile/persona`, {
    cookie: cookie.cookie,
  });
  assert(unknownAgent.status === 404 && unknownAgent.body?.error === "AgentNotFound",
    "profile rejects unknown Agent");
  const unknownAgentFacts = await request(host.baseUrl, `api/agents/${randomUUID()}/profile/facts`, {
    cookie: cookie.cookie,
  });
  assert(unknownAgentFacts.status === 404 && unknownAgentFacts.body?.error === "AgentNotFound",
    "profile facts list rejects unknown Agent");
  pass("profile persona/facts endpoints enforce validation, permissions and Agent scope");
}

async function checkWorldEndpoints(host, cookie, origin, agentA, agentB) {
  const claimId = randomUUID();
  const sourceHash = sha256Hex("world-source-1");
  const past = new Date(Date.now() - 60_000).toISOString();
  const future = new Date(Date.now() + 3_600_000).toISOString();
  const claimBody = {
    claimId,
    projectId: "proj-a",
    subject: "service",
    predicate: "status",
    value: "green",
    validFrom: past,
    sourceKind: "test",
    sourceReference: "ref-1",
    sourceHash,
    sourceObservedAt: past,
  };
  const created = await request(host.baseUrl, `api/agents/${agentA}/world/claims`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: claimBody,
  });
  assert(created.status === 200
    && created.body?.claim?.claimId === claimId
    && created.body?.claim?.status === "Active"
    && created.body?.claim?.source?.contentHash === sourceHash
    && created.body?.claim?.version === 1,
  `world claim create returned ${created.status}: ${created.text}`);

  const conflict = await request(host.baseUrl, `api/agents/${agentA}/world/claims`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { ...claimBody, claimId: randomUUID(), value: "red" },
  });
  assert(conflict.status === 409 && conflict.body?.conflict?.value === "green",
    "overlapping world claim with different value conflicts");

  const recall = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims?projectId=proj-a`,
    { cookie: cookie.cookie },
  );
  assert(recall.status === 200 && recall.body?.claims?.length === 1
    && recall.body.claims[0].claimId === claimId,
  "world recall returns active claim");

  const missingProject = await request(host.baseUrl, `api/agents/${agentA}/world/claims`, {
    cookie: cookie.cookie,
  });
  assert(missingProject.status === 400, "world recall requires projectId");

  const getClaim = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${claimId}?projectId=proj-a`,
    { cookie: cookie.cookie },
  );
  assert(getClaim.status === 200 && getClaim.body?.value === "green", "world get returns claim");
  const projects = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/projects`,
    { cookie: cookie.cookie },
  );
  assert(projects.status === 200
    && Array.isArray(projects.body?.projects)
    && projects.body.projects.length === 1
    && projects.body.projects[0] === "proj-a",
  `world projects list returned ${projects.status}: ${projects.text}`);
  const otherProjects = await request(
    host.baseUrl,
    `api/agents/${agentB}/world/projects`,
    { cookie: cookie.cookie },
  );
  assert(otherProjects.status === 200
    && Array.isArray(otherProjects.body?.projects)
    && otherProjects.body.projects.length === 0,
  "world projects are Agent-scoped");
  const getNoProject = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${claimId}`,
    { cookie: cookie.cookie },
  );
  assert(getNoProject.status === 400, "world get requires projectId");
  const missingClaim = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${randomUUID()}?projectId=proj-a`,
    { cookie: cookie.cookie },
  );
  assert(missingClaim.status === 404 && missingClaim.body?.error === "NotFound", "missing world claim 404");

  const otherRecall = await request(
    host.baseUrl,
    `api/agents/${agentB}/world/claims?projectId=proj-a`,
    { cookie: cookie.cookie },
  );
  assert(otherRecall.status === 200 && otherRecall.body?.claims?.length === 0,
    "world claims are Agent-scoped");

  const superseded = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${claimId}/supersede`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { projectId: "proj-a" },
    },
  );
  assert(superseded.status === 200 && superseded.body?.claim?.status === "Superseded",
    `world supersede returned ${superseded.status}: ${superseded.text}`);
  const recallAfterSupersede = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims?projectId=proj-a`,
    { cookie: cookie.cookie },
  );
  assert(recallAfterSupersede.status === 200 && recallAfterSupersede.body?.claims?.length === 0,
    "superseded claim leaves active recall");

  const deleted = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${claimId}/delete`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { projectId: "proj-a" },
    },
  );
  assert(deleted.status === 204, `world delete returned ${deleted.status}`);
  const deleteAgain = await request(
    host.baseUrl,
    `api/agents/${agentA}/world/claims/${claimId}/delete`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { projectId: "proj-a" },
    },
  );
  assert(deleteAgain.status === 204,
    `deleting an already deleted claim is idempotent (${deleteAgain.status})`);

  const badClaim = await request(host.baseUrl, `api/agents/${agentA}/world/claims`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { ...claimBody, claimId: randomUUID(), sourceHash: "not-hex", validFrom: future },
  });
  assert(badClaim.status === 400, "world claim rejects invalid hash/times");
  pass("world claim remember/recall/get/conflict/supersede/delete and scope contracts");
}

async function checkTaskAndApprovalEndpoints(host, cookie, origin, agentA, agentB) {
  const taskId = randomUUID();
  const future = new Date(Date.now() + 3_600_000).toISOString();
  const created = await request(host.baseUrl, `api/agents/${agentA}/tasks`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      taskId,
      title: "Plan task",
      steps: [
        { stepId: "s1", description: "Step one" },
        { stepId: "s2", description: "Step two" },
      ],
      deadline: future,
      maxCheckpoints: 2,
    },
  });
  assert(created.status === 200 && created.body?.task?.taskId === taskId
    && created.body?.task?.state === "Created"
    && created.body?.task?.nextStepIndex === 0,
  `task create returned ${created.status}: ${created.text}`);
  const fetched = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}`, { cookie: cookie.cookie });
  assert(fetched.status === 200 && fetched.body?.task?.taskId === taskId, "task get returns task");
  assert(fetched.body.task.title === "Plan task"
    && fetched.body.task.steps?.length === 2
    && Array.isArray(fetched.body.task.approvals)
    && fetched.body.task.approvals.length === 0
    && fetched.body.task.maxCheckpoints === 2
    && fetched.body.task.version === 1
    && fetched.body.task.expired === false,
  `task detail includes plan, approvals and version: ${fetched.text}`);
  const listed = await request(host.baseUrl, `api/agents/${agentA}/tasks`, { cookie: cookie.cookie });
  assert(listed.status === 200
    && listed.body?.tasks?.some((task) => task.taskId === taskId
      && task.title === "Plan task"
      && task.steps?.length === 2
      && Array.isArray(task.approvals)),
  `task list returns bounded detail: ${listed.status} ${listed.text}`);
  const otherAgentList = await request(host.baseUrl, `api/agents/${agentB}/tasks`, {
    cookie: cookie.cookie,
  });
  assert(otherAgentList.status === 200 && otherAgentList.body?.tasks?.length === 0,
    "task list is Agent-scoped");
  const otherAgentDetail = await request(host.baseUrl, `api/agents/${agentB}/tasks/${taskId}`, {
    cookie: cookie.cookie,
  });
  assert(otherAgentDetail.status === 404 && otherAgentDetail.body?.error === "NotFound",
    "task detail is Agent-scoped");
  const missingTask = await request(host.baseUrl, `api/agents/${agentA}/tasks/${randomUUID()}`, {
    cookie: cookie.cookie,
  });
  assert(missingTask.status === 404 && missingTask.body?.error === "NotFound", "missing task 404");

  const approvalOnCreated = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/approvals`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { toolName: "mock:echo", resource: "workspace/reports/q1.txt", class: "External", reason: "x" },
  });
  assert(approvalOnCreated.status === 409 && approvalOnCreated.body?.error === "InvalidState",
    "approval request requires running task");

  const started = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/start`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
  });
  assert(started.status === 200 && started.body?.task?.state === "Running", "task start transitions Running");
  const startAgain = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/start`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
  });
  assert(startAgain.status === 409 && startAgain.body?.error === "InvalidState", "task start rejects non-created state");

  const outOfOrder = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/checkpoint`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { stepId: "s2", output: "wrong step" },
  });
  assert(outOfOrder.status === 400, "out-of-order checkpoint rejected");
  const first = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/checkpoint`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { stepId: "s1", output: "first" },
  });
  assert(first.status === 200 && first.body?.task?.state === "Running"
    && first.body?.task?.nextStepIndex === 1
    && first.body?.task?.checkpoints?.length === 1,
  "first checkpoint advances step index");
  const second = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/checkpoint`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { stepId: "s2", output: "second" },
  });
  assert(second.status === 200 && second.body?.task?.state === "Completed"
    && second.body?.task?.nextStepIndex === 2
    && second.body?.task?.checkpoints?.length === 2,
  "second checkpoint completes task");
  const cancelCompleted = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/cancel`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
  });
  assert(cancelCompleted.status === 409 && cancelCompleted.body?.error === "InvalidState",
    "completed task cannot be cancelled");
  const checkpointCompleted = await request(host.baseUrl, `api/agents/${agentA}/tasks/${taskId}/checkpoint`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { stepId: "s1", output: "late" },
  });
  assert(checkpointCompleted.status === 409, "checkpoint after completion rejected");

  const invalidCreate = await request(host.baseUrl, `api/agents/${agentA}/tasks`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { title: "Invalid", steps: [], deadline: future },
  });
  assert(invalidCreate.status === 400, "task with no steps rejected");

  const approvalTaskId = randomUUID();
  const approvalTask = await request(host.baseUrl, `api/agents/${agentA}/tasks`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      taskId: approvalTaskId,
      title: "External approval task",
      steps: [{ stepId: "s1", description: "Run external tool" }],
      deadline: future,
      maxCheckpoints: 1,
    },
  });
  assert(approvalTask.status === 200, "approval task created");
  const approvalStarted = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/start`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(approvalStarted.status === 200 && approvalStarted.body?.task?.state === "Running",
    "approval task started");

  const invalidApproval = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { toolName: "mock:echo", resource: "workspace/reports/q1.txt", class: "Bogus", reason: "x" },
    },
  );
  assert(invalidApproval.status === 400, "invalid approval class rejected");
  const approval = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: {
        toolName: "mock:echo",
        resource: "workspace/reports/q1.txt",
        class: "External",
        reason: "Run external echo",
        lifetimeSeconds: 600,
      },
    },
  );
  assert(approval.status === 200
    && approval.body?.approval?.state === "Pending"
    && approval.body?.approval?.scope?.toolName === "mock:echo"
    && approval.body?.approval?.scope?.resource === "workspace/reports/q1.txt"
    && approval.body?.approval?.scope?.class === "External",
  `approval request returned ${approval.status}: ${approval.text}`);
  const approvalId = approval.body.approval.approvalId;
  const detailWithApproval = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}`,
    { cookie: cookie.cookie },
  );
  assert(detailWithApproval.status === 200
    && detailWithApproval.body?.task?.approvals?.length === 1
    && detailWithApproval.body.task.approvals[0].approvalId === approvalId
    && detailWithApproval.body.task.approvals[0].state === "Pending"
    && detailWithApproval.body.task.approvals[0].scope.toolName === "mock:echo",
  "task detail includes pending approval card with exact scope");

  const badDecision = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals/${approvalId}/decision`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { decision: "Maybe" },
    },
  );
  assert(badDecision.status === 400, "invalid approval decision rejected");
  const unknownApproval = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals/${randomUUID()}/decision`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { decision: "Approved" },
    },
  );
  assert(unknownApproval.status === 404, "unknown approval decision returns 404");
  const approved = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals/${approvalId}/decision`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { decision: "Approved" },
    },
  );
  assert(approved.status === 200
    && approved.body?.approval?.state === "Approved"
    && approved.body?.approval?.decidedBy === OWNER,
  `approval decision returned ${approved.status}: ${approved.text}`);
  const decideAgain = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}/approvals/${approvalId}/decision`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { decision: "Rejected" },
    },
  );
  assert(decideAgain.status === 409 && decideAgain.body?.error === "ApprovalDecided",
    "deciding a non-pending approval fails closed");
  const detailAfterDecision = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${approvalTaskId}`,
    { cookie: cookie.cookie },
  );
  assert(detailAfterDecision.status === 200
    && detailAfterDecision.body?.task?.approvals?.[0]?.state === "Approved"
    && detailAfterDecision.body.task.approvals[0].decidedBy === OWNER,
  "task detail reflects approval decision state");

  return { approvalTaskId, approvalId };
}

async function checkEvolutionEndpoints(host, cookie, origin, agentA, agentB) {
  const sourceHash = sha256Hex("evolution-source");
  const proposalId = randomUUID();
  const created = await request(host.baseUrl, `api/agents/${agentA}/evolution/proposals`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      proposalId,
      kind: "Prompt",
      title: "Prompt refinement",
      rationale: "Improve clarity",
      sourceHash,
    },
  });
  assert(created.status === 200 && created.body?.proposal?.proposalId === proposalId
    && created.body?.proposal?.state === "Draft"
    && created.body?.proposal?.version === 1,
  `evolution proposal create returned ${created.status}: ${created.text}`);
  const fetched = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}`,
    { cookie: cookie.cookie },
  );
  assert(fetched.status === 200 && fetched.body?.proposal?.state === "Draft", "evolution get proposal");
  const missing = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${randomUUID()}`,
    { cookie: cookie.cookie },
  );
  assert(missing.status === 404, "missing evolution proposal 404");
  const proposalsListed = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals`,
    { cookie: cookie.cookie },
  );
  assert(proposalsListed.status === 200
    && proposalsListed.body?.proposals?.some((proposal) => proposal.proposalId === proposalId
      && proposal.state === "Draft"
      && proposal.sourceHash === sourceHash),
  `evolution proposal list returned ${proposalsListed.status}: ${proposalsListed.text}`);
  const otherProposals = await request(
    host.baseUrl,
    `api/agents/${agentB}/evolution/proposals`,
    { cookie: cookie.cookie },
  );
  assert(otherProposals.status === 200 && otherProposals.body?.proposals?.length === 0,
    "evolution proposal list is Agent-scoped");
  const badProposalLimit = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals?limit=101`,
    { cookie: cookie.cookie },
  );
  assert(badProposalLimit.status === 400, "evolution proposal list rejects out-of-range limit");

  const unapprovedExperiment = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}/experiments`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { hypothesis: "Must fail before approval" },
    },
  );
  assert(unapprovedExperiment.status === 409 && unapprovedExperiment.body?.error === "NotApproved",
    "experiment requires approved proposal");

  const reviewed = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}/review`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { approve: true },
    },
  );
  assert(reviewed.status === 200 && reviewed.body?.proposal?.state === "Approved"
    && reviewed.body?.proposal?.version === 2,
  `evolution review returned ${reviewed.status}: ${reviewed.text}`);
  const reviewAgain = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}/review`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { approve: false },
    },
  );
  assert(reviewAgain.status === 409 && reviewAgain.body?.error === "StateConflict",
    "only draft proposals can be reviewed");

  const experimentId = randomUUID();
  const experiment = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}/experiments`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { experimentId, hypothesis: "Prompt clarity improves" },
    },
  );
  assert(experiment.status === 200 && experiment.body?.experiment?.state === "Running",
    "approved proposal starts experiment");
  const fetchedExperiment = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments/${experimentId}`,
    { cookie: cookie.cookie },
  );
  assert(fetchedExperiment.status === 200 && fetchedExperiment.body?.experiment?.experimentId === experimentId,
    "evolution experiment get");
  const experimentsListed = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments`,
    { cookie: cookie.cookie },
  );
  assert(experimentsListed.status === 200
    && experimentsListed.body?.experiments?.some((experiment) => experiment.experimentId === experimentId
      && experiment.state === "Running"
      && experiment.proposalId === proposalId),
  `evolution experiment list returned ${experimentsListed.status}: ${experimentsListed.text}`);
  const otherExperiments = await request(
    host.baseUrl,
    `api/agents/${agentB}/evolution/experiments`,
    { cookie: cookie.cookie },
  );
  assert(otherExperiments.status === 200 && otherExperiments.body?.experiments?.length === 0,
    "evolution experiment list is Agent-scoped");
  const zeroExperimentLimit = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments?limit=0`,
    { cookie: cookie.cookie },
  );
  assert(zeroExperimentLimit.status === 400, "evolution experiment list rejects zero limit");
  const completed = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments/${experimentId}/complete`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { metrics: "accuracy=0.9" },
    },
  );
  assert(completed.status === 200 && completed.body?.experiment?.state === "Completed"
    && completed.body?.experiment?.metrics === "accuracy=0.9",
  "experiment complete stores metrics");
  const abortCompleted = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments/${experimentId}/abort`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(abortCompleted.status === 409 && abortCompleted.body?.error === "StateConflict",
    "completed experiment cannot abort");

  const secondExperimentId = randomUUID();
  const secondExperiment = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${proposalId}/experiments`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { experimentId: secondExperimentId, hypothesis: "Abort path" },
    },
  );
  assert(secondExperiment.status === 200, "second experiment starts");
  const aborted = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/experiments/${secondExperimentId}/abort`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(aborted.status === 200 && aborted.body?.experiment?.state === "Aborted",
    "experiment abort");

  const rejectedId = randomUUID();
  const rejectedCreate = await request(host.baseUrl, `api/agents/${agentA}/evolution/proposals`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      proposalId: rejectedId,
      kind: "Rule",
      title: "Rejected proposal",
      rationale: "Not accepted",
      sourceHash,
    },
  });
  assert(rejectedCreate.status === 200, "second evolution proposal created");
  const rejected = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${rejectedId}/review`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { approve: false },
    },
  );
  assert(rejected.status === 200 && rejected.body?.proposal?.state === "Rejected",
    "evolution reject path");
  const revoked = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${rejectedId}/revoke`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(revoked.status === 200 && revoked.body?.proposal?.state === "Revoked",
    "evolution revoke path");
  const revokedAgain = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${rejectedId}/revoke`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(revokedAgain.status === 200 && revokedAgain.body?.proposal?.state === "Revoked",
    "evolution revoke is idempotent");
  const experimentOnRevoked = await request(
    host.baseUrl,
    `api/agents/${agentA}/evolution/proposals/${rejectedId}/experiments`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: { hypothesis: "Must fail" },
    },
  );
  assert(experimentOnRevoked.status === 409 && experimentOnRevoked.body?.error === "NotApproved",
    "revoked proposal cannot start experiment");

  const badProposal = await request(host.baseUrl, `api/agents/${agentA}/evolution/proposals`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { kind: "Unknown", title: "Bad", rationale: "Bad", sourceHash },
  });
  assert(badProposal.status === 400, "invalid evolution kind rejected");
  pass("evolution proposal review/revoke and lab experiment lifecycle");
}

async function checkToolsEndpoints(host, cookie, origin, agentA, agentVersion, approvalState) {
  const catalog = await request(host.baseUrl, "api/tools", { cookie: cookie.cookie });
  const toolNames = (catalog.body?.mcpTools ?? []).map((tool) => tool.toolName);
  assert(catalog.status === 200
    && toolNames.includes("mock:echo")
    && toolNames.includes("mock:fail")
    && Array.isArray(catalog.body?.skills)
    && catalog.body.skills.length === 0,
  `tool catalog returned ${catalog.status}: ${catalog.text}`);
  const skills = await request(host.baseUrl, "api/skills", { cookie: cookie.cookie });
  assert(skills.status === 200 && skills.body?.skills?.length === 0, "skills catalog empty");
  const missingSkill = await request(host.baseUrl, "api/skills/missing", { cookie: cookie.cookie });
  assert(missingSkill.status === 404, "missing skill 404");

  const grantsInitially = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    cookie: cookie.cookie,
  });
  assert(grantsInitially.status === 200 && grantsInitially.body?.grants?.length === 0,
    "tool grants start empty");

  const invalidClass = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { toolName: "mock:echo", resourcePrefix: "workspace/reports", class: "Bogus", expiresInSeconds: 3600 },
  });
  assert(invalidClass.status === 400, "invalid tool grant class rejected");
  const unknownTool = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { toolName: "mock:missing", resourcePrefix: "workspace/reports", class: "ReadOnly", expiresInSeconds: 3600 },
  });
  assert(unknownTool.status === 400, "unknown tool grant rejected");
  const shortLifetime = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { toolName: "mock:echo", resourcePrefix: "workspace/reports", class: "ReadOnly", expiresInSeconds: 30 },
  });
  assert(shortLifetime.status === 400, "too-short grant lifetime rejected");
  const pastExpiry = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      toolName: "mock:echo",
      resourcePrefix: "workspace/reports",
      class: "ReadOnly",
      expiresAt: new Date(Date.now() - 60_000).toISOString(),
    },
  });
  assert(pastExpiry.status === 400, "past grant expiry rejected");

  const grantId = randomUUID();
  const grantBody = {
    grantId,
    toolName: "mock:echo",
    resourcePrefix: "workspace/reports",
    class: "External",
    expiresInSeconds: 3600,
  };
  const issued = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: grantBody,
  });
  assert(issued.status === 200
    && issued.body?.grant?.grantId === grantId
    && issued.body?.grant?.class === "External"
    && issued.body?.grant?.version === 1
    && issued.body?.grant?.revokedAt == null,
  `tool grant issue returned ${issued.status}: ${issued.text}`);
  const duplicate = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: grantBody,
  });
  assert(duplicate.status === 409 && duplicate.body?.error === "Duplicate", "duplicate grant id rejected");

  const { approvalTaskId, approvalId } = approvalState;
  const executePath = `api/agents/${agentA}/tasks/${approvalTaskId}/tools/execute`;
  const executeBody = (overrides = {}) => ({
    toolName: "mock:echo",
    resource: "workspace/reports/q1.txt",
    class: "External",
    approvalId,
    arguments: { text: "approval-needed" },
    ...overrides,
  });

  const needsApproval = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody({ approvalId: undefined }),
  });
  assert(needsApproval.status === 403 && needsApproval.body?.error === "ApprovalRequired",
    "external tool requires an approval id");

  const paused = await request(host.baseUrl, `api/management/agents/${agentA}/pause`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { commandId: "sw0058-pause-a", expectedVersion: agentVersion },
  });
  assert(paused.status === 200 && paused.body?.status === "Paused" && paused.body?.version === agentVersion + 1,
    `Agent pause returned ${paused.status}: ${paused.text}`);
  const pausedExecute = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody(),
  });
  assert(pausedExecute.status === 403 && pausedExecute.body?.error === "AgentUnavailable",
    "paused Agent tool execution fails closed");
  const resumed = await request(host.baseUrl, `api/management/agents/${agentA}/resume`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: { commandId: "sw0058-resume-a", expectedVersion: paused.body.version },
  });
  assert(resumed.status === 200 && resumed.body?.status === "Available",
    "Agent resume succeeds");

  const executed = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody(),
  });
  assert(executed.status === 200
    && executed.body?.toolName === "mock:echo"
    && executed.body?.isError === false
    && executed.body?.content?.[0]?.text === "approval-needed",
  `approved external tool execution returned ${executed.status}: ${executed.text}`);

  const scopeMismatch = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody({ resource: "workspace/reports/q2.txt" }),
  });
  assert(scopeMismatch.status === 403 && scopeMismatch.body?.error === "ScopeMismatch",
    "approval scope mismatch rejected");
  const noClassGrant = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody({ class: "ReadOnly" }),
  });
  assert(noClassGrant.status === 403 && noClassGrant.body?.error === "GrantDenied",
    "missing class grant rejected");
  const invalidArguments = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody({ arguments: [1, 2] }),
  });
  assert(invalidArguments.status === 400 && invalidArguments.body?.error === "InvalidRequest",
    "non-object tool arguments rejected");
  const unconfigured = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody({ toolName: "mock:missing" }),
  });
  assert(unconfigured.status === 400, "unconfigured tool execution rejected");
  const missingTask = await request(
    host.baseUrl,
    `api/agents/${agentA}/tasks/${randomUUID()}/tools/execute`,
    {
      method: "POST",
      cookie: cookie.cookie,
      origin,
      body: executeBody(),
    },
  );
  assert(missingTask.status === 404, "tool execution requires task ownership");

  const failGrantId = randomUUID();
  const failGrant = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      grantId: failGrantId,
      toolName: "mock:fail",
      resourcePrefix: "workspace/reports",
      class: "ReadOnly",
      expiresInSeconds: 3600,
    },
  });
  assert(failGrant.status === 200, "read-only fail tool grant issued");
  const failResult = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      toolName: "mock:fail",
      resource: "workspace/reports/q1.txt",
      class: "ReadOnly",
      arguments: { text: "ignored" },
    },
  });
  assert(failResult.status === 200
    && failResult.body?.toolName === "mock:fail"
    && failResult.body?.isError === true
    && failResult.body?.content?.[0]?.text === "tool-reported-error",
  `MCP tool-reported error returned ${failResult.status}: ${failResult.text}`);

  const revoked = await request(
    host.baseUrl,
    `api/agents/${agentA}/tool-grants/${grantId}/revoke`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(revoked.status === 200 && revoked.body?.grant?.revokedAt != null
    && revoked.body?.grant?.version === 2,
  "tool grant revoke records timestamp/version");
  const revokedAgain = await request(
    host.baseUrl,
    `api/agents/${agentA}/tool-grants/${grantId}/revoke`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(revokedAgain.status === 200 && revokedAgain.body?.grant?.version === 2,
    "tool grant revoke is idempotent");
  const executeRevoked = await request(host.baseUrl, executePath, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: executeBody(),
  });
  assert(executeRevoked.status === 403 && executeRevoked.body?.error === "GrantDenied",
    "revoked tool grant denies execution");
  const listed = await request(host.baseUrl, `api/agents/${agentA}/tool-grants`, {
    cookie: cookie.cookie,
  });
  assert(listed.status === 200 && listed.body?.grants?.length === 2
    && listed.body.grants.some((grant) => grant.grantId === grantId && grant.revokedAt != null)
    && listed.body.grants.some((grant) => grant.grantId === failGrantId && grant.revokedAt == null),
  "tool grant list reflects revoke state");

  return "issued/executed/approved/external-denied/isError/revoked";
}

async function checkRadarEndpoints(host, cookie, origin, agentA, agentB) {
  const topicsEmpty = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
    cookie: cookie.cookie,
  });
  assert(topicsEmpty.status === 200 && topicsEmpty.body?.topics?.length === 0, "Radar topics start empty");

  const noTopic = await request(host.baseUrl, `api/agents/${agentA}/radar/discoveries`, {
    cookie: cookie.cookie,
  });
  assert(noTopic.status === 400, "Radar discoveries require topicId");
  const zeroTopic = await request(
    host.baseUrl,
    `api/agents/${agentA}/radar/discoveries?topicId=00000000-0000-0000-0000-000000000000`,
    { cookie: cookie.cookie },
  );
  assert(zeroTopic.status === 400, "Radar discoveries reject empty topicId");

  const future = new Date(Date.now() + 86_400_000).toISOString();
  const invalid = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      topicId: randomUUID(),
      question: "Invalid budget topic",
      allowedSourceClasses: ["web-feed"],
      maxSources: 0,
      maxDiscoveries: 1,
      deadline: future,
      optedIn: true,
    },
  });
  assert(invalid.status === 400, "invalid Radar topic budget rejected");

  const topicId = randomUUID();
  const topicBody = {
    topicId,
    question: "Track synthetic release radar",
    allowedSourceClasses: ["web-feed"],
    maxSources: 1,
    maxDiscoveries: 2,
    deadline: future,
    minConfidence: 0.5,
    optedIn: true,
    expiresAt: future,
  };
  const created = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: topicBody,
  });
  assert(created.status === 200 && created.body?.topic?.topicId === topicId
    && created.body?.topic?.optedIn === true,
  `Radar topic create returned ${created.status}: ${created.text}`);
  const duplicate = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: topicBody,
  });
  assert(duplicate.status === 409 && duplicate.body?.error === "Conflict", "duplicate Radar topic rejected");
  const listed = await request(host.baseUrl, `api/agents/${agentA}/radar/topics`, {
    cookie: cookie.cookie,
  });
  assert(listed.status === 200 && listed.body?.topics?.some((topic) => topic.topicId === topicId),
    "Radar topic list returns created topic");
  const unknownOptIn = await request(
    host.baseUrl,
    `api/agents/${agentA}/radar/topics/${randomUUID()}/opted-in`,
    { method: "POST", cookie: cookie.cookie, origin, body: { optedIn: false } },
  );
  assert(unknownOptIn.status === 404 && unknownOptIn.body?.error === "NotFound",
    "unknown Radar topic opt-in 404");

  const discovery1 = randomUUID();
  const discovery2 = randomUUID();
  const hash1 = sha256Hex("radar-discovery-1");
  const hash2 = sha256Hex("radar-discovery-2");
  await psql(
    `
    INSERT INTO sereinwhile.radar_discovery (
      owner_user_id, agent_id, topic_id, discovery_id, url, title,
      content_hash, published_at, observed_at, confidence, source_class)
    VALUES
      ('${OWNER}', '${agentA}', '${topicId}', '${discovery1}', 'https://example.org/radar-1',
       'Radar one', '${hash1}', '2026-12-15T10:00:00Z', '2026-12-15T10:05:00Z', 0.75, 'web-feed'),
      ('${OWNER}', '${agentA}', '${topicId}', '${discovery2}', 'https://example.org/radar-2',
       'Radar two', '${hash2}', '2026-12-15T11:00:00Z', '2026-12-15T11:05:00Z', 0.8, 'web-feed');
    `,
    DATABASES.main,
  );
  const discoveries = await request(
    host.baseUrl,
    `api/agents/${agentA}/radar/discoveries?topicId=${topicId}`,
    { cookie: cookie.cookie },
  );
  assert(discoveries.status === 200 && discoveries.body?.discoveries?.length === 2
    && discoveries.body.discoveries[0].discoveryId === discovery1
    && discoveries.body.discoveries[1].discoveryId === discovery2
    && discoveries.body.discoveries[0].url === "https://example.org/radar-1"
    && discoveries.body.discoveries[0].contentHash === hash1
    && discoveries.body.discoveries[0].sourceClass === "web-feed",
  `Radar discovery listing returned ${discoveries.status}: ${discoveries.text}`);
  const otherDiscoveries = await request(
    host.baseUrl,
    `api/agents/${agentB}/radar/discoveries?topicId=${topicId}`,
    { cookie: cookie.cookie },
  );
  assert(otherDiscoveries.status === 200 && otherDiscoveries.body?.discoveries?.length === 0,
    "Radar discoveries are Agent-scoped");
  pass("Radar topics/discoveries endpoints validate and list scoped evidence");
}

async function checkOutboxInboxProjection(
  host,
  cookie,
  origin,
  agentA,
  agentB,
  database,
  badUnsupportedEvent,
  badPayloadEvent,
) {
  const items = await waitFor(
    async () => {
      const inbox = await request(host.baseUrl, `api/agents/${agentA}/inbox`, { cookie: cookie.cookie });
      assert(inbox.status === 200, `inbox list returned ${inbox.status}: ${inbox.text}`);
      return inbox.body?.items?.length >= 4 ? inbox.body.items : null;
    },
    { timeoutMs: 25_000, intervalMs: 300, label: "outbox projection into inbox" },
  );
  assert(items.length === 4, `expected four projected inbox items, got ${items.length}`);
  const approvalItem = items.find((item) => item.kind === "Approval");
  const decisionItem = items.find((item) => item.kind === "Progress");
  assert(approvalItem
    && approvalItem.title === "Tool approval requested"
    && approvalItem.topic === "tasks"
    && approvalItem.status === "Delivered"
    && approvalItem.receipt?.channel === "inbox"
    && approvalItem.receipt?.policyVersion === "host-inbox-v1"
    && approvalItem.receipt?.status === "Delivered"
    && approvalItem.receipt?.attempts === 1
    && approvalItem.evidenceRefs?.length > 0,
  "approval request projected as delivered Inbox item with local receipt");
  assert(decisionItem
    && decisionItem.title === "Tool approval decided"
    && decisionItem.topic === "tasks"
    && decisionItem.status === "Delivered",
  "approval decision projected as Progress Inbox item");
  const proposalItems = items.filter((item) => item.kind === "Proposal");
  assert(proposalItems.length === 2
    && proposalItems.some((item) => item.title === "Evolution proposal approved")
    && proposalItems.some((item) => item.title === "Evolution proposal rejected")
    && proposalItems.every((item) => item.topic === "evolution"),
  "evolution reviews projected as Proposal Inbox items");

  const otherInbox = await request(host.baseUrl, `api/agents/${agentB}/inbox`, { cookie: cookie.cookie });
  assert(otherInbox.status === 200 && otherInbox.body?.items?.length === 0,
    "inbox projection is Agent-scoped");

  const readPath = `api/agents/${agentA}/inbox/${approvalItem.messageId}/read`;
  const marked = await request(host.baseUrl, readPath, { method: "POST", cookie: cookie.cookie, origin });
  assert(marked.status === 200 && marked.body?.status === "Read" && marked.body?.receipt != null,
    `inbox mark-read returned ${marked.status}: ${marked.text}`);
  const markedAgain = await request(host.baseUrl, readPath, { method: "POST", cookie: cookie.cookie, origin });
  assert(markedAgain.status === 409 && markedAgain.body?.error === "NotDelivered",
    "marking an already-read inbox item fails typed");
  const unknownRead = await request(
    host.baseUrl,
    `api/agents/${agentA}/inbox/${randomUUID()}/read`,
    { method: "POST", cookie: cookie.cookie, origin },
  );
  assert(unknownRead.status === 404 && unknownRead.body?.error === "NotFound",
    "marking unknown inbox item 404");

  const afterRead = await request(host.baseUrl, `api/agents/${agentA}/inbox`, { cookie: cookie.cookie });
  assert(afterRead.status === 200
    && afterRead.body.items.find((item) => item.messageId === approvalItem.messageId)?.status === "Read",
  "inbox read lifecycle persists");

  await waitFor(
    async () => {
      const processed = Number(await psql(
        `SELECT count(*) FROM sereinwhile.outbox WHERE event_id IN ('${badUnsupportedEvent}', '${badPayloadEvent}') AND processed = true`,
        database,
      ));
      return processed === 2;
    },
    { timeoutMs: 15_000, intervalMs: 300, label: "invalid outbox events acknowledged" },
  );
  const inboxCount = Number(await psql(
    `SELECT count(*) FROM sereinwhile.inbox_item WHERE owner_user_id = '${OWNER}' AND agent_id = '${agentA}'`,
    database,
  ));
  assert(inboxCount === 4, `invalid/unsupported outbox events created no inbox rows (${inboxCount})`);
  const badItemCount = Number(await psql(
    `SELECT count(*) FROM sereinwhile.inbox_item WHERE message_id = '${badPayloadEvent}'`,
    database,
  ));
  assert(badItemCount === 0, "wrong-owner outbox payload was not projected");
  pass("outbox-to-inbox projection, malformed skip, read lifecycle and Agent scope");
}

async function checkWorldWatcher(host, cookie, origin, watchDocs, watchOther, agentA) {
  const autonomy = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
    cookie: cookie.cookie,
  });
  assert(autonomy.status === 200
    && autonomy.body?.version === 0
    && autonomy.body?.settings?.worldWatch === false,
  `world watcher autonomy defaults off: ${autonomy.status} ${autonomy.text}`);
  const optedIn = await request(host.baseUrl, `api/agents/${agentA}/autonomy`, {
    method: "PUT",
    cookie: cookie.cookie,
    origin,
    body: {
      expectedVersion: 0,
      settings: {
        dreaming: false,
        cognitive: false,
        modelCognition: false,
        radar: false,
        worldWatch: true,
      },
    },
  });
  assert(optedIn.status === 200 && optedIn.body?.version === 1
    && optedIn.body?.settings?.worldWatch === true
    && optedIn.body?.settings?.dreaming === false,
  `world watcher autonomy opt-in returned ${optedIn.status}: ${optedIn.text}`);
  const recall = async (subject) => {
    const params = new URLSearchParams({
      projectId: "watch-proj",
      subject,
      predicate: "file.event",
    });
    const response = await request(
      host.baseUrl,
      `api/agents/${agentA}/world/claims?${params.toString()}`,
      { cookie: cookie.cookie },
    );
    assert(response.status === 200, `watcher claim recall returned ${response.status}: ${response.text}`);
    return response.body?.claims ?? [];
  };

  const notePath = join(watchDocs, "note.txt");
  await writeFile(notePath, "watch-alpha", "utf8");
  const hashAlpha = sha256Hex("watch-alpha");
  const firstClaim = await waitFor(
    async () => {
      const claims = await recall("docs/note.txt");
      return claims.find((claim) => claim.status === "Active"
        && claim.source?.kind === "file"
        && claim.source?.contentHash === hashAlpha
        && ["created", "modified"].includes(claim.value));
    },
    { timeoutMs: 15_000, intervalMs: 250, label: "watcher created file claim" },
  );
  assert(firstClaim.source.reference === "docs/note.txt", "watcher claim stores relative path reference");

  await writeFile(notePath, "watch-beta", "utf8");
  const hashBeta = sha256Hex("watch-beta");
  const secondClaim = await waitFor(
    async () => {
      const claims = await recall("docs/note.txt");
      const active = claims.filter((claim) => claim.status === "Active");
      const matching = active.find((claim) => claim.source?.contentHash === hashBeta);
      return matching && !active.some((claim) => claim.source?.contentHash === hashAlpha)
        ? matching
        : null;
    },
    { timeoutMs: 15_000, intervalMs: 250, label: "watcher modified file claim supersedes prior" },
  );
  assert(secondClaim.claimId !== firstClaim.claimId && secondClaim.value === "modified",
    "modified file event supersedes previous active claim");

  await unlink(notePath);
  const hashDeleted = sha256Hex("deleted:docs/note.txt");
  const deletedClaim = await waitFor(
    async () => {
      const claims = await recall("docs/note.txt");
      const active = claims.filter((claim) => claim.status === "Active");
      return active.find((claim) => claim.value === "deleted"
        && claim.source?.contentHash === hashDeleted);
    },
    { timeoutMs: 15_000, intervalMs: 250, label: "watcher deleted file claim" },
  );
  assert(deletedClaim.subject === "docs/note.txt", "deleted file event claim has relative subject");

  await writeFile(join(watchOther, "denied.txt"), "outside-prefix", "utf8");
  await writeFile(join(watchDocs, "ignore.md"), "wrong-extension", "utf8");
  await sleep(1_500);
  assert((await recall("other/denied.txt")).length === 0, "watcher ignores paths outside granted prefix");
  assert((await recall("docs/ignore.md")).length === 0, "watcher ignores extensions not configured");
  pass("filesystem world watcher emits hashed file claims and enforces prefix/extension filters");
}

async function checkImageDisabled(host, cookie, origin, capturePath) {
  const capabilities = await request(host.baseUrl, "api/chat/capabilities", { cookie: cookie.cookie });
  assert(capabilities.status === 200
    && capabilities.body?.imageInputEnabled === false
    && capabilities.body?.maxImagesPerMessage === 4
    && capabilities.body?.maxImageBytes === 1500000
    && Array.isArray(capabilities.body?.allowedImageMediaTypes)
    && capabilities.body.allowedImageMediaTypes.length === 4
    && capabilities.body?.defaultReasoningEffort == null
    && Array.isArray(capabilities.body?.effortOptions)
    && capabilities.body.effortOptions.length === 0,
  `default capabilities are disabled and bounded: ${capabilities.status} ${capabilities.text}`);
  const response = await request(host.baseUrl, `api/conversations/${randomUUID()}/messages`, {
    method: "POST",
    cookie: cookie.cookie,
    origin,
    body: {
      messageId: randomUUID(),
      text: "Image should be rejected",
      idempotencyKey: "sw0058-image-disabled",
      images: [{ mediaType: "image/png", base64Data: IMAGE_BASE64 }],
    },
  });
  assert(response.status === 400
    && response.body?.error === "InvalidRequest"
    && response.body?.message?.includes("Image input is not enabled"),
  `image-disabled Host rejects image input: ${response.status} ${response.text}`);
  assert(!existsSync(capturePath), "image-disabled request made no provider call");
  pass("image input branch fails closed when host image input is disabled");
}

async function phaseLoops() {
  const database = DATABASES.loops;
  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port, {
    ...providerRouteEnv(1),
    SEREINWHILE_DREAMING_INTERVAL_SECONDS: "1",
    SEREINWHILE_COGNITIVE_INTERVAL_SECONDS: "1",
  }));
  let cookie;
  let origin;
  const loopsAgent = randomUUID();
  let persisted;
  let observationStart;
  try {
    await waitForHealth(host);
    const setup = await completeSetup(host, port);
    cookie = setup.cookie;
    origin = setup.origin;
    const created = await createManagedAgent(
      host,
      cookie,
      origin,
      managementAgentBody(loopsAgent, "sw0058-loops-create", "Loop Agent", 100_000),
    );
    assert(created.agentId === loopsAgent, "loop Agent created");
    const optIn = await request(host.baseUrl, `api/agents/${loopsAgent}/autonomy`, {
      method: "PUT",
      cookie: cookie.cookie,
      origin,
      body: {
        expectedVersion: 0,
        settings: {
          dreaming: true,
          cognitive: true,
          modelCognition: false,
          radar: false,
          worldWatch: false,
        },
      },
    });
    assert(optIn.status === 200 && optIn.body?.version === 1
      && optIn.body?.settings?.dreaming === true
      && optIn.body?.settings?.cognitive === true,
    `loop Agent autonomy opt-in returned ${optIn.status}: ${optIn.text}`);

    const now = Date.now();
    const facts = [
      { id: randomUUID(), validFrom: new Date(now - 1_800_000).toISOString(), value: "green" },
      { id: randomUUID(), validFrom: new Date(now - 600_000).toISOString(), value: "green" },
    ];
    for (const [index, fact] of facts.entries()) {
      const remembered = await request(host.baseUrl, `api/agents/${loopsAgent}/memory`, {
        method: "POST",
        cookie: cookie.cookie,
        origin,
        body: {
          memoryId: fact.id,
          subject: "project-alpha",
          predicate: "status",
          value: fact.value,
          validFrom: fact.validFrom,
          sourceId: `seed-${index + 1}`,
          sourceKind: "test",
          sourceReference: `seed-ref-${index + 1}`,
          confidence: 0.9,
        },
      });
      assert(remembered.status === 200 && remembered.body?.fact?.memoryId === fact.id,
        `loop memory seed returned ${remembered.status}: ${remembered.text}`);
    }

    observationStart = Date.now();
    const observed = await waitFor(
      async () => {
        const cognition = await request(host.baseUrl, `api/agents/${loopsAgent}/cognition`, {
          cookie: cookie.cookie,
        });
        if (cognition.status !== 200 || !cognition.body?.committed || cognition.body.version < 1) {
          return null;
        }
        const summaryCount = Number(await psql(
          `SELECT count(*) FROM sereinwhile.memory_fact
           WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}' AND predicate = 'status.summary'`,
          database,
        ));
        const checkpointCount = Number(await psql(
          `SELECT count(*) FROM sereinwhile.scheduler_checkpoint
           WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
          database,
        ));
        return summaryCount >= 1 && checkpointCount >= 1
          ? { cognition: cognition.body, summaryCount, checkpointCount }
          : null;
      },
      { timeoutMs: 20_000, intervalMs: 400, label: "bounded Dreaming/Cognitive loop pass" },
    );

    const elapsedSeconds = Math.max(1, Math.ceil((Date.now() - observationStart) / 1000));
    const eventCount = Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_event
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    ));
    const commitCount = Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_commit
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    ));
    const summaryCount = Number(await psql(
      `SELECT count(*) FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}' AND predicate = 'status.summary'`,
      database,
    ));
    const derivedCount = Number(await psql(
      `SELECT count(*) FROM sereinwhile.memory_derived_from d
       JOIN sereinwhile.memory_fact f
         ON f.owner_user_id = d.owner_user_id AND f.agent_id = d.agent_id AND f.memory_id = d.memory_id
       WHERE d.owner_user_id = '${OWNER}' AND d.agent_id = '${loopsAgent}'
         AND f.predicate = 'status.summary'`,
      database,
    ));
    const summaryValue = await psql(
      `SELECT value FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}' AND predicate = 'status.summary'
       ORDER BY memory_id LIMIT 1`,
      database,
    );
    const checkpointCount = Number(await psql(
      `SELECT count(*) FROM sereinwhile.scheduler_checkpoint
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    ));
    assert(observed.cognition?.committed?.action
      && observed.cognition.committed.action !== "Rest",
    "cognitive loop committed a non-rest action");
    assert(commitCount === 1, `single cognitive commit row expected (${commitCount})`);
    assert(summaryCount === 1, `single derived memory summary expected (${summaryCount})`);
    assert(derivedCount === 2, `derived summary links two source facts (${derivedCount})`);
    assert(summaryValue.includes("green"), "derived summary contains source values");
    assert(eventCount >= 1 && eventCount <= elapsedSeconds + 5,
      `cognitive event count is bounded (${eventCount} in ${elapsedSeconds}s)`);
    assert(checkpointCount >= 1 && checkpointCount <= elapsedSeconds + 5,
      `scheduler checkpoint count is bounded (${checkpointCount} in ${elapsedSeconds}s)`);

    const stats = await request(host.baseUrl, "api/management/stats", { cookie: cookie.cookie });
    assert(stats.status === 200
      && stats.body?.loops?.dreaming?.enabled === true
      && stats.body?.loops?.dreaming?.intervalSeconds === 1
      && stats.body?.loops?.cognitive?.enabled === true
      && stats.body?.loops?.cognitive?.intervalSeconds === 1
      && stats.body?.loops?.radar?.enabled === false
      && stats.body?.loops?.worldWatch?.enabled === false,
    `loop config stats reflect opt-in intervals: ${stats.text}`);
    assert(stats.body?.cognition?.agents === 1
      && stats.body?.cognition?.events >= eventCount
      && stats.body?.cognition?.commits >= commitCount,
    `stats reflect persisted cognition counts: ${stats.text}`);
    pass("bounded Dreaming/Cognitive loops persist cognition, memory summary and checkpoint");
  } finally {
    const forced = await stopHost(host);
    assert(!forced, "bounded loop Host stops within the explicit timeout");
  }

  const stoppedAt = Date.now();
  const finalElapsedSeconds = Math.max(1, Math.ceil((stoppedAt - observationStart) / 1000));
  const finalCounts = {
    eventCount: Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_event
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    )),
    commitCount: Number(await psql(
      `SELECT count(*) FROM sereinwhile.cognitive_commit
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    )),
    summaryCount: Number(await psql(
      `SELECT count(*) FROM sereinwhile.memory_fact
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}' AND predicate = 'status.summary'`,
      database,
    )),
    checkpointCount: Number(await psql(
      `SELECT count(*) FROM sereinwhile.scheduler_checkpoint
       WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
      database,
    )),
  };
  assert(finalCounts.commitCount === 1 && finalCounts.summaryCount === 1,
    `final single commit/summary rows expected: ${JSON.stringify(finalCounts)}`);
  assert(finalCounts.eventCount >= 1 && finalCounts.eventCount <= finalElapsedSeconds + 5,
    `final cognitive events bounded (${finalCounts.eventCount} in ${finalElapsedSeconds}s)`);
  assert(finalCounts.checkpointCount >= 1 && finalCounts.checkpointCount <= finalElapsedSeconds + 5,
    `final scheduler checkpoints bounded (${finalCounts.checkpointCount} in ${finalElapsedSeconds}s)`);
  const finalState = await psql(
    `SELECT s.version || '|' || c.proposal_id || '|' || c.action || '|' || c.scope
     FROM sereinwhile.cognitive_state s
     JOIN sereinwhile.cognitive_commit c
       ON s.owner_user_id = c.owner_user_id AND s.agent_id = c.agent_id
     WHERE s.owner_user_id = '${OWNER}' AND s.agent_id = '${loopsAgent}'`,
    database,
  );
  const [versionText, proposalId, action, scope] = finalState.split("|");
  assert(versionText && proposalId && action && action !== "Rest" && scope,
    `final persisted cognitive state valid: ${finalState}`);
  persisted = {
    cognitionVersion: Number(versionText),
    proposalId,
    action,
    scope,
    eventCount: finalCounts.eventCount,
    commitCount: finalCounts.commitCount,
    summaryCount: finalCounts.summaryCount,
    checkpointCount: finalCounts.checkpointCount,
  };

  const port2 = await pickFreePort();
  const restarted = startHost(database, port2, hostEnv(database, port2, providerRouteEnv(1)));
  try {
    await waitForHealth(restarted);
    const me = await request(restarted.baseUrl, "api/auth/me", { cookie: cookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true, "loop phase session persists across restart");
    const readiness = await request(restarted.baseUrl, "api/readiness");
    assert(readiness.status === 200
      && readiness.body?.checks?.loops?.dreamingEnabled === false
      && readiness.body?.checks?.loops?.cognitiveEnabled === false,
    "restarted Host keeps loops default-off");
    const stats = await request(restarted.baseUrl, "api/management/stats", { cookie: cookie.cookie });
    assert(stats.status === 200
      && stats.body?.loops?.dreaming?.enabled === false
      && stats.body?.loops?.cognitive?.enabled === false,
    "restarted stats report loops disabled");
    const status = await request(restarted.baseUrl, `api/agents/${loopsAgent}/cognition`, {
      cookie: cookie.cookie,
    });
    assert(status.status === 200
      && status.body?.version === persisted.cognitionVersion
      && status.body?.committed?.proposalId === persisted.proposalId
      && status.body?.committed?.action === persisted.action
      && status.body?.committed?.scope === persisted.scope,
    `cognitive state persists across Host restart: ${status.text}`);

    await sleep(1_500);
    const counts = {
      eventCount: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_event
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
        DATABASES.loops,
      )),
      commitCount: Number(await psql(
        `SELECT count(*) FROM sereinwhile.cognitive_commit
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
        DATABASES.loops,
      )),
      summaryCount: Number(await psql(
        `SELECT count(*) FROM sereinwhile.memory_fact
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}' AND predicate = 'status.summary'`,
        DATABASES.loops,
      )),
      checkpointCount: Number(await psql(
        `SELECT count(*) FROM sereinwhile.scheduler_checkpoint
         WHERE owner_user_id = '${OWNER}' AND agent_id = '${loopsAgent}'`,
        DATABASES.loops,
      )),
    };
    assert(counts.eventCount === persisted.eventCount
      && counts.commitCount === persisted.commitCount
      && counts.summaryCount === persisted.summaryCount
      && counts.checkpointCount === persisted.checkpointCount,
    `no background writes occur after restart when loops are off: ${JSON.stringify(counts)}`);
    pass("cognitive/memory/scheduler state persists and stays unchanged after Host restart with loops off");
  } finally {
    await stopHost(restarted);
  }
}

main().catch((error) => {
  console.error(`SW-0058 failed: ${error instanceof Error ? error.stack ?? error.message : String(error)}`);
  process.exit(1);
});
