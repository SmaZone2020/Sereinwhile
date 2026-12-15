// SW-0058 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Captures the bounded request body into a test temp file so the
// Host contract test can assert image/reasoning serialization without network.
import { writeFileSync } from "node:fs";
import { createServer } from "node:http";

const port = Number(process.env.SW0058_PROVIDER_PORT ?? "0");
const capturePath = process.env.SW0058_PROVIDER_CAPTURE ?? "";
if (!Number.isInteger(port) || port <= 0 || !capturePath) {
  console.error("SW-0058 provider: SW0058_PROVIDER_PORT and SW0058_PROVIDER_CAPTURE are required.");
  process.exit(1);
}

let requestCount = 0;
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const textFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });
const finishFrame = (reason) =>
  data({ choices: [{ delta: {}, finish_reason: reason }] });
const usageFrame = (input, output) =>
  data({
    choices: [],
    usage: {
      prompt_tokens: input,
      completion_tokens: output,
      total_tokens: input + output,
    },
  });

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
    if (body.length > 2_000_000) {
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
      writeFileSync(capturePath, JSON.stringify({ count: requestCount, body: parsed }), "utf8");

      response.writeHead(200, {
        "content-type": "text/event-stream",
        "cache-control": "no-store",
        connection: "keep-alive",
      });
      response.write(textFrame("Synthetic "));
      await sleep(5);
      response.write(textFrame("vision answer."));
      response.write(finishFrame("stop"));
      response.write(usageFrame(10, 5));
      response.end("data: [DONE]\n\n");
    })().catch(() => response.destroy());
  });
  request.on("error", () => response.destroy());
});

server.listen(port, "127.0.0.1", () => {
  console.log(`SW-0058 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
