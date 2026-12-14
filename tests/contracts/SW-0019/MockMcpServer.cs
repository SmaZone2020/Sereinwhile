using System.Text;
using System.Text.Json;

namespace SW0019.TaskChecks;

/// <summary>
/// Deterministic MCP server used by the stdio transport checks. It implements
/// only the methods the fixture needs and never touches the network or disk.
/// </summary>
internal static class MockMcpServer
{
    private static readonly UTF8Encoding Utf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static async Task RunAsync(string[] args)
    {
        string mode = args
            .FirstOrDefault(argument => argument.StartsWith("--mode=", StringComparison.Ordinal))?
            .Split('=', 2)[1] ?? "happy";

        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        using var reader = new StreamReader(input, Utf8);
        using var writer = new StreamWriter(output, Utf8) { AutoFlush = true };

        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (!root.TryGetProperty("method", out JsonElement methodElement)
                    || methodElement.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("id", out JsonElement id)
                    || id.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                string method = methodElement.GetString() ?? "";
                switch (method)
                {
                    case "initialize":
                        if (string.Equals(mode, "malformed", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync("this is not a JSON-RPC response").ConfigureAwait(false);
                            break;
                        }

                        if (string.Equals(mode, "crash", StringComparison.Ordinal))
                        {
                            return;
                        }

                        string protocol = string.Equals(mode, "bad-protocol", StringComparison.Ordinal)
                            ? "1999-01-01"
                            : "2024-11-05";
                        await WriteResultAsync(
                            writer,
                            id,
                            new
                            {
                                protocolVersion = protocol,
                                capabilities = new { tools = new { } },
                                serverInfo = new { name = "mock-mcp", version = "1.0.0" },
                            }).ConfigureAwait(false);
                        break;

                    case "tools/list":
                        if (string.Equals(mode, "hang", StringComparison.Ordinal))
                        {
                            await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                            return;
                        }

                        await WriteToolsAsync(writer, id, root).ConfigureAwait(false);
                        break;

                    case "tools/call":
                        await WriteCallAsync(writer, id, root).ConfigureAwait(false);
                        break;

                    default:
                        await WriteErrorAsync(writer, id, -32601, "method not found").ConfigureAwait(false);
                        break;
                }
            }
        }
    }

    private static async Task WriteToolsAsync(StreamWriter writer, JsonElement id, JsonElement root)
    {
        string? cursor = null;
        if (root.TryGetProperty("params", out JsonElement parameters)
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("cursor", out JsonElement cursorElement)
            && cursorElement.ValueKind == JsonValueKind.String)
        {
            cursor = cursorElement.GetString();
        }

        if (string.IsNullOrEmpty(cursor))
        {
            await WriteResultAsync(
                writer,
                id,
                new
                {
                    tools = new object[]
                    {
                        new
                        {
                            name = "echo",
                            description = "Echo text",
                            inputSchema = new { type = "object", properties = new { text = new { type = "string" } } },
                        },
                        new
                        {
                            name = "env",
                            description = "Report selected environment values",
                            inputSchema = new { type = "object" },
                        },
                    },
                    nextCursor = "page-2",
                }).ConfigureAwait(false);
            return;
        }

        if (string.Equals(cursor, "page-2", StringComparison.Ordinal))
        {
            await WriteResultAsync(
                writer,
                id,
                new
                {
                    tools = new object[]
                    {
                        new { name = "fail", description = "Return a JSON-RPC error", inputSchema = new { type = "object" } },
                        new { name = "isError", description = "Return a tool error result", inputSchema = new { type = "object" } },
                        new { name = "oversized", description = "Return an oversized result", inputSchema = new { type = "object" } },
                        new { name = "bad-result", description = "Return a malformed result", inputSchema = new { type = "object" } },
                    },
                }).ConfigureAwait(false);
            return;
        }

        await WriteErrorAsync(writer, id, -32602, "unknown cursor").ConfigureAwait(false);
    }

    private static async Task WriteCallAsync(StreamWriter writer, JsonElement id, JsonElement root)
    {
        if (!root.TryGetProperty("params", out JsonElement parameters)
            || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("name", out JsonElement nameElement)
            || nameElement.ValueKind != JsonValueKind.String)
        {
            await WriteErrorAsync(writer, id, -32602, "missing tool name").ConfigureAwait(false);
            return;
        }

        string name = nameElement.GetString() ?? "";
        JsonElement arguments = default;
        if (parameters.TryGetProperty("arguments", out JsonElement argumentsElement)
            && argumentsElement.ValueKind == JsonValueKind.Object)
        {
            arguments = argumentsElement;
        }

        switch (name)
        {
            case "echo":
                string text = "";
                if (arguments.ValueKind == JsonValueKind.Object
                    && arguments.TryGetProperty("text", out JsonElement textElement)
                    && textElement.ValueKind == JsonValueKind.String)
                {
                    text = textElement.GetString() ?? "";
                }

                await WriteResultAsync(writer, id, new { content = new[] { new { type = "text", text } } })
                    .ConfigureAwait(false);
                break;

            case "env":
                string allowed = Environment.GetEnvironmentVariable("MCP_ALLOWED") ?? "<missing>";
                string secret = Environment.GetEnvironmentVariable("MCP_PARENT_SECRET") ?? "<missing>";
                await WriteResultAsync(
                    writer,
                    id,
                    new { content = new[] { new { type = "text", text = $"allowed={allowed};secret={secret}" } } })
                    .ConfigureAwait(false);
                break;

            case "fail":
                await WriteErrorAsync(writer, id, -32000, "mock failure").ConfigureAwait(false);
                break;

            case "isError":
                await WriteResultAsync(
                    writer,
                    id,
                    new
                    {
                        content = new[] { new { type = "text", text = "tool reported failure" } },
                        isError = true,
                    }).ConfigureAwait(false);
                break;

            case "oversized":
                await WriteResultAsync(
                    writer,
                    id,
                    new
                    {
                        content = new[] { new { type = "text", text = new string('x', 200_000) } },
                    }).ConfigureAwait(false);
                break;

            case "bad-result":
                await WriteResultAsync(writer, id, new { content = "not-an-array" }).ConfigureAwait(false);
                break;

            default:
                await WriteErrorAsync(writer, id, -32602, "unknown tool").ConfigureAwait(false);
                break;
        }
    }

    private static Task WriteResultAsync(StreamWriter writer, JsonElement id, object result) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.Clone(),
            ["result"] = result,
        }));

    private static Task WriteErrorAsync(StreamWriter writer, JsonElement id, int code, string message) =>
        writer.WriteLineAsync(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.Clone(),
            ["error"] = new { code, message },
        }));
}
