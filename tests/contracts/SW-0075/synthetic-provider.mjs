// SW-0075 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Never logs prompts, credentials or request bodies. The mode
// file chooses tool-call or memory-extraction fixture outputs; chat turns always
// stream a fixed synthetic answer. Capture contains only bounded counts/lengths.
import { createServer } from "node:http";
import { readFileSync, writeFileSync } from "node:fs";

const port = Number(process.env.SW0075_PROVIDER_PORT ?? "0");
const capturePath = process.env.SW0075_PROVIDER_CAPTURE ?? "";
const modePath = process.env.SW0075_PROVIDER_MODE ?? "";
if (!Number.isInteger(port) || port <= 0 || !capturePath || !modePath) {
  console.error("SW-0075 provider: port, capture and mode paths are required.");
  process.exit(1);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const textFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });

const CHAT_REPLY = "SW0075_CHAT_REPLY_SENTINEL";
const PRIVATE_SENTINEL = "PRIVATE_REASONING_SENTINEL";

const toolProposals = {
  "tool-readonly": {
    action: "CallTool",
    toolName: "mock:echo",
    resource: "docs/readme.txt",
    class: "ReadOnly",
    arguments: { text: "SW0075_TOOL_OUTPUT_SENTINEL" },
    summary: "Read the granted document with the read-only echo tool.",
  },
  "tool-external": {
    action: "CallTool",
    toolName: "mock:echo",
    resource: "outbox/message",
    class: "External",
    arguments: { text: "external-payload" },
    summary: "Send an external request requiring owner approval.",
  },
  "tool-mutating": {
    action: "CallTool",
    toolName: "mock:echo",
    resource: "notes/one.txt",
    class: "Mutating",
    arguments: { text: "mutation-payload" },
    summary: "Change a granted note requiring owner approval.",
  },
};

const finishProposal = {
  action: "Finish",
  toolName: null,
  resource: null,
  class: null,
  arguments: null,
  summary: "Finish the bounded tool-call run.",
};

const malformedTool = JSON.stringify({
  action: "CallTool",
  toolName: "mock:echo",
  resource: "docs/readme.txt",
  class: "ReadOnly",
  arguments: { text: "never-executed" },
  summary: "invalid",
  reasoning: PRIVATE_SENTINEL,
});

const validMemory = JSON.stringify({
  candidates: [
    {
      subject: "user.preference",
      predicate: "likes",
      value: "SW0075_CANDIDATE_GREEN_TEA",
      confidence: 0.9,
    },
    {
      subject: "user.timezone",
      predicate: "is",
      value: "Asia/Shanghai",
      confidence: 0.85,
    },
    {
      subject: "user.credential",
      predicate: "password",
      value: "hunter2",
      confidence: 0.9,
    },
  ],
});

const malformedMemory = JSON.stringify({
  candidates: [
    {
      subject: "user.note",
      predicate: "says",
      value: PRIVATE_SENTINEL,
      confidence: 0.5,
      reasoning: PRIVATE_SENTINEL,
    },
  ],
});

let counts = { total: 0, chat: 0, tool: 0, memory: 0 };
let lastMaxOutputTokens = null;
let lastMessageCount = 0;
let lastRequestChars = 0;

function readMode() {
  try {
    const value = readFileSync(modePath, "utf8").trim();
    if (value.length > 0) {
      return value;
    }
  } catch {
    // Default only when the fixture mode file is absent.
  }
  return "default";
}

function writeCapture(body) {
  const messages = Array.isArray(body?.messages) ? body.messages : [];
  const requestChars = messages.reduce(
    (total, message) =>
      total + (typeof message?.content === "string" ? message.content.length : 0),
    0,
  );
  lastMaxOutputTokens = body?.max_tokens ?? null;
  lastMessageCount = messages.length;
  lastRequestChars = requestChars;
  writeFileSync(
    capturePath,
    JSON.stringify({
      ...counts,
      lastMaxOutputTokens,
      lastMessageCount,
      lastRequestChars,
    }),
    "utf8",
  );
}

function responseText(messages) {
  const system = typeof messages[0]?.content === "string" ? messages[0].content : "";
  const user = typeof messages[1]?.content === "string" ? messages[1].content : "";
  const mode = readMode();
  if (system.includes("tool-call worker")) {
    counts.tool += 1;
    if (mode === "tool-malformed") {
      return malformedTool;
    }
    let step = 1;
    try {
      const payload = JSON.parse(user);
      step = Number(payload?.step ?? 1);
    } catch {
      step = 1;
    }
    if (step >= 2) {
      return JSON.stringify(finishProposal);
    }
    const proposal = toolProposals[mode] ?? toolProposals["tool-readonly"];
    return JSON.stringify(proposal);
  }
  if (system.includes("memory-extraction worker")) {
    counts.memory += 1;
    return mode === "memory-malformed" ? malformedMemory : validMemory;
  }
  counts.chat += 1;
  return CHAT_REPLY;
}

const server = createServer((request, response) => {
  if (request.method === "GET" && request.url === "/health") {
    response.writeHead(200, { "content-type": "application/json" }).end("{\"status\":\"ok\"}");
    return;
  }
  if (request.method !== "POST" || !request.url || !request.url.startsWith("/v1/chat/completions")) {
    response.writeHead(404).end();
    return;
  }
  let body = "";
  request.setEncoding("utf8");
  request.on("data", (chunk) => {
    body += chunk;
    if (body.length > 200_000) {
      request.destroy();
    }
  });
  request.on("end", () => {
    void (async () => {
      let parsed = null;
      try {
        parsed = JSON.parse(body);
      } catch {
        response.writeHead(400).end();
        return;
      }
      counts.total += 1;
      const messages = Array.isArray(parsed?.messages) ? parsed.messages : [];
      const text = responseText(messages);
      writeCapture(parsed);
      response.writeHead(200, {
        "content-type": "text/event-stream",
        "cache-control": "no-store",
        connection: "keep-alive",
      });
      response.write(textFrame(text.slice(0, 64)));
      await sleep(5);
      response.write(textFrame(text.slice(64)));
      response.write(data({ choices: [{ delta: {}, finish_reason: "stop" }] }));
      response.write(
        data({
          choices: [],
          usage: { prompt_tokens: 20, completion_tokens: 10, total_tokens: 30 },
        }),
      );
      response.end("data: [DONE]\n\n");
    })().catch(() => response.destroy());
  });
  request.on("error", () => response.destroy());
});

server.listen(port, "127.0.0.1", () => {
  console.log(`SW-0075 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
