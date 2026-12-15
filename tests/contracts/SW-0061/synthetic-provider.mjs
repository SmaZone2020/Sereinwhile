// SW-0061 deterministic synthetic OpenAI-compatible provider.
// Loopback only. Captures bounded reasoning/image request facts into a test
// temp file for contract assertions; never logs credentials or prompt bodies.
import { writeFileSync } from "node:fs";
import { createServer } from "node:http";

const port = Number(process.env.SW0061_PROVIDER_PORT ?? "0");
const capturePath = process.env.SW0061_PROVIDER_CAPTURE ?? "";
if (!Number.isInteger(port) || port <= 0 || !capturePath) {
  console.error("SW-0061 provider: SW0061_PROVIDER_PORT and SW0061_PROVIDER_CAPTURE are required.");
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

let requests = [];

function describeRequest(body) {
  let lastText = "";
  const imageUrls = [];
  let roles = 0;
  try {
    const parsed = JSON.parse(body);
    if (Array.isArray(parsed.messages)) {
      roles = parsed.messages.length;
      for (const message of parsed.messages) {
        if (!message || typeof message !== "object") continue;
        if (typeof message.content === "string") {
          if (message.role === "user") lastText = message.content;
          continue;
        }
        if (!Array.isArray(message.content)) continue;
        let text = "";
        for (const part of message.content) {
          if (!part || typeof part !== "object") continue;
          if (part.type === "text" && typeof part.text === "string") {
            text += part.text;
          }
          if (
            part.type === "image_url"
            && typeof part.image_url?.url === "string"
            && part.image_url.url.startsWith("data:image/")
          ) {
            imageUrls.push(part.image_url.url);
          }
        }
        if (message.role === "user") lastText = text;
      }
    }
    return {
      model: typeof parsed.model === "string" ? parsed.model : null,
      reasoningEffort: typeof parsed.reasoning_effort === "string" ? parsed.reasoning_effort : null,
      maxTokens: typeof parsed.max_tokens === "number" ? parsed.max_tokens : null,
      roleCount: roles,
      lastUserText: lastText.slice(0, 200),
      imageUrls: imageUrls.slice(0, 4).map((url) => ({
        prefix: url.slice(0, 40),
        length: url.length,
        mediaType: url.slice(5, url.indexOf(";")),
      })),
    };
  } catch {
    return { malformed: true };
  }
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
    if (body.length > 8_000_000) {
      request.destroy();
    }
  });
  request.on("end", () => {
    void (async () => {
      requests = [...requests.slice(-39), describeRequest(body)];
      writeFileSync(capturePath, JSON.stringify({ count: requests.length, requests }), "utf8");
      const scenario = requests[requests.length - 1].lastUserText ?? "";
      response.writeHead(200, {
        "content-type": "text/event-stream",
        "cache-control": "no-store",
        connection: "keep-alive",
      });
      if (scenario.includes("SLOW")) {
        for (const chunk of ["Streaming ", "synthetic ", "answer."]) {
          response.write(textFrame(chunk));
          await sleep(350);
        }
      } else {
        response.write(textFrame("Synthetic "));
        response.write(textFrame("answer."));
      }
      response.write(sourceFrame());
      response.write(finishFrame("stop"));
      response.write(usageFrame(10, 20));
      response.end("data: [DONE]\n\n");
    })().catch(() => response.destroy());
  });
  request.on("error", () => response.destroy());
});

server.listen(port, "127.0.0.1", () => {
  console.log(`SW-0061 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
