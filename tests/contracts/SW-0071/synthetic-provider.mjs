// SW-0071 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Never logs or stores prompt contents; capture contains only
// bounded counts/lengths and two configured sentinel-presence booleans.
import { createServer } from "node:http";
import { readFileSync, writeFileSync } from "node:fs";

const port = Number(process.env.SW0071_PROVIDER_PORT ?? "0");
const capturePath = process.env.SW0071_PROVIDER_CAPTURE ?? "";
const sentinelPath = process.env.SW0071_PROVIDER_SENTINELS ?? "";
if (!Number.isInteger(port) || port <= 0 || !capturePath || !sentinelPath) {
  console.error("SW-0071 provider: port, capture and sentinel paths are required.");
  process.exit(1);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const textFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });

const CHAT_REPLY = "SW0071_CHAT_REPLY_SENTINEL";
let counts = { total: 0, chat: 0 };

function readSentinels() {
  try {
    const lines = readFileSync(sentinelPath, "utf8")
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter((line) => line.length > 0 && line.length <= 128);
    return [lines[0] ?? "", lines[1] ?? ""];
  } catch {
    return ["", ""];
  }
}

function writeCapture(body) {
  const messages = Array.isArray(body?.messages) ? body.messages : [];
  const system = messages
    .filter((message) => message?.role === "system")
    .map((message) => (typeof message?.content === "string" ? message.content : ""))
    .join("\n");
  const [first, second] = readSentinels();
  const requestChars = messages.reduce(
    (total, message) =>
      total + (typeof message?.content === "string" ? message.content.length : 0),
    0,
  );
  writeFileSync(
    capturePath,
    JSON.stringify({
      ...counts,
      lastMaxOutputTokens: body?.max_tokens ?? null,
      lastMessageCount: messages.length,
      lastRequestChars: requestChars,
      lastSystemLength: system.length,
      systemHasSentinel1: first.length > 0 && system.includes(first),
      systemHasSentinel2: second.length > 0 && system.includes(second),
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
    if (body.length > 300_000) {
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
      counts.chat += 1;
      writeCapture(parsed);
      response.writeHead(200, {
        "content-type": "text/event-stream",
        "cache-control": "no-store",
        connection: "keep-alive",
      });
      response.write(textFrame(CHAT_REPLY.slice(0, 40)));
      await sleep(5);
      response.write(textFrame(CHAT_REPLY.slice(40)));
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
  console.log(`SW-0071 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
