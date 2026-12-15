// Minimal deterministic MCP stdio server for SW-0058 tool execution checks.
// It never touches the network or disk and implements only initialize/tools.
import readline from "node:readline";

const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
rl.on("close", () => process.exit(0));
rl.on("line", (line) => {
  if (!line.trim()) return;
  let message;
  try {
    message = JSON.parse(line);
  } catch {
    return;
  }
  if (message.id === undefined || message.id === null) return;
  if (message.method === "initialize") {
    respond(message.id, {
      protocolVersion: "2024-11-05",
      capabilities: { tools: {} },
      serverInfo: { name: "sw0058-mock-mcp", version: "1.0.0" },
    });
  } else if (message.method === "tools/list") {
    respond(message.id, {
      tools: [
        {
          name: "echo",
          description: "Echo text",
          inputSchema: { type: "object", properties: { text: { type: "string" } } },
        },
        {
          name: "fail",
          description: "Report a tool-level failure",
          inputSchema: { type: "object", properties: { text: { type: "string" } } },
        },
      ],
    });
  } else if (message.method === "tools/call") {
    const name = message.params?.name;
    const args = message.params?.arguments ?? {};
    if (name === "fail") {
      respond(message.id, {
        content: [{ type: "text", text: "tool-reported-error" }],
        isError: true,
      });
    } else {
      respond(message.id, {
        content: [{ type: "text", text: String(args.text ?? "") }],
      });
    }
  } else {
    process.stdout.write(`${JSON.stringify({
      jsonrpc: "2.0",
      id: message.id,
      error: { code: -32601, message: "method not found" },
    })}\n`);
  }
});

function respond(id, result) {
  process.stdout.write(`${JSON.stringify({ jsonrpc: "2.0", id, result })}\n`);
}
