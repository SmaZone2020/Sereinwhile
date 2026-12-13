// SW-0032 deterministic synthetic OpenAI-compatible provider.
// This service is an internal Compose dependency. It has no published host port,
// makes no outbound network request and never contacts a real model endpoint. The
// response only changes when the bounded memory context marker is present, so the
// smoke run can prove chat context injection; repeated runs stay deterministic. It
// does not log prompts or credentials.

import { timingSafeEqual } from "node:crypto";
import { createServer } from "node:http";

const host = process.env.SEREINWHILE_PROVIDER_HOST ?? "127.0.0.1";
const port = Number(process.env.SEREINWHILE_PROVIDER_PORT ?? "8080");
if (!Number.isInteger(port) || port < 1 || port > 65_535) {
  console.error("SW-0032 provider: SEREINWHILE_PROVIDER_PORT must be a valid port.");
  process.exit(1);
}

const expectedToken = process.env.SEREINWHILE_PROVIDER_TOKEN ?? "";
const maximumBodyBytes = 1_048_576;
const replyText =
  "Synthetic local reply. This deterministic response came from the Sereinwhile Compose provider.";
const memoryPrefix = "Memory context received. ";
const source = {
  title: "Synthetic runtime reference",
  url: "https://example.invalid/reference/runtime",
  content: "Synthetic citation for the local Docker smoke check.",
};

const data = (value) => `data: ${JSON.stringify(value)}\n\n`;
const deltaFrame = (text) =>
  data({ choices: [{ delta: { content: text }, finish_reason: null }] });
const sourceFrame = () =>
  data({
    choices: [
      {
        delta: {
          annotations: [
            {
              type: "url_citation",
              url_citation: source,
            },
          ],
        },
        finish_reason: null,
      },
    ],
  });
const finishFrame = () =>
  data({ choices: [{ delta: {}, finish_reason: "stop" }] });
const usageFrame = () =>
  data({
    choices: [],
    usage: {
      prompt_tokens: 12,
      completion_tokens: 8,
      total_tokens: 20,
    },
  });

function tokenMatches(request) {
  if (expectedToken.length === 0) {
    return true;
  }

  const header = request.headers.authorization;
  if (typeof header !== "string" || !header.startsWith("Bearer ")) {
    return false;
  }

  const supplied = Buffer.from(header.slice(7), "utf8");
  const expected = Buffer.from(expectedToken, "utf8");
  return (
    supplied.length === expected.length && timingSafeEqual(supplied, expected)
  );
}

function readBody(request) {
  return new Promise((resolveBody, rejectBody) => {
    let size = 0;
    const chunks = [];
    request.on("data", (chunk) => {
      size += chunk.length;
      if (size > maximumBodyBytes) {
        rejectBody(new Error("The request body is too large."));
        request.destroy();
        return;
      }
      chunks.push(chunk);
    });
    request.on("end", () => {
      resolveBody(Buffer.concat(chunks).toString("utf8"));
    });
    request.on("error", rejectBody);
  });
}

function sendStream(response, text) {
  response.writeHead(200, {
    "content-type": "text/event-stream",
    "cache-control": "no-store",
    connection: "keep-alive",
    "x-accel-buffering": "no",
  });
  response.write(deltaFrame(text.slice(0, 34)));
  response.write(deltaFrame(text.slice(34)));
  response.write(sourceFrame());
  response.write(finishFrame());
  response.write(usageFrame());
  response.end("data: [DONE]\n\n");
}

const server = createServer((request, response) => {
  const url = new URL(request.url ?? "/", "http://synthetic-provider");

  if (request.method === "GET" && url.pathname === "/health") {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(JSON.stringify({ status: "ok", provider: "synthetic" }));
    return;
  }

  if (request.method !== "POST" || url.pathname !== "/v1/chat/completions") {
    response.writeHead(404).end();
    return;
  }

  if (!tokenMatches(request)) {
    response.writeHead(401).end();
    return;
  }

  void readBody(request)
    .then((body) => {
      try {
        JSON.parse(body);
      } catch {
        response.writeHead(400).end();
        return;
      }
      const text = body.includes("Asia/Shanghai")
        && body.includes("Owner-scoped reference context")
        ? memoryPrefix + replyText
        : replyText;
      sendStream(response, text);
    })
    .catch(() => {
      if (!response.headersSent) {
        response.writeHead(400);
      }
      response.end();
    });
});

server.listen(port, host, () => {
  console.log(`SW-0032 synthetic provider listening on ${host}:${port}`);
});

for (const signal of ["SIGINT", "SIGTERM"]) {
  process.on(signal, () => {
    server.close(() => process.exit(0));
  });
}
