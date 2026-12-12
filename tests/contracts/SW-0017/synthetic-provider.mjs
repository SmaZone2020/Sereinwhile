// SW-0017 deterministic synthetic OpenAI-compatible provider.
// Loopback only. The last user message selects a scenario. No external service,
// no credential verification and no prompt logging.

import { createServer } from "node:http";

const port = Number(process.env.SW0017_PROVIDER_PORT ?? "0");
if (!Number.isInteger(port) || port <= 0) {
  console.error("SW-0017 provider: SW0017_PROVIDER_PORT is required.");
  process.exit(1);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function lastUserText(body) {
  try {
    const parsed = JSON.parse(body);
    if (!Array.isArray(parsed.messages)) return "";
    let text = "";
    for (const message of parsed.messages) {
      if (
        message &&
        message.role === "user" &&
        typeof message.content === "string"
      ) {
        text = message.content;
      }
    }
    return text;
  } catch {
    return "";
  }
}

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

async function sendStream(response, scenario) {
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
    response.write(sourceFrame());
    response.write(finishFrame("stop"));
    response.write(usageFrame(10, 20));
    response.end("data: [DONE]\n\n");
    return;
  }

  if (scenario.includes("LONG")) {
    const text =
      "Synthetic long response with a long URL " +
      "https://example.invalid/runtime/synthetic-long-response?token=" +
      "abcdefghijklmnopqrstuvwxyz0123456789 and an unbroken token " +
      "abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz0123456789.";
    response.write(textFrame(text));
    response.write(sourceFrame());
    response.write(finishFrame("stop"));
    response.write(usageFrame(10, 20));
    response.end("data: [DONE]\n\n");
    return;
  }

  if (scenario.includes("EMPTY")) {
    response.write(finishFrame("stop"));
    response.write(usageFrame(10, 20));
    response.end("data: [DONE]\n\n");
    return;
  }

  if (scenario.includes("MALFORMED")) {
    response.write("data: {not-json\n\n");
    response.end("data: [DONE]\n\n");
    return;
  }

  response.write(textFrame("Synthetic "));
  response.write(textFrame("answer."));
  response.write(sourceFrame());
  response.write(finishFrame("stop"));
  response.write(usageFrame(10, 20));
  response.end("data: [DONE]\n\n");
}

const server = createServer((request, response) => {
  if (request.method !== "POST") {
    response.writeHead(404).end();
    return;
  }
  if (!request.url || !request.url.startsWith("/v1/chat/completions")) {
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
    const scenario = lastUserText(body);
    void sendStream(response, scenario).catch(() => {
      response.destroy();
    });
  });
  request.on("error", () => {
    response.destroy();
  });
});

server.listen(port, "127.0.0.1", () => {
  console.log(`SW-0017 synthetic provider listening on 127.0.0.1:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
