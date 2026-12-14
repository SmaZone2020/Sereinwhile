// SW-0017 opt-in live provider smoke.
//
// This is an operator check, not part of the deterministic CI matrix. It starts
// a disposable PostgreSQL cluster and the real Host, sends one short chat turn
// to a configured OpenAI-compatible endpoint, then verifies the streamed reply,
// usage, persistence and budget settlement. It makes a real paid request only
// when the operator explicitly opts in.
//
// Required environment:
//   SEREINWHILE_LIVE_TEST=1
//   SEREINWHILE_LIVE_API_KEY=<credential value>
//   SEREINWHILE_LIVE_ENDPOINT=https://host/v1/chat/completions
//   SEREINWHILE_LIVE_MODEL=<model id>
// Optional environment:
//   SEREINWHILE_LIVE_MAX_OUTPUT_TOKENS (default 1024)
//   SEREINWHILE_LIVE_INPUT_PRICE (default 1000 units per million tokens)
//   SEREINWHILE_LIVE_OUTPUT_PRICE (default 3000 units per million tokens)
//   PG_BIN (PostgreSQL tool directory, as for runner.mjs)
//
// The credential is read from the process environment only. It is never
// printed, written to the repository or sent to PostgreSQL. The Host receives
// it through the same environment variable named by SEREINWHILE_SECRET_KEY_NAME.

import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  pickFreePort,
  resolvePgBin,
} from "./lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = join(HERE, "..", "..", "..");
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

const SECRET_NAME = "SEREINWHILE_LIVE_API_KEY";
const OWNER = "owner-live-smoke";
const DATABASE = "sereinwhile_live_smoke";

if (process.env.SEREINWHILE_LIVE_TEST !== "1") {
  console.log(
    "NOT RUN  SW-0017 live provider smoke: set SEREINWHILE_LIVE_TEST=1, "
      + `${SECRET_NAME}, SEREINWHILE_LIVE_ENDPOINT and SEREINWHILE_LIVE_MODEL to opt in.`,
  );
  process.exit(0);
}

const credential = process.env[SECRET_NAME];
if (!credential) {
  console.error(`SW-0017 live smoke: ${SECRET_NAME} is required when SEREINWHILE_LIVE_TEST=1.`);
  process.exit(1);
}

function redact(value) {
  return String(value).split(credential).join("[redacted]");
}

function required(name) {
  const value = process.env[name]?.trim();
  if (!value) {
    throw new Error(`${name} is required.`);
  }
  return value;
}

function positiveInteger(name, fallback) {
  const raw = process.env[name];
  if (raw === undefined || raw.length === 0) {
    return fallback;
  }
  if (!/^[0-9]+$/.test(raw) || Number(raw) <= 0) {
    throw new Error(`${name} must be a positive integer.`);
  }
  return Number(raw);
}

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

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

