// SW-0062 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Never logs prompts, credentials or request bodies.
import { createServer } from "node:http";

const port = Number(process.env.SW0062_PROVIDER_PORT ?? "0");
if (!Number.isInteger(port) || port <= 0) {
  console.error("SW-0062 provider: SW0062_PROVIDER_PORT is required.");
  process.exit(1);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const textFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });
const sourceFrame = () =>
  data({
    choices: [
      {
        delta: {
          annotations: [
            {
              type: "url_citation",
              url_citation: {
                title: "Synthetic runtime reference",
                url: "https://example.invalid/reference/runtime",
                content: "Synthetic reference for the local browser fixture.",
              },
            },
          ],
        },
        finish_reason: null,
      },
    ],
  });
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

  let size = 0;
  request.on("data", (chunk) => {
    size += chunk.length;
    if (size > 8_000_000) {
      request.destroy();
    }
  });
  request.on("end", () => {
    void (async () => {
      response.writeHead(200, {
        "content-type": "text/event-stream",
        "cache-control": "no-store",
        connection: "keep-alive",
      });
      response.write(textFrame("Synthetic "));
      await sleep(20);
      response.write(textFrame("answer."));
      response.write(sourceFrame());
      response.write(finishFrame("stop"));
      response.write(usageFrame(10, 20));
      response.end("data: [DONE]\n\n");
    })().catch(() => response.destroy());
  });
  request.on("error", () => response.destroy());
});

server.listen(port, "127.0.0.1", () => {
  console.log(`SW-0062 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
