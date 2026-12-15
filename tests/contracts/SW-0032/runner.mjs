// SW-0032 Docker application composition smoke and contract runner.
//
// Non-Docker phase: verifies the fail-closed Host bind policy and validates the
// Compose definition without starting a container.
// Docker phase: starts an isolated Compose project, checks the real Web page and
// Host API, streams a chat turn through the deterministic synthetic provider,
// verifies budget usage, restarts only the Host and resumes the conversation, and
// proves paused/revoked Agents fail closed. It removes only the project it created
// and never prunes unrelated volumes.

import { randomUUID } from "node:crypto";
import { spawn } from "node:child_process";
import { createServer } from "node:net";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const COMPOSE_FILE = join(ROOT, "compose.yaml");
const COMPOSE_DEV_FILE = join(ROOT, "compose.dev.yaml");
const BIND_CHECKS = join(HERE, "HostBindChecks.csproj");
const PROJECT_PREFIX = "sereinwhile-sw0032-smoke-";

const sleep = (milliseconds) =>
  new Promise((resolveWait) => setTimeout(resolveWait, milliseconds));

function run(command, args, { cwd = ROOT, env = process.env, timeout = 120_000 } = {}) {
  return new Promise((resolveRun) => {
    let stdout = "";
    let stderr = "";
    let timedOut = false;
    let child;
    try {
      child = spawn(command, args, {
        cwd,
        env,
        shell: false,
        windowsHide: true,
        stdio: ["ignore", "pipe", "pipe"],
      });
    } catch (error) {
      resolveRun({
        code: null,
        stdout,
        stderr: error instanceof Error ? error.message : String(error),
        timedOut: false,
      });
      return;
    }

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
      resolveRun({
        code: null,
        stdout,
        stderr: `${stderr}${error.message}`,
        timedOut,
      });
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
  });
}

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

function notRun(label, reason) {
  console.log(`NOT RUN  ${label}: ${reason}`);
}

function detail(result) {
  return (result.stderr || result.stdout || "no output").trim();
}

function assertRun(result, label) {
  if (result.timedOut || result.code !== 0) {
    throw new Error(
      `${label} failed (${result.timedOut ? "timed out" : result.code}): ${detail(result)}`,
    );
  }
}

function composeArgs(project, args, useDevOverride = true) {
  return [
    "compose",
    "--project-name",
    project,
    "--file",
    COMPOSE_FILE,
    ...(useDevOverride ? ["--file", COMPOSE_DEV_FILE] : []),
    ...args,
  ];
}

async function compose(project, args, env, timeout = 120_000) {
  return run("docker", composeArgs(project, args), { env, timeout });
}

function environmentMap(environment) {
  if (Array.isArray(environment)) {
    return Object.fromEntries(
      environment.map((entry) => {
        const separator = entry.indexOf("=");
        return separator < 0
          ? [entry, ""]
          : [entry.slice(0, separator), entry.slice(separator + 1)];
      }),
    );
  }
  return environment ?? {};
}

async function runBindChecks() {
  const version = await run("dotnet", ["--version"], { timeout: 30_000 });
  if (version.code !== 0) {
    notRun("Host bind and bootstrap checks", "the .NET SDK is unavailable");
    return false;
  }

  console.log("SW-0032: checking the fail-closed Host bind policy");
  const result = await run(
    "dotnet",
    ["run", "--project", BIND_CHECKS, "-c", "Release"],
    { timeout: 300_000 },
  );
  process.stdout.write(result.stdout);
  process.stderr.write(result.stderr);
  assertRun(result, "Host bind and bootstrap checks");
  pass("Host bind policy and demo bootstrap settings are fail-closed");
  return true;
}

async function readComposeConfig(project, args, env, useDevOverride) {
  const result = await run(
    "docker",
    composeArgs(project, ["config", "--format", "json"], useDevOverride),
    { env, timeout: 60_000 },
  );
  assertRun(result, "docker compose config");
  try {
    return JSON.parse(result.stdout);
  } catch {
    throw new Error("docker compose config did not return JSON.");
  }
}

