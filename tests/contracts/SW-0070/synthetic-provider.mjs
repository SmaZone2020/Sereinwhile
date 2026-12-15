// SW-0070 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Never logs prompts, credentials or request bodies. The mode
// file chooses a strict valid proposal JSON or a malformed proposal containing a
// private-reasoning sentinel that must never reach Host logs or audit.
import { createServer } from "node:http";
import { readFileSync, writeFileSync } from "node:fs";

const port = Number(process.env.SW0070_PROVIDER_PORT ?? "0");
const capturePath = process.env.SW0070_PROVIDER_CAPTURE ?? "";
const modePath = process.env.SW0070_PROVIDER_MODE ?? "";
if (!Number.isInteger(port) || port <= 0 || !capturePath || !modePath) {
  console.error("SW-0070 provider: port, capture and mode paths are required.");
  process.exit(1);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const textFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });

const validProposal = JSON.stringify({
  proposals: [
    {
      action: "Learn",
      scope: "memory",
      expectedOutcome: "SYNTHETIC_VALID_OUTCOME_SENTINEL",
      evidenceRefs: ["synthetic-reflection"],
      estimatedCost: 0.5,
      residualRisk: 0.1,
      semanticScores: {
        curiosity: 0.2,
        learning: 0.9,
        relevance: 0.8,
        goalProgress: 0.3,
        novelty: 0.5,
        uncertainty: 0.2,
        maintenance: 0.4,
      },
    },
    {
      action: "Rest",
      scope: "rest",
      expectedOutcome: "No action.",
      evidenceRefs: [],
      estimatedCost: 0,
      residualRisk: 0,
      semanticScores: {
        curiosity: 0,
        learning: 0,
        relevance: 0,
        goalProgress: 0,
        novelty: 0,
        uncertainty: 0,
        maintenance: 0,
      },
    },
  ],
});

const malformedProposal = JSON.stringify({
  proposals: [
    {
      action: "Learn",
      scope: "memory",
      expectedOutcome: "PRIVATE_REASONING_SENTINEL",
      evidenceRefs: ["synthetic-reflection"],
      estimatedCost: 0.5,
      residualRisk: 0.1,
      semanticScores: {
        curiosity: 0.2,
        learning: 0.9,
        relevance: 0.8,
        goalProgress: 0.3,
        novelty: 0.5,
        uncertainty: 0.2,
        maintenance: 0.4,
      },
      reasoning: "PRIVATE_REASONING_SENTINEL",
    },
  ],
});

let requestCount = 0;

function readMode() {
  try {
    const value = readFileSync(modePath, "utf8").trim();
    if (value === "malformed") {
      return "malformed";
    }
  } catch {
    // Default to valid only when the fixture mode file is absent.
  }
  return "valid";
}

function writeCapture(body) {
  const messages = Array.isArray(body?.messages) ? body.messages : [];
  const requestChars = messages.reduce(
    (total, message) =>
      total + (typeof message?.content === "string" ? message.content.length : 0),
    0,
  );
  writeFileSync(
    capturePath,
    JSON.stringify({
      count: requestCount,
      maxOutputTokens: body?.max_tokens ?? null,
      messageCount: messages.length,
      requestChars,
    }),
    "utf8",
  );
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
      requestCount += 1;
      writeCapture(parsed);
      const text = readMode() === "malformed" ? malformedProposal : validProposal;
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
  console.log(`SW-0070 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