async function waitForHealth(baseUrl, timeoutMs = 90_000) {
  const deadline = Date.now() + timeoutMs;
  let last = "no response";
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${baseUrl}api/health`, {
        signal: AbortSignal.timeout(2_000),
      });
      if (response.ok) {
        return;
      }
      last = `HTTP ${response.status}`;
    } catch (error) {
      last = error.message;
    }
    await new Promise((resolveDelay) => setTimeout(resolveDelay, 250));
  }
  throw new Error(`The Host health endpoint did not become ready: ${last}`);
}

async function getJson(url) {
  const response = await fetch(url, { signal: AbortSignal.timeout(20_000) });
  const text = await response.text();
  if (!response.ok) {
    throw new Error(`${url} returned HTTP ${response.status}: ${text}`);
  }
  return JSON.parse(text);
}

async function postJson(url, body) {
  const response = await fetch(url, {
    method: "POST",
    headers: { "content-type": "application/json", accept: "application/json" },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(20_000),
  });
  const text = await response.text();
  if (!response.ok) {
    throw new Error(`${url} returned HTTP ${response.status}: ${text}`);
  }
  return JSON.parse(text);
}

async function streamEvents(url, body, timeoutMs = 180_000) {
  const response = await fetch(url, {
    method: "POST",
    headers: {
      "content-type": "application/json",
      accept: "text/event-stream",
    },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(timeoutMs),
  });
  if (!response.ok) {
    const text = await response.text();
    throw new Error(`${url} returned HTTP ${response.status}: ${text}`);
  }
  assert(response.body !== null, "The event stream body is empty.");
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  const events = [];
  for (;;) {
    const { value, done } = await reader.read();
    if (done) {
      break;
    }
    buffer += decoder.decode(value, { stream: true }).replace(/\r\n/g, "\n");
    let boundary = buffer.indexOf("\n\n");
    while (boundary >= 0) {
      const frame = buffer.slice(0, boundary);
      buffer = buffer.slice(boundary + 2);
      for (const line of frame.split("\n")) {
        if (!line.startsWith("data:")) {
          continue;
        }
        const data = line.slice(5).trim();
        if (data.length > 0) {
          events.push(JSON.parse(data));
        }
      }
      boundary = buffer.indexOf("\n\n");
    }
  }
  return events;
}

function assertNoCredential(value, label) {
  assert(
    !JSON.stringify(value).includes(credential),
    `The credential appeared in ${label}.`,
  );
}

async function main() {
  const endpoint = required("SEREINWHILE_LIVE_ENDPOINT");
  const model = required("SEREINWHILE_LIVE_MODEL");
  const maxOutputTokens = positiveInteger("SEREINWHILE_LIVE_MAX_OUTPUT_TOKENS", 1024);
  const inputPrice = positiveInteger("SEREINWHILE_LIVE_INPUT_PRICE", 1000);
  const outputPrice = positiveInteger("SEREINWHILE_LIVE_OUTPUT_PRICE", 3000);

  let endpointUrl;
  try {
    endpointUrl = new URL(endpoint);
  } catch {
    throw new Error("SEREINWHILE_LIVE_ENDPOINT must be an absolute HTTP(S) URL.");
  }
  const loopback = ["127.0.0.1", "localhost", "::1", "[::1]"].includes(endpointUrl.hostname);
  assert(
    endpointUrl.protocol === "https:" || (endpointUrl.protocol === "http:" && loopback),
    "The live endpoint must use HTTPS unless it is loopback.",
  );
  assert(
    !endpointUrl.username && !endpointUrl.password,
    "The live endpoint must not contain credentials.",
  );

  const build = await run("dotnet", ["build", HOST_PROJECT, "-c", "Release", "--nologo"]);
  if (build.code !== 0 || build.timedOut) {
    throw new Error(`The Host Release build failed:\n${redact(build.stderr || build.stdout)}`);
  }
  console.log("PASS  Host Release build");

  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  const baseDir = await mkdtemp(join(tmpdir(), "sw0017-live-"));
  assertDisposableDir(baseDir, { prefix: "sw0017-live-" });
  const cluster = new PgCluster({ pgBin, baseDir });
  const hostPort = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${hostPort}/`;
  let host = null;
  let hostLog = "";
  let credentialSeen = false;
  let clusterStarted = false;
  let succeeded = false;

  try {
    await cluster.init();
    await cluster.start();
    clusterStarted = true;
    await cluster.createDatabase(DATABASE);

    const env = {
      ...process.env,
      SEREINWHILE_OWNER_USER_ID: OWNER,
      SEREINWHILE_DATABASE:
        `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};`
        + `Username=${cluster.superuser};Password=${cluster.password};`
        + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30",
      SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
      SEREINWHILE_PORT: String(hostPort),
      SEREINWHILE_PROVIDER: "openai-compatible",
      SEREINWHILE_MODEL: model,
      SEREINWHILE_ENDPOINT: endpoint,
      SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
      SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: String(inputPrice),
      SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: String(outputPrice),
      SEREINWHILE_MAX_OUTPUT_TOKENS: String(maxOutputTokens),
      SEREINWHILE_DEADLINE_SECONDS: "120",
      SEREINWHILE_DEV_NO_AUTH: "1",
      SEREINWHILE_BOOTSTRAP_SCENARIO: "demo",
      [SECRET_NAME]: credential,
    };

    host = spawn("dotnet", [HOST_DLL], {
      cwd: ROOT,
      env,
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
    });
    const appendHostLog = (chunk) => {
      const text = chunk.toString();
      if (text.includes(credential)) {
        credentialSeen = true;
      }
      hostLog += text;
      if (hostLog.length > 65_536) {
        hostLog = hostLog.slice(-65_536);
      }
    };
    host.stdout.on("data", appendHostLog);
    host.stderr.on("data", appendHostLog);

    await waitForHealth(baseUrl);
    const roster = await getJson(`${baseUrl}api/roster`);
    const available = roster.agents.filter((agent) => agent.status === "Available");
    assert(available.length > 0, "The demo roster has no Available Agent.");
    const agent = available.find((candidate) => candidate.name === "Analyst") ?? available[0];
    assertNoCredential(roster, "the roster response");
    assert(
      !JSON.stringify(roster).includes(endpoint),
      "The roster response exposed the provider endpoint.",
    );
    console.log(`PASS  live Host roster (${roster.agents.length} Agents)`);

    const conversationId = randomUUID();
    await postJson(`${baseUrl}api/agents/${agent.agentId}/conversations`, {
      conversationId,
      title: "Live provider smoke",
    });
    console.log("PASS  live conversation created");

    const messageId = randomUUID();
    const events = await streamEvents(
      `${baseUrl}api/conversations/${conversationId}/messages`,
      {
        messageId,
        text: "Answer with the single word: LIVE_OK",
        idempotencyKey: `live-${randomUUID()}`,
      },
    );
    const types = events.map((event) => event.type);
    const completed = events.find((event) => event.type === "completed");
    const failed = events.find((event) => event.type === "failed");
    assert(!failed, `The live stream failed: ${JSON.stringify(failed?.failure)}`);
    assert(completed, `The live stream had no completion. Events: ${types.join(",")}`);
    assert(
      typeof completed.message?.content === "string"
        && completed.message.content.length > 0,
      "The live completion content is empty. Raise SEREINWHILE_LIVE_MAX_OUTPUT_TOKENS if the model spent the cap on reasoning.",
    );
    assert(
      completed.usage?.inputTokens > 0 && completed.usage?.outputTokens > 0,
      `The live usage is invalid: ${JSON.stringify(completed.usage)}`,
    );
    assert(completed.actualUnits > 0, "The live actual units are not positive.");
    assertNoCredential(events, "the live event stream");
    console.log(
      `PASS  live stream completed (${types.join(",")}; `
        + `in=${completed.usage.inputTokens}, out=${completed.usage.outputTokens}, `
        + `units=${completed.actualUnits}, `
        + `text=${JSON.stringify(completed.message.content.slice(0, 80))})`,
    );

    const conversation = await getJson(
      `${baseUrl}api/conversations/${conversationId}`,
    );
    assert(
      conversation.messages.length === 2,
      "The live conversation does not have two messages.",
    );
    assert(
      conversation.lastTurn?.status === "Completed",
      `The live turn is ${conversation.lastTurn?.status}.`,
    );
    assert(
      conversation.messages[1].messageId === completed.message.messageId,
      "The persisted assistant message does not match the completed event.",
    );
    assertNoCredential(conversation, "the conversation response");
    console.log("PASS  live conversation and turn persisted");

    const budget = await getJson(`${baseUrl}api/agents/${agent.agentId}/budget`);
    assert(budget.budget, "The live budget is missing.");
    assert(
      budget.budget.settledActualUnits > 0,
      "The live budget did not settle usage.",
    );
    assert(
      budget.budget.reservedUnits === 0,
      "The live budget still has a reservation.",
    );
    assertNoCredential(budget, "the budget response");
    assert(
      !JSON.stringify(budget).includes(endpoint),
      "The budget response exposed the provider endpoint.",
    );
    console.log(
      `PASS  live budget settled (settled=${budget.budget.settledActualUnits}, `
        + `reserved=${budget.budget.reservedUnits})`,
    );

    assert(
      !credentialSeen,
      "The Host output contains the credential.",
    );
    console.log("PASS  no credential in Host output or API responses");
    succeeded = true;
  } finally {
    if (host) {
      host.kill();
      await new Promise((resolveExit) => {
        if (host.exitCode !== null) {
          resolveExit();
          return;
        }
        const timer = setTimeout(() => {
          host.kill("SIGKILL");
          resolveExit();
        }, 10_000);
        host.once("exit", () => {
          clearTimeout(timer);
          resolveExit();
        });
      });
    }
    if (clusterStarted) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0017 live smoke: cluster stop failed: ${redact(error.message)}`);
      }
    }
    try {
      await rm(baseDir, { recursive: true, force: true });
      console.log("SW-0017 live smoke: disposable cluster removed.");
    } catch (error) {
      console.error(`SW-0017 live smoke: cleanup failed: ${redact(error.message)}`);
    }
    if (!succeeded && hostLog.length > 0) {
      const sanitized = redact(hostLog).trim();
      if (sanitized.length > 0) {
        const tail = sanitized.split(/\r?\n/).slice(-20).join("\n");
        console.error(`SW-0017 live smoke: Host output tail:\n${tail}`);
      }
    }
  }
}

main().then(
  () => {
    console.log("SW-0017 live provider smoke passed.");
  },
  (error) => {
    process.exitCode = 1;
    console.error(`SW-0017 live provider smoke failed: ${redact(error.stack ?? error.message)}`);
  },
);