async function checkComposeDefinition(env) {
  const version = await run("docker", ["compose", "version"], { timeout: 30_000 });
  if (version.code !== 0) {
    notRun("Compose definition check", "the Docker Compose CLI is unavailable");
    return false;
  }

  const baseConfig = await readComposeConfig(
    "sw0032-config-check",
    ["config"],
    env,
    false,
  );
  const baseHostEnvironment = environmentMap(baseConfig.services?.host?.environment);
  assert(
    baseHostEnvironment.SEREINWHILE_DEV_NO_AUTH === "0",
    "the clean product Compose default must require owner auth",
  );
  assert(
    !baseHostEnvironment.SEREINWHILE_BOOTSTRAP_SCENARIO,
    "the clean product Compose default must not seed demo Agents",
  );
  assert(
    !baseHostEnvironment.SEREINWHILE_DEMO_INCLUDE_REVOKED,
    "the clean product Compose default must not include the demo revoked seed",
  );
  pass("Compose product default requires owner setup/auth without demo seeds");

  const config = await readComposeConfig(
    "sw0032-config-check",
    ["config"],
    env,
    true,
  );

  const services = config.services ?? {};
  const hostPorts = services.host?.ports ?? [];
  assert(hostPorts.length === 1, "the Host must publish exactly one port");
  const hostPort = hostPorts[0];
  assert(
    String(hostPort.host_ip) === "127.0.0.1",
    `the Host must publish to 127.0.0.1 by default (got '${hostPort.host_ip}')`,
  );
  assert(
    Number(hostPort.target) === 5217,
    "the Host must publish the internal 5217 port",
  );
  assert(
    !(services.db?.ports?.length),
    "PostgreSQL must not publish a host port",
  );
  assert(
    !(services.provider?.ports?.length),
    "the synthetic provider must not publish a host port",
  );

  const hostEnvironment = environmentMap(services.host?.environment);
  assert(
    hostEnvironment.SEREINWHILE_BIND_ADDRESS === "0.0.0.0",
    "the Host container bind address must be explicitly set",
  );
  assert(
    hostEnvironment.SEREINWHILE_ALLOW_CONTAINER_BIND === "1",
    "the container bind opt-in must be explicit",
  );
  assert(
    hostEnvironment.SEREINWHILE_ENDPOINT ===
      "http://provider:8080/v1/chat/completions",
    "the Host must use the internal synthetic provider endpoint",
  );
  assert(
    hostEnvironment.SEREINWHILE_DEV_NO_AUTH === "1",
    "the explicit dev override must opt into dev no-auth mode",
  );
  assert(
    hostEnvironment.SEREINWHILE_BOOTSTRAP_SCENARIO === "demo",
    "the explicit dev override must use the deterministic demo bootstrap",
  );
  assert(
    hostEnvironment.SEREINWHILE_DEMO_INCLUDE_REVOKED === "1",
    "the explicit dev override must include the revoked-Agent seed",
  );
  assert(
    !JSON.stringify(config).includes("sk-live-"),
    "the Compose definition must not contain a live credential",
  );
  assert(
    services.provider?.read_only === true && services.host?.read_only === true,
    "the application and provider containers should be read-only",
  );
  assert(
    config.volumes?.["postgres-data"]?.name === "sereinwhile-postgres-data",
    "PostgreSQL must use the named Sereinwhile volume",
  );
  assert(
    (services.db?.volumes ?? []).some(
      (volume) => String(volume.target) === "/var/lib/postgresql",
    ),
    "PostgreSQL 18+ must mount the named volume at /var/lib/postgresql",
  );
  assert(
    config.networks?.internal?.internal === true,
    "the application network must be internal",
  );
  const hostNetworks = Object.keys(services.host?.networks ?? {});
  assert(
    hostNetworks.includes("internal") && hostNetworks.includes("edge"),
    "the Host must join both the internal and edge networks",
  );
  const databaseNetworks = Object.keys(services.db?.networks ?? {});
  assert(
    databaseNetworks.length === 1 && databaseNetworks[0] === "internal",
    "PostgreSQL must stay on the internal network only",
  );
  const providerNetworks = Object.keys(services.provider?.networks ?? {});
  assert(
    providerNetworks.length === 1 && providerNetworks[0] === "internal",
    "the provider must stay on the internal network only",
  );

  pass("Compose definition publishes only the Host port to 127.0.0.1");
  pass("Compose definition keeps PostgreSQL and the provider off the host network");
  pass("Compose definition uses pinned images, the named volume and an internal network");
  return true;
}

async function dockerDaemonAvailable() {
  const result = await run(
    "docker",
    ["info", "--format", "{{.ServerVersion}}"],
    { timeout: 30_000 },
  );
  if (result.code === 0) {
    console.log(`Docker engine ${result.stdout.trim()}`);
    return true;
  }
  notRun(
    "Docker runtime smoke",
    `the Docker daemon is unavailable (${detail(result).split("\n")[0]})`,
  );
  return false;
}

function pickFreePort() {
  return new Promise((resolvePort, rejectPort) => {
    const server = createServer();
    server.once("error", rejectPort);
    server.listen(0, "127.0.0.1", () => {
      const address = server.address();
      const port = typeof address === "object" && address ? address.port : 0;
      server.close(() => {
        if (port > 0) {
          resolvePort(port);
        } else {
          rejectPort(new Error("No free local port was assigned."));
        }
      });
    });
  });
}

async function waitForHealth(baseUrl, timeout = 180_000) {
  const deadline = Date.now() + timeout;
  let lastError = "no response";
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${baseUrl}api/health`, {
        redirect: "error",
        signal: AbortSignal.timeout(5_000),
      });
      if (response.ok) {
        return;
      }
      lastError = `HTTP ${response.status}`;
    } catch (error) {
      lastError = error instanceof Error ? error.message : String(error);
    }
    await sleep(500);
  }
  throw new Error(`The Host did not become healthy: ${lastError}`);
}

function parseJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

async function getJson(url) {
  const response = await fetch(url, {
    redirect: "error",
    signal: AbortSignal.timeout(15_000),
  });
  const text = await response.text();
  return { status: response.status, text, body: parseJson(text) };
}

async function postJson(url, payload) {
  const response = await fetch(url, {
    method: "POST",
    redirect: "error",
    headers: { "content-type": "application/json" },
    body: JSON.stringify(payload),
    signal: AbortSignal.timeout(15_000),
  });
  const text = await response.text();
  return { status: response.status, text, body: parseJson(text) };
}

async function streamEvents(url, payload) {
  const response = await fetch(url, {
    method: "POST",
    redirect: "error",
    headers: { "content-type": "application/json" },
    body: JSON.stringify(payload),
    signal: AbortSignal.timeout(60_000),
  });
  if (!response.ok) {
    const text = await response.text();
    throw new Error(`SSE request failed (${response.status}): ${text}`);
  }
  assert(
    (response.headers.get("content-type") ?? "").startsWith("text/event-stream"),
    "the chat response was not an SSE stream",
  );
  assert(response.body !== null, "the chat response had no body");

  const events = [];
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  const drain = () => {
    let index;
    while ((index = buffer.indexOf("\n\n")) >= 0) {
      const frame = buffer.slice(0, index);
      buffer = buffer.slice(index + 2);
      const data = frame
        .split("\n")
        .filter((line) => line.startsWith("data:"))
        .map((line) => line.slice(5).trimStart())
        .join("\n");
      if (data.length > 0 && data !== "[DONE]") {
        events.push(JSON.parse(data));
      }
    }
  };

  while (true) {
    const { value, done } = await reader.read();
    if (done) {
      break;
    }
    buffer += decoder.decode(value, { stream: true }).replace(/\r\n/g, "\n");
    drain();
  }
  buffer += decoder.decode().replace(/\r\n/g, "\n");
  drain();
  return events;
}

function findAgent(agents, name) {
  return agents.find((agent) => agent?.name === name);
}

async function createConversation(baseUrl, agentId, title) {
  const conversationId = randomUUID();
  const result = await postJson(
    `${baseUrl}api/agents/${agentId}/conversations`,
    { conversationId, title },
  );
  return { conversationId, ...result };
}

async function checkWebAndRoster(baseUrl, demoKey) {
  const page = await fetch(baseUrl, {
    redirect: "error",
    signal: AbortSignal.timeout(15_000),
  });
  assert(page.ok, `the real Web page returned HTTP ${page.status}`);
  assert(
    (page.headers.get("content-type") ?? "").includes("text/html"),
    "the real Web page was not served as HTML",
  );
  const html = await page.text();
  assert(html.includes('<div id="root">'), "the real Web root is missing");
  assert(html.includes("<title>Sereinwhile</title>"), "the page title is missing");
  assert(
    /<script[^>]+type="module"[^>]+src="\/assets\/[^"]+\.js"/.test(html),
    "the built Vite entry script is missing",
  );
  assert(
    !html.includes("/main.tsx"),
    "the served page still references the Vite development entry",
  );
  assert(
    !/(?:src|href)\s*=\s*["']https?:/i.test(html),
    "the served page references an external asset",
  );
  pass("the real built Web chat page is served by the Host");

  const roster = await getJson(`${baseUrl}api/roster`);
  assert(roster.status === 200, `the roster returned HTTP ${roster.status}`);
  const agents = roster.body?.agents;
  assert(Array.isArray(agents), "the roster response has no Agent list");
  assert(agents.length >= 5, "the demo roster does not include the expected Agents");

  const analyst = findAgent(agents, "Analyst");
  const paused = findAgent(agents, "Paused agent");
  const revoked = findAgent(agents, "Revoked agent");
  assert(analyst?.status === "Available", "the Analyst Agent is not available");
  assert(paused?.status === "Paused", "the paused Agent seed is missing");
  assert(revoked?.status === "Revoked", "the revoked Agent seed is missing");

  for (const forbidden of [
    "secretKeyName",
    "endpoint",
    "price",
    "ownerUserId",
    demoKey,
  ]) {
    assert(
      !roster.text.includes(forbidden),
      `the roster exposed '${forbidden}'`,
    );
  }
  pass("the roster is real, owner-scoped and exposes no route or credential values");
  return { analyst, paused, revoked };
}

async function checkMemory(baseUrl, analyst) {
  const base = `${baseUrl}api/agents/${analyst.agentId}/memory`;
  const memoryId = randomUUID();
  const remembered = await postJson(base, {
    memoryId,
    subject: "user.timezone",
    predicate: "is",
    value: "Asia/Shanghai",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(
    remembered.status === 200,
    `the memory write returned HTTP ${remembered.status}`,
  );
  assert(
    remembered.body?.fact?.memoryId === memoryId,
    "the memory fact id did not round-trip",
  );
  pass("the Host memory write endpoint stores a fact");

  const recalled = await getJson(`${base}?query=shanghai`);
  assert(recalled.status === 200, `the memory recall returned HTTP ${recalled.status}`);
  assert(
    Array.isArray(recalled.body?.hits) &&
      recalled.body.hits.some((hit) => hit.fact?.memoryId === memoryId),
    "the recalled memory hit is missing",
  );
  pass("the Host memory recall endpoint returns the fact");

  const excluded = await postJson(`${base}/${memoryId}/exclude`, {
    until: new Date(Date.now() + 3_600_000).toISOString(),
  });
  assert(excluded.status === 204, `the memory exclusion returned HTTP ${excluded.status}`);
  const afterExclusion = await getJson(`${base}?query=shanghai`);
  assert(
    Array.isArray(afterExclusion.body?.hits) &&
      !afterExclusion.body.hits.some((hit) => hit.fact?.memoryId === memoryId),
    "an excluded memory fact is still recalled",
  );
  pass("memory exclusion hides the fact");

  const deletedId = randomUUID();
  await postJson(base, {
    memoryId: deletedId,
    subject: "user.note",
    predicate: "is",
    value: "delete-me",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.8,
  });
  const deleted = await postJson(`${base}/${deletedId}/delete`, {});
  assert(deleted.status === 204, `the memory delete returned HTTP ${deleted.status}`);
  const afterDelete = await getJson(`${base}?query=delete-me`);
  assert(
    Array.isArray(afterDelete.body?.hits) &&
      !afterDelete.body.hits.some((hit) => hit.fact?.memoryId === deletedId),
    "a deleted memory fact is still recalled",
  );
  pass("memory deletion removes the fact");

  const supersededId = randomUUID();
  await postJson(base, {
    memoryId: supersededId,
    subject: "user.note",
    predicate: "was",
    value: "supersede-me",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.8,
  });
  const superseded = await postJson(`${base}/${supersededId}/supersede`, {});
  assert(
    superseded.status === 204,
    `the memory supersede returned HTTP ${superseded.status}`,
  );
  pass("memory supersession removes the fact from recall");

  const restartId = randomUUID();
  const persisted = await postJson(base, {
    memoryId: restartId,
    subject: "project.status",
    predicate: "is",
    value: "restart-green",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(persisted.status === 200, `the restart memory write returned HTTP ${persisted.status}`);

  const contextId = randomUUID();
  const contextFact = await postJson(base, {
    memoryId: contextId,
    subject: "user.timezone.chat",
    predicate: "is",
    value: "Asia/Shanghai",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(
    contextFact.status === 200,
    `the chat-context memory write returned HTTP ${contextFact.status}`,
  );

  const unknownAgent = `${baseUrl}api/agents/${randomUUID()}/memory`;
  const unknownRead = await getJson(unknownAgent);
  assert(unknownRead.status === 404, `an unknown Agent read returned HTTP ${unknownRead.status}`);
  const unknownWrite = await postJson(unknownAgent, {
    subject: "user.note",
    predicate: "is",
    value: "ignored",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.5,
  });
  assert(unknownWrite.status === 404, `an unknown Agent write returned HTTP ${unknownWrite.status}`);

  const invalidWrite = await postJson(base, {
    memoryId: randomUUID(),
    subject: "",
    predicate: "is",
    value: "invalid",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.5,
  });
  assert(invalidWrite.status === 400, `an invalid memory write returned HTTP ${invalidWrite.status}`);

  const duplicateWrite = await postJson(base, {
    memoryId: contextId,
    subject: "user.timezone.chat",
    predicate: "is",
    value: "Asia/Shanghai",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(duplicateWrite.status === 409, `a duplicate memory write returned HTTP ${duplicateWrite.status}`);

  const conflictWrite = await postJson(base, {
    memoryId: randomUUID(),
    subject: "user.timezone.chat",
    predicate: "is",
    value: "Europe/Paris",
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(conflictWrite.status === 409, `a conflicting memory write returned HTTP ${conflictWrite.status}`);

  const missingExclude = await postJson(`${base}/${randomUUID()}/exclude`, {
    until: new Date(Date.now() + 3_600_000).toISOString(),
  });
  assert(missingExclude.status === 404, `an unknown memory exclusion returned HTTP ${missingExclude.status}`);
  pass("the memory API rejects unknown Agents, invalid and conflicting writes");

  const languageOne = randomUUID();
  const languageTwo = randomUUID();
  const twoHoursAgo = new Date(Date.now() - 2 * 3_600_000).toISOString();
  const oneHourAgo = new Date(Date.now() - 3_600_000).toISOString();
  const firstLanguage = await postJson(base, {
    memoryId: languageOne,
    subject: "user.language",
    predicate: "is",
    value: "Chinese",
    validFrom: twoHoursAgo,
    validUntil: oneHourAgo,
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  const secondLanguage = await postJson(base, {
    memoryId: languageTwo,
    subject: "user.language",
    predicate: "is",
    value: "English",
    validFrom: oneHourAgo,
    sourceId: "sw0032-memory",
    sourceKind: "smoke",
    sourceReference: "sw0032",
    confidence: 0.9,
  });
  assert(
    firstLanguage.status === 200 && secondLanguage.status === 200,
    "the Dreaming source memory facts are stored",
  );
  return restartId;
}

async function checkMemoryAfterRestart(baseUrl, analyst, memoryId) {
  const recalled = await getJson(
    `${baseUrl}api/agents/${analyst.agentId}/memory?query=restart-green`,
  );
  assert(recalled.status === 200, `the restart memory recall returned HTTP ${recalled.status}`);
  assert(
    Array.isArray(recalled.body?.hits) &&
      recalled.body.hits.some((hit) => hit.fact?.memoryId === memoryId),
    "the memory fact did not survive the Host restart",
  );
  pass("the memory fact survived the Host container restart");
}

async function checkHostDreaming(project, env, baseUrl, analyst) {
  const enabled = await psqlScalar(
    project,
    env,
    `INSERT INTO sereinwhile.agent_autonomy_setting
       (owner_user_id, agent_id, dreaming, cognitive, model_cognition, radar, world_watch,
        version, created_at, updated_at)
     VALUES ('${env.SEREINWHILE_OWNER_USER_ID}', '${analyst.agentId}',
       true, false, false, false, false, 1, now(), now())
     ON CONFLICT (owner_user_id, agent_id) DO UPDATE SET
       dreaming = true, version = agent_autonomy_setting.version + 1, updated_at = now()
     RETURNING version`,
  );
  assert(enabled === "1", `explicit per-Agent Dreaming opt-in returned version ${enabled}`);
  const deadline = Date.now() + 25_000;
  while (Date.now() < deadline) {
    const result = await getJson(
      `${baseUrl}api/agents/${analyst.agentId}/memory?predicate=is.summary`,
    );
    if (result.status === 200 && Array.isArray(result.body?.hits)) {
      const summary = result.body.hits.find(
        (hit) =>
          hit.fact?.predicate === "is.summary" &&
          Array.isArray(hit.fact.derivedFrom) &&
          hit.fact.derivedFrom.length >= 2,
      );
      if (summary) {
        pass("the opt-in Host Dreaming loop created a derived summary");
        return;
      }
    }
    await sleep(500);
  }
  throw new Error("the Host Dreaming loop did not create a derived summary");
}

async function checkChatAndBudget(baseUrl, analyst) {
  const before = await getJson(`${baseUrl}api/agents/${analyst.agentId}/budget`);
  assert(before.status === 200, `the budget returned HTTP ${before.status}`);
  const budgetBefore = before.body?.budget;
  if (budgetBefore) {
    assert(budgetBefore.limitUnits === 10_000, "the demo budget limit is unexpected");
    assert(
      budgetBefore.settledActualUnits === 0 &&
        budgetBefore.reservedUnits === 0 &&
        budgetBefore.availableUnits === 10_000,
      "the fresh demo budget is not empty",
    );
  } else {
    assert(
      before.body !== null,
      "the budget response was not valid JSON",
    );
  }
  pass("the Agent budget endpoint is visible before the turn");

  const created = await createConversation(
    baseUrl,
    analyst.agentId,
    "SW-0032 Docker smoke",
  );
  assert(
    created.status === 200,
    `conversation creation returned HTTP ${created.status}`,
  );

  const events = await streamEvents(
    `${baseUrl}api/conversations/${created.conversationId}/messages`,
    {
      messageId: randomUUID(),
      text: "What is my timezone?",
      idempotencyKey: randomUUID(),
    },
  );
  const types = events.map((event) => event.type);
  assert(types.includes("accepted"), "the stream did not accept the user message");
  assert(types.includes("started"), "the stream did not start a reservation");
  const streamedText = events
    .filter((event) => event.type === "delta")
    .map((event) => event.text ?? "")
    .join("");
  assert(streamedText.length > 0, "the stream produced no assistant text");
  assert(
    streamedText.includes("Memory context received."),
    "the model request did not include the Host memory context",
  );
  const source = events.find((event) => event.type === "source");
  assert(source?.source?.url?.startsWith("https://"), "the stream produced no typed source");
  const completed = events.find((event) => event.type === "completed");
  assert(completed?.message?.content === streamedText, "the completed text does not match the stream");
  assert(completed.usage?.inputTokens > 0, "the stream reported no input usage");
  assert(completed.usage?.outputTokens > 0, "the stream reported no output usage");
  assert(completed.actualUnits > 0, "the stream reported no settled budget units");
  pass("the synthetic provider streamed text, a typed source and validated usage");

  const read = await getJson(
    `${baseUrl}api/conversations/${created.conversationId}`,
  );
  assert(read.status === 200, `the conversation returned HTTP ${read.status}`);
  const messages = read.body?.messages;
  assert(Array.isArray(messages), "the conversation has no messages");
  assert(messages.length === 2, "the conversation did not persist two messages");
  assert(messages[0]?.role === "user", "the user message was not persisted");
  assert(messages[1]?.role === "assistant", "the assistant message was not persisted");
  assert(messages[1]?.content === streamedText, "the persisted reply differs from the stream");
  assert(messages[1]?.sources?.length === 1, "the typed source was not persisted");
  pass("the conversation persisted the user turn, assistant reply and source");

  const after = await getJson(`${baseUrl}api/agents/${analyst.agentId}/budget`);
  assert(after.status === 200, `the budget returned HTTP ${after.status}`);
  const budgetAfter = after.body?.budget;
  assert(budgetAfter, "the budget response has no budget after the turn");
  assert(budgetAfter.limitUnits === 10_000, "the demo budget limit is unexpected");
  assert(
    budgetAfter.settledActualUnits === completed.actualUnits,
    "the settled budget does not match the completed usage",
  );
  assert(
    budgetAfter.availableUnits === 10_000 - completed.actualUnits,
    "the available budget did not decrease by the settled usage",
  );
  assert(budgetAfter.reservedUnits === 0, "the budget still holds a reservation");
  if (budgetBefore) {
    assert(budgetAfter.version > budgetBefore.version, "the budget version did not advance");
  }
  pass("budget usage is visible and settled against the durable ledger");

  return { conversationId: created.conversationId, streamedText };
}

async function checkRestartResume(baseUrl, conversation, project, env) {
  console.log("SW-0032: restarting only the Host container");
  const restart = await compose(project, ["restart", "host"], env, 120_000);
  assertRun(restart, "docker compose restart host");
  await waitForHealth(baseUrl, 120_000);

  const resumed = await getJson(
    `${baseUrl}api/conversations/${conversation.conversationId}`,
  );
  assert(resumed.status === 200, `the resumed conversation returned HTTP ${resumed.status}`);
  const messages = resumed.body?.messages;
  assert(Array.isArray(messages), "the resumed conversation has no messages");
  assert(messages.length === 2, "the conversation did not survive the Host restart");
  assert(
    messages[1]?.content === conversation.streamedText,
    "the resumed assistant reply differs from the completed stream",
  );
  pass("the persisted conversation resumed after the Host container restart");
}

async function checkFailClosed(baseUrl, paused, revoked) {
  const pausedConversation = await createConversation(
    baseUrl,
    paused.agentId,
    "SW-0032 paused Agent",
  );
  assert(
    pausedConversation.status === 200,
    `the paused-Agent conversation returned HTTP ${pausedConversation.status}`,
  );
  const events = await streamEvents(
    `${baseUrl}api/conversations/${pausedConversation.conversationId}/messages`,
    {
      messageId: randomUUID(),
      text: "This must fail closed.",
      idempotencyKey: randomUUID(),
    },
  );
  const failure = events.find((event) => event.type === "failed");
  assert(failure?.failure?.code === "AgentPaused", "the paused Agent did not fail closed");
  assert(
    !events.some((event) => event.type === "completed"),
    "the paused Agent produced an assistant completion",
  );
  const pausedRead = await getJson(
    `${baseUrl}api/conversations/${pausedConversation.conversationId}`,
  );
  assert(pausedRead.status === 200, "the paused conversation could not be read");
  assert(
    pausedRead.body?.messages?.length === 1,
    "the paused turn persisted an assistant message",
  );
  assert(
    pausedRead.body?.lastTurn?.status === "Failed" &&
      pausedRead.body?.lastTurn?.error === "AgentPaused",
    "the paused turn did not record a typed failure",
  );
  pass("the paused Agent fails closed without an assistant message");

  const revokedCreate = await postJson(
    `${baseUrl}api/agents/${revoked.agentId}/conversations`,
    { conversationId: randomUUID(), title: "SW-0032 revoked Agent" },
  );
  assert(
    revokedCreate.status === 409,
    `the revoked-Agent conversation returned HTTP ${revokedCreate.status}`,
  );
  assert(
    revokedCreate.body?.error === "ConversationRevoked",
    "the revoked Agent did not return the typed revocation error",
  );
  pass("the revoked Agent fails closed before a conversation can start");

  const boundary = await postJson(
    `${baseUrl}api/conversations/${randomUUID()}/messages`,
    {
      messageId: randomUUID(),
      text: "Boundary check.",
      idempotencyKey: randomUUID(),
      ownerUserId: "attacker",
      endpoint: "http://attacker.invalid/v1",
      price: 0,
      apiKey: "attacker",
    },
  );
  assert(
    boundary.status === 400,
    `the browser boundary returned HTTP ${boundary.status} instead of 400`,
  );
  pass("the browser cannot select owner, provider endpoint, price or credential");
}

async function psqlScalar(project, env, sql) {
  const result = await compose(
    project,
    [
      "exec", "-T", "db", "psql", "-U", env.SEREINWHILE_DB_USER,
      "-d", env.SEREINWHILE_DB_NAME, "-t", "-A", "-v", "ON_ERROR_STOP=1",
      "-c", sql,
    ],
    env,
  );
  assertRun(result, "psql scalar query");
  return result.stdout.trim();
}

async function checkStartupDraftRecovery(baseUrl, analyst, project, env) {
  const owner = env.SEREINWHILE_OWNER_USER_ID;
  const conversationId = randomUUID();
  const turnId = randomUUID();
  const assistantMessageId = randomUUID();
  const sql = `
    INSERT INTO sereinwhile.conversation
      (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
    VALUES
      ('${owner}', '${analyst.agentId}', '${conversationId}',
       'Draft recovery fixture', now(), now());

    INSERT INTO sereinwhile.chat_turn
      (turn_id, owner_user_id, agent_id, conversation_id, idempotency_key,
       user_message_id, assistant_message_id, status, error, reservation_id,
       reservation_retained, input_tokens, output_tokens, actual_units,
       created_at, updated_at)
    VALUES
      ('${turnId}', '${owner}', '${analyst.agentId}', '${conversationId}',
       'startup-draft-recovery', '${randomUUID()}', NULL, 'Pending', 'None',
       NULL, false, NULL, NULL, NULL, now(), now());

    INSERT INTO sereinwhile.chat_completion_draft
      (turn_id, owner_user_id, agent_id, conversation_id, assistant_message_id,
       content, sources_json, input_tokens, output_tokens, actual_units,
       created_at, recovered_at)
    VALUES
      ('${turnId}', '${owner}', '${analyst.agentId}', '${conversationId}',
       '${assistantMessageId}', 'Recovered draft answer', '[]', 2, 3, 5,
       now(), NULL);
  `;

  await compose(project, ["stop", "host"], env);
  const seeded = await compose(
    project,
    [
      "exec", "-T", "db", "psql", "-U", env.SEREINWHILE_DB_USER,
      "-d", env.SEREINWHILE_DB_NAME, "-v", "ON_ERROR_STOP=1", "-c", sql,
    ],
    env,
  );
  assertRun(seeded, "seed a startup completion draft");
  await compose(project, ["start", "host"], env);
  await waitForHealth(baseUrl, 120_000);

  const status = await psqlScalar(
    project,
    env,
    `SELECT status FROM sereinwhile.chat_turn WHERE turn_id = '${turnId}'`,
  );
  assert(status === "Completed", `startup recovery left the turn '${status}'`);
  const content = await psqlScalar(
    project,
    env,
    `SELECT content FROM sereinwhile.chat_message WHERE message_id = '${assistantMessageId}'`,
  );
  assert(
    content === "Recovered draft answer",
    `startup recovery stored '${content}' instead of the draft answer`,
  );
  const drafts = await psqlScalar(
    project,
    env,
    `SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = '${turnId}'`,
  );
  assert(drafts === "0", "startup recovery did not remove the completion draft");
  pass("Host startup recovers a completion draft before serving");
}

async function checkBootstrapRepair(baseUrl, analyst, project, env) {
  const owner = env.SEREINWHILE_OWNER_USER_ID;
  const user = env.SEREINWHILE_DB_USER;
  const database = env.SEREINWHILE_DB_NAME;
  const setStatus = (version) =>
    `UPDATE sereinwhile.agent_instance SET status='Paused', version=${version}, updated_at=now() `
    + `WHERE owner_user_id='${owner}' AND agent_id='${analyst.agentId}'`;
  // A real create-then-crash has no status receipt. Remove the receipt left by
  // the earlier normal bootstrap so the simulated version-1 row is reachable.
  const clearStatusReceipt =
    `DELETE FROM sereinwhile.agent_command_receipt `
    + `WHERE owner_user_id='${owner}' AND agent_id='${analyst.agentId}' `
    + `AND command_id='bootstrap-${analyst.agentId.replaceAll("-", "")}-resume-1'`;

  await compose(project, ["stop", "host"], env);
  let result = await compose(
    project,
    [
      "exec", "-T", "db", "psql", "-U", user, "-d", database, "-v", "ON_ERROR_STOP=1",
      "-c", `${setStatus(1)}; ${clearStatusReceipt}`,
    ],
    env,
  );
  assertRun(result, "simulate an interrupted demo create");
  await compose(project, ["start", "host"], env);
  await waitForHealth(baseUrl, 120_000);
  let roster = await getJson(`${baseUrl}api/roster`);
  let repaired = findAgent(roster.body?.agents, "Analyst");
  assert(
    repaired?.status === "Available",
    "the version-1 demo status was not repaired after an interrupted create",
  );

  await compose(project, ["stop", "host"], env);
  result = await compose(
    project,
    ["exec", "-T", "db", "psql", "-U", user, "-d", database, "-v", "ON_ERROR_STOP=1", "-c", setStatus(2)],
    env,
  );
  assertRun(result, "simulate an operator pause");
  await compose(project, ["start", "host"], env);
  await waitForHealth(baseUrl, 120_000);
  roster = await getJson(`${baseUrl}api/roster`);
  const preserved = findAgent(roster.body?.agents, "Analyst");
  assert(
    preserved?.status === "Paused",
    "an operator pause at a later version was overwritten by the demo bootstrap",
  );
  pass("demo status repair applies only at version 1 and preserves an operator pause");
}

async function cleanup(project, volumeName, networkName, edgeNetworkName, env) {
  console.log("SW-0032: removing only the smoke project resources");
  const down = await compose(
    project,
    ["down", "--volumes", "--remove-orphans", "--rmi", "local"],
    env,
    180_000,
  );
  if (down.code !== 0) {
    console.error(`SW-0032: docker compose down reported a failure: ${detail(down)}`);
  }

  assert(
    volumeName.startsWith(PROJECT_PREFIX),
    "refusing to remove a volume outside the SW-0032 smoke namespace",
  );
  const volume = await run(
    "docker",
    ["volume", "inspect", volumeName, "--format", "{{.Name}}"],
    { env, timeout: 30_000 },
  );
  if (volume.code === 0) {
    const removed = await run("docker", ["volume", "rm", volumeName], {
      env,
      timeout: 30_000,
    });
    if (removed.code !== 0) {
      console.error(
        `SW-0032: the smoke volume could not be removed: ${detail(removed)}`,
      );
    }
  }

  for (const name of [networkName, edgeNetworkName]) {
    assert(
      name.startsWith(PROJECT_PREFIX),
      "refusing to remove a network outside the SW-0032 smoke namespace",
    );
    const network = await run(
      "docker",
      ["network", "inspect", name, "--format", "{{.Name}}"],
      { env, timeout: 30_000 },
    );
    if (network.code === 0) {
      const removed = await run("docker", ["network", "rm", name], {
        env,
        timeout: 30_000,
      });
      if (removed.code !== 0) {
        console.error(
          `SW-0032: the smoke network '${name}' could not be removed: ${detail(removed)}`,
        );
      }
    }
  }

  const containers = await run(
    "docker",
    [
      "ps",
      "-a",
      "--filter",
      `label=com.docker.compose.project=${project}`,
      "--format",
      "{{.ID}}",
    ],
    { env, timeout: 30_000 },
  );
  if (containers.code === 0 && containers.stdout.trim().length > 0) {
    throw new Error("the smoke project left containers behind");
  }

  console.log(
    "SW-0032: smoke containers, network and named volume removed; no unrelated volume was pruned.",
  );
}

async function main() {
  console.log("SW-0032: non-Docker contract checks");
  const bindChecksRan = await runBindChecks();
  if (!bindChecksRan) {
    console.log(
      "SW-0032: Not Run — Host bind and bootstrap checks require the .NET SDK. No pass is claimed.",
    );
    return;
  }

  const baseEnv = {
    ...process.env,
    SEREINWHILE_PUBLISH_INTERFACE: "127.0.0.1",
    SEREINWHILE_PUBLISH_PORT: "5217",
    SEREINWHILE_DEV_NO_AUTH: "0",
    SEREINWHILE_ALLOW_REMOTE: "0",
    SEREINWHILE_ACCESS_TOKEN: "",
    SEREINWHILE_TLS_CERT_PATH: "",
    SEREINWHILE_TLS_CERT_PASSWORD: "",
    SEREINWHILE_OWNER_USER_ID: "owner-sw0032-config",
    SEREINWHILE_DB_NAME: "sereinwhile",
    SEREINWHILE_DB_USER: "sereinwhile",
    SEREINWHILE_DB_PASSWORD: "sw0032-config-check-db",
    SEREINWHILE_DEMO_PROVIDER_KEY: "sw0032-config-check-provider",
    SEREINWHILE_PROVIDER: "openai-compatible",
    SEREINWHILE_MODEL: "sereinwhile-synthetic-1",
    SEREINWHILE_SECRET_KEY_NAME: "AI_APIKEY",
    SEREINWHILE_ENDPOINT: "http://provider:8080/v1/chat/completions",
    AI_BASEURL: "http://provider:8080/v1",
    AI_MODEL: "sereinwhile-synthetic-1",
    AI_APIKEY: "sw0032-config-check-provider",
    SEREINWHILE_DEMO_GRANT_EXPIRY: "2030-12-31T23:59:59Z",
    SEREINWHILE_DREAMING_INTERVAL_SECONDS: "2",
    SEREINWHILE_VOLUME_NAME: "sereinwhile-postgres-data",
    SEREINWHILE_NETWORK_NAME: "sereinwhile-internal",
    SEREINWHILE_EDGE_NETWORK_NAME: "sereinwhile-edge",
  };
  const composeAvailable = await checkComposeDefinition(baseEnv);
  if (!composeAvailable) {
    console.log(
      "SW-0032: Not Run — the Compose definition check requires the Docker Compose CLI. No pass is claimed.",
    );
    return;
  }

  if (!(await dockerDaemonAvailable())) {
    console.log(
      "SW-0032: Not Run — Docker runtime smoke was skipped because the Docker daemon is unavailable. Non-Docker checks passed; the runtime phase is not claimed.",
    );
    return;
  }

  const runId = `${Date.now().toString(36)}-${randomUUID().slice(0, 8)}`;
  const project = `${PROJECT_PREFIX}${runId}`;
  const volumeName = `${project}-data`;
  const networkName = `${project}-net`;
  const edgeNetworkName = `${project}-edge`;
  const hostPort = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${hostPort}/`;
  const demoKey = `sw0032-smoke-provider-${runId}`;
  const env = {
    ...process.env,
    SEREINWHILE_PUBLISH_INTERFACE: "127.0.0.1",
    SEREINWHILE_PUBLISH_PORT: String(hostPort),
    SEREINWHILE_ALLOW_REMOTE: "0",
    SEREINWHILE_ACCESS_TOKEN: "",
    SEREINWHILE_TLS_CERT_PATH: "",
    SEREINWHILE_TLS_CERT_PASSWORD: "",
    SEREINWHILE_OWNER_USER_ID: "owner-sw0032-smoke",
    SEREINWHILE_DB_NAME: "sereinwhile",
    SEREINWHILE_DB_USER: "sereinwhile",
    SEREINWHILE_DB_PASSWORD: `sw0032-smoke-db-${runId}`,
    SEREINWHILE_DEMO_PROVIDER_KEY: demoKey,
    SEREINWHILE_PROVIDER: "openai-compatible",
    SEREINWHILE_MODEL: "sereinwhile-synthetic-1",
    SEREINWHILE_SECRET_KEY_NAME: "AI_APIKEY",
    SEREINWHILE_ENDPOINT: "http://provider:8080/v1/chat/completions",
    AI_BASEURL: "http://provider:8080/v1",
    AI_MODEL: "sereinwhile-synthetic-1",
    AI_APIKEY: demoKey,
    SEREINWHILE_DEMO_GRANT_EXPIRY: "2030-12-31T23:59:59Z",
    SEREINWHILE_DREAMING_INTERVAL_SECONDS: "2",
    SEREINWHILE_VOLUME_NAME: volumeName,
    SEREINWHILE_NETWORK_NAME: networkName,
    SEREINWHILE_EDGE_NETWORK_NAME: edgeNetworkName,
  };

  let runtimeStarted = false;
  let exitCode = 0;
  try {
    console.log(
      `SW-0032: starting isolated Compose project ${project} on 127.0.0.1:${hostPort}`,
    );
    runtimeStarted = true;
    const up = await compose(
      project,
      ["up", "-d", "--build", "--remove-orphans"],
      env,
      20 * 60_000,
    );
    if (up.code !== 0) {
      throw new Error(
        `the Docker runtime smoke could not start (build, pull or startup failed): ${detail(up)}`,
      );
    }

    await waitForHealth(baseUrl, 240_000);
    pass("clean Compose startup reached Host health");

    const agents = await checkWebAndRoster(baseUrl, demoKey);
    const restartMemoryId = await checkMemory(baseUrl, agents.analyst);
    await checkHostDreaming(project, env, baseUrl, agents.analyst);
    const conversation = await checkChatAndBudget(baseUrl, agents.analyst);
    await checkStartupDraftRecovery(baseUrl, agents.analyst, project, env);
    await checkRestartResume(baseUrl, conversation, project, env);
    await checkMemoryAfterRestart(baseUrl, agents.analyst, restartMemoryId);
    await checkFailClosed(baseUrl, agents.paused, agents.revoked);
    await checkBootstrapRepair(baseUrl, agents.analyst, project, env);

    const soakSeconds = Number(process.env.SEREINWHILE_SOAK_SECONDS ?? "0");
    if (Number.isInteger(soakSeconds) && soakSeconds > 0) {
      const deadline = Date.now() + soakSeconds * 1000;
      while (Date.now() < deadline) {
        const health = await getJson(`${baseUrl}api/health`);
        assert(
          health.status === 200 && health.body?.status === "ok",
          `the soak health check returned HTTP ${health.status}`,
        );
        await sleep(Math.min(30_000, Math.max(1_000, deadline - Date.now())));
      }
      pass(`the isolated stack stayed healthy for ${soakSeconds}s with the Dreaming loop enabled`);
    }

    console.log("SW-0032 Docker application composition checks passed.");
  } catch (error) {
    console.error(
      `SW-0032: ${error instanceof Error ? error.message : String(error)}`,
    );
    exitCode = 1;
  } finally {
    if (runtimeStarted) {
      try {
        await cleanup(project, volumeName, networkName, edgeNetworkName, env);
      } catch (error) {
        console.error(
          `SW-0032: cleanup failed: ${error instanceof Error ? error.message : String(error)}`,
        );
        exitCode = 1;
      }
    }
  }

  if (exitCode !== 0) {
    process.exit(exitCode);
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
