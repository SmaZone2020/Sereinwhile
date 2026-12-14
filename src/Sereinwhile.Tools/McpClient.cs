using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sereinwhile.Tools;

/// <summary>
/// Bounded MCP 2024-11-05 client. It performs the initialize handshake, lists at
/// most <see cref="McpServerOptions.MaxTools"/> tools over a bounded number of
/// pages, and calls only tools named in <see cref="McpServerOptions.AllowedTools"/>.
/// Authorization and approval remain outside this class; it executes no local
/// tool and never logs server output.
/// </summary>
public sealed partial class McpClient : IAsyncDisposable
{
    private const string SupportedProtocolVersion = "2024-11-05";
    private const int MaxInterleavedMessages = 64;
    private const int MaxDescriptionLength = 2_048;
    private const int MaxContentItems = 64;
    private const int MaxContentTextLength = 65_536;
    private const int MaxDetailLength = 512;

    private readonly IMcpTransport _transport;
    private readonly McpServerOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, McpTool> _tools = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allowedTools;
    private long _nextId;
    private bool _initialized;
    private bool _faulted;
    private bool _disposed;

    private McpClient(IMcpTransport transport, McpServerOptions options)
    {
        _transport = transport;
        _options = options;
        _allowedTools = new HashSet<string>(options.AllowedTools, StringComparer.Ordinal);
    }

    public static async ValueTask<McpResult<McpClient>> ConnectAsync(
        McpServerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        McpError validation = ValidateOptions(options, out string? detail);
        if (validation != McpError.None)
        {
            return new McpResult<McpClient>(validation, null, detail);
        }

        IMcpTransport transport;
        try
        {
            transport = McpStdioTransport.Start(options);
        }
        catch (McpTransportException exception)
        {
            return new McpResult<McpClient>(exception.Error, null, exception.Message);
        }

        var client = new McpClient(transport, options);
        McpResult<McpServerInfo> initialized = await client.InitializeAsync(cancellationToken)
            .ConfigureAwait(false);
        if (initialized.Error != McpError.None || initialized.Value is null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            return new McpResult<McpClient>(initialized.Error, null, initialized.Detail);
        }

        return new McpResult<McpClient>(McpError.None, client, null);
    }

    public async ValueTask<McpResult<IReadOnlyList<McpTool>>> ListToolsAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
        {
            return new McpResult<IReadOnlyList<McpTool>>(McpError.NotInitialized, null, null);
        }

        var tools = new List<McpTool>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;

        for (int page = 0; page < _options.MaxPages; page++)
        {
            JsonElement parameters = cursor is null
                ? JsonObject(writer => { })
                : JsonObject(writer =>
                {
                    writer.WriteString("cursor", cursor);
                });

            RpcOutcome outcome = await RequestAsync("tools/list", parameters, cancellationToken)
                .ConfigureAwait(false);
            if (outcome.Error != McpError.None)
            {
                return new McpResult<IReadOnlyList<McpTool>>(outcome.Error, null, outcome.Detail);
            }

            if (!outcome.Result.TryGetProperty("tools", out JsonElement array)
                || array.ValueKind != JsonValueKind.Array)
            {
                return Protocol<IReadOnlyList<McpTool>>("the tools/list result has no tools array");
            }

            foreach (JsonElement item in array.EnumerateArray())
            {
                if (tools.Count >= _options.MaxTools)
                {
                    return new McpResult<IReadOnlyList<McpTool>>(
                        McpError.TooLarge,
                        null,
                        "the tool list exceeds the limit");
                }

                McpError toolError = ReadTool(
                    item,
                    tools,
                    seen,
                    _allowedTools,
                    _options.MaxSchemaBytes,
                    out string? toolDetail);
                if (toolError != McpError.None)
                {
                    return new McpResult<IReadOnlyList<McpTool>>(toolError, null, toolDetail);
                }
            }

            if (!outcome.Result.TryGetProperty("nextCursor", out JsonElement next)
                || next.ValueKind == JsonValueKind.Null)
            {
                _tools.Clear();
                foreach (McpTool tool in tools)
                {
                    _tools[tool.Name] = tool;
                }

                return new McpResult<IReadOnlyList<McpTool>>(McpError.None, tools, null);
            }

            if (next.ValueKind != JsonValueKind.String)
            {
                return Protocol<IReadOnlyList<McpTool>>("the tools/list nextCursor is not a string");
            }

            string? nextCursor = next.GetString();
            if (string.IsNullOrWhiteSpace(nextCursor) || nextCursor.Length > 256)
            {
                return Protocol<IReadOnlyList<McpTool>>("the tools/list nextCursor is invalid");
            }

            if (string.Equals(nextCursor, cursor, StringComparison.Ordinal))
            {
                return Protocol<IReadOnlyList<McpTool>>("the tools/list cursor did not advance");
            }

            cursor = nextCursor;
        }

        return Protocol<IReadOnlyList<McpTool>>("the tools/list page limit was reached");
    }

    public async ValueTask<McpResult<McpCallOutcome>> CallToolAsync(
        string name,
        JsonElement arguments,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
        {
            return new McpResult<McpCallOutcome>(McpError.NotInitialized, null, null);
        }

        if (string.IsNullOrWhiteSpace(name) || !ToolName().IsMatch(name))
        {
            return new McpResult<McpCallOutcome>(McpError.InvalidRequest, null, "invalid tool name");
        }

        if (!_allowedTools.Contains(name) || !_tools.ContainsKey(name))
        {
            return new McpResult<McpCallOutcome>(
                McpError.ToolNotListed,
                null,
                "the tool is not in the reviewed and listed set");
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return new McpResult<McpCallOutcome>(McpError.InvalidRequest, null, "tool arguments must be an object");
        }

        int argumentBytes = JsonSerializer.SerializeToUtf8Bytes(arguments).Length;
        if (argumentBytes > _options.MaxArgumentsBytes)
        {
            return new McpResult<McpCallOutcome>(McpError.TooLarge, null, "tool arguments exceed the limit");
        }

        JsonElement parameters = JsonObject(writer =>
        {
            writer.WriteString("name", name);
            writer.WritePropertyName("arguments");
            arguments.WriteTo(writer);
        });

        RpcOutcome outcome = await RequestAsync("tools/call", parameters, cancellationToken)
            .ConfigureAwait(false);
        if (outcome.Error != McpError.None)
        {
            return new McpResult<McpCallOutcome>(outcome.Error, null, outcome.Detail);
        }

        if (!outcome.Result.TryGetProperty("content", out JsonElement content)
            || content.ValueKind != JsonValueKind.Array)
        {
            return Protocol("the tools/call result has no content array");
        }

        var items = new List<McpCallContent>();
        int totalText = 0;
        foreach (JsonElement item in content.EnumerateArray())
        {
            if (items.Count >= MaxContentItems)
            {
                return new McpResult<McpCallOutcome>(McpError.TooLarge, null, "tool content exceeds the item limit");
            }

            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("type", out JsonElement type)
                || type.ValueKind != JsonValueKind.String)
            {
                return Protocol("a tools/call content item is invalid");
            }

            string? typeName = type.GetString();
            if (string.IsNullOrWhiteSpace(typeName) || typeName.Length > 32)
            {
                return Protocol("a tools/call content type is invalid");
            }

            string? text = null;
            if (item.TryGetProperty("text", out JsonElement textElement)
                && textElement.ValueKind == JsonValueKind.String)
            {
                text = textElement.GetString();
                if (text is not null && text.Length > MaxContentTextLength)
                {
                    return new McpResult<McpCallOutcome>(McpError.TooLarge, null, "tool text exceeds the limit");
                }

                totalText += text?.Length ?? 0;
                if (totalText > MaxContentTextLength)
                {
                    return new McpResult<McpCallOutcome>(McpError.TooLarge, null, "tool text exceeds the total limit");
                }
            }

            items.Add(new McpCallContent(typeName, text));
        }

        bool isError = false;
        if (outcome.Result.TryGetProperty("isError", out JsonElement errorFlag))
        {
            if (errorFlag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return Protocol("the tools/call isError flag is invalid");
            }

            isError = errorFlag.GetBoolean();
        }

        return new McpResult<McpCallOutcome>(McpError.None, new McpCallOutcome(items, isError), null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _transport.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async ValueTask<McpResult<McpServerInfo>> InitializeAsync(CancellationToken cancellationToken)
    {
        JsonElement parameters = JsonObject(writer =>
        {
            writer.WriteString("protocolVersion", SupportedProtocolVersion);
            writer.WritePropertyName("capabilities");
            writer.WriteStartObject();
            writer.WriteEndObject();
            writer.WritePropertyName("clientInfo");
            writer.WriteStartObject();
            writer.WriteString("name", "Sereinwhile");
            writer.WriteString("version", "0.1.0");
            writer.WriteEndObject();
        });

        RpcOutcome outcome = await RequestAsync("initialize", parameters, cancellationToken)
            .ConfigureAwait(false);
        if (outcome.Error != McpError.None)
        {
            return new McpResult<McpServerInfo>(outcome.Error, null, outcome.Detail);
        }

        if (!outcome.Result.TryGetProperty("protocolVersion", out JsonElement version)
            || version.ValueKind != JsonValueKind.String)
        {
            return Protocol<McpServerInfo>("the initialize result has no protocol version");
        }

        string? negotiated = version.GetString();
        if (!string.Equals(negotiated, SupportedProtocolVersion, StringComparison.Ordinal))
        {
            return new McpResult<McpServerInfo>(
                McpError.Protocol,
                null,
                "the MCP server protocol version is not supported");
        }

        string name = "";
        string serverVersion = "";
        if (outcome.Result.TryGetProperty("serverInfo", out JsonElement serverInfo)
            && serverInfo.ValueKind == JsonValueKind.Object)
        {
            if (serverInfo.TryGetProperty("name", out JsonElement serverName)
                && serverName.ValueKind == JsonValueKind.String)
            {
                name = serverName.GetString() ?? "";
            }

            if (serverInfo.TryGetProperty("version", out JsonElement versionValue)
                && versionValue.ValueKind == JsonValueKind.String)
            {
                serverVersion = versionValue.GetString() ?? "";
            }
        }

        McpError notification = await NotifyAsync("notifications/initialized", null, cancellationToken)
            .ConfigureAwait(false);
        if (notification != McpError.None)
        {
            return new McpResult<McpServerInfo>(notification, null, "the initialized notification failed");
        }

        _initialized = true;
        return new McpResult<McpServerInfo>(
            McpError.None,
            new McpServerInfo(SupportedProtocolVersion, name, serverVersion),
            null);
    }

    private async ValueTask<McpError> NotifyAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        string message = BuildMessage(id: null, method, parameters);
        try
        {
            await _transport.SendAsync(message, cancellationToken).ConfigureAwait(false);
            return McpError.None;
        }
        catch (McpTransportException exception)
        {
            _faulted = true;
            return exception.Error;
        }
    }

    private async ValueTask<RpcOutcome> RequestAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        if (_faulted)
        {
            return new RpcOutcome(McpError.Transport, default, "the MCP client is faulted");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_faulted)
            {
                return new RpcOutcome(McpError.Transport, default, "the MCP client is faulted");
            }

            long id = Interlocked.Increment(ref _nextId);
            string message = BuildMessage(id, method, parameters);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.EffectiveTimeout);

            try
            {
                await _transport.SendAsync(message, timeout.Token).ConfigureAwait(false);
                for (int index = 0; index < MaxInterleavedMessages; index++)
                {
                    string? line = await _transport.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        _faulted = true;
                        return new RpcOutcome(McpError.ProcessFailed, default, "the MCP process exited");
                    }

                    RpcOutcome outcome = await ParseMessageAsync(line, id, timeout.Token)
                        .ConfigureAwait(false);
                    if (outcome.Error != McpError.None || outcome.Result.ValueKind != JsonValueKind.Undefined)
                    {
                        return outcome;
                    }
                }

                _faulted = true;
                return new RpcOutcome(McpError.Protocol, default, "too many interleaved MCP messages");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _faulted = true;
                return new RpcOutcome(McpError.Timeout, default, "the MCP request timed out");
            }
            catch (McpTransportException exception)
            {
                _faulted = true;
                return new RpcOutcome(exception.Error, default, exception.Message);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<RpcOutcome> ParseMessageAsync(
        string line,
        long expectedId,
        CancellationToken cancellationToken)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            _faulted = true;
            return new RpcOutcome(McpError.Protocol, default, "the MCP message is not valid JSON");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                _faulted = true;
                return new RpcOutcome(McpError.Protocol, default, "the MCP message is not an object");
            }

            if (!root.TryGetProperty("jsonrpc", out JsonElement version)
                || version.ValueKind != JsonValueKind.String
                || !string.Equals(version.GetString(), "2.0", StringComparison.Ordinal))
            {
                _faulted = true;
                return new RpcOutcome(McpError.Protocol, default, "the MCP message has no JSON-RPC 2.0 marker");
            }

            bool hasMethod = root.TryGetProperty("method", out JsonElement method);
            bool hasId = root.TryGetProperty("id", out JsonElement id);
            if (!hasId)
            {
                return new RpcOutcome(McpError.None, default, null);
            }

            if (hasMethod)
            {
                if (method.ValueKind != JsonValueKind.String)
                {
                    _faulted = true;
                    return new RpcOutcome(McpError.Protocol, default, "the MCP request method is invalid");
                }

                JsonElement error = JsonObject(writer =>
                {
                    writer.WriteString("jsonrpc", "2.0");
                    writer.WritePropertyName("id");
                    id.WriteTo(writer);
                    writer.WritePropertyName("error");
                    writer.WriteStartObject();
                    writer.WriteNumber("code", -32601);
                    writer.WriteString("message", "method not found");
                    writer.WriteEndObject();
                });
                await _transport.SendAsync(error.GetRawText(), cancellationToken).ConfigureAwait(false);
                return new RpcOutcome(McpError.None, default, null);
            }

            if (id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt64(out long actualId)
                || actualId != expectedId)
            {
                _faulted = true;
                return new RpcOutcome(McpError.Protocol, default, "the MCP response id does not match");
            }

            if (root.TryGetProperty("error", out JsonElement errorElement))
            {
                if (errorElement.ValueKind != JsonValueKind.Object
                    || !errorElement.TryGetProperty("code", out JsonElement code)
                    || code.ValueKind != JsonValueKind.Number
                    || !code.TryGetInt32(out int codeValue))
                {
                    _faulted = true;
                    return new RpcOutcome(McpError.Protocol, default, "the MCP error object is invalid");
                }

                string message = "server error";
                if (errorElement.TryGetProperty("message", out JsonElement errorMessage)
                    && errorMessage.ValueKind == JsonValueKind.String)
                {
                    string? text = errorMessage.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        message = Limit(text, MaxDetailLength);
                    }
                }

                return new RpcOutcome(
                    McpError.ServerError,
                    default,
                    $"{codeValue.ToString(CultureInfo.InvariantCulture)}: {message}");
            }

            if (!root.TryGetProperty("result", out JsonElement result))
            {
                _faulted = true;
                return new RpcOutcome(McpError.Protocol, default, "the MCP response has no result");
            }

            return new RpcOutcome(McpError.None, result.Clone(), null);
        }
    }

    private static McpError ReadTool(
        JsonElement item,
        List<McpTool> tools,
        HashSet<string> seen,
        HashSet<string> allowedTools,
        int maxSchemaBytes,
        out string? detail)
    {
        detail = null;
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("name", out JsonElement nameElement)
            || nameElement.ValueKind != JsonValueKind.String)
        {
            detail = "a tool entry has no name";
            return McpError.Protocol;
        }

        string? name = nameElement.GetString();
        if (string.IsNullOrWhiteSpace(name) || !ToolName().IsMatch(name))
        {
            detail = "a tool name is invalid";
            return McpError.Protocol;
        }

        if (!allowedTools.Contains(name))
        {
            return McpError.None;
        }

        if (!seen.Add(name))
        {
            detail = "a tool name is duplicated";
            return McpError.Protocol;
        }

        string description = "";
        if (item.TryGetProperty("description", out JsonElement descriptionElement)
            && descriptionElement.ValueKind == JsonValueKind.String)
        {
            description = descriptionElement.GetString() ?? "";
            if (description.Length > MaxDescriptionLength)
            {
                detail = "a tool description exceeds the limit";
                return McpError.TooLarge;
            }
        }

        string schema = "{}";
        if (item.TryGetProperty("inputSchema", out JsonElement schemaElement))
        {
            if (schemaElement.ValueKind != JsonValueKind.Object)
            {
                detail = "a tool input schema is not an object";
                return McpError.Protocol;
            }

            schema = schemaElement.GetRawText();
            if (schema.Length > maxSchemaBytes)
            {
                detail = "a tool input schema exceeds the limit";
                return McpError.TooLarge;
            }
        }

        tools.Add(new McpTool(name, description, schema));
        return McpError.None;
    }

    private static McpError ValidateOptions(McpServerOptions options, out string? detail)
    {
        detail = null;
        if (string.IsNullOrWhiteSpace(options.Command)
            || options.Command.Length > 1_024
            || options.Command.Contains('\r')
            || options.Command.Contains('\n'))
        {
            detail = "invalid command";
            return McpError.InvalidRequest;
        }

        if (options.AllowedTools is null
            || options.AllowedTools.Count is < 1 or > 64)
        {
            detail = "the allowed tool list must contain 1-64 names";
            return McpError.InvalidRequest;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in options.AllowedTools)
        {
            if (string.IsNullOrWhiteSpace(name) || !ToolName().IsMatch(name) || !allowed.Add(name))
            {
                detail = "the allowed tool list contains an invalid or duplicate name";
                return McpError.InvalidRequest;
            }
        }

        if (options.Arguments is { Count: > 32 })
        {
            detail = "too many process arguments";
            return McpError.InvalidRequest;
        }

        foreach (string argument in options.Arguments ?? [])
        {
            if (argument is null || argument.Length > 1_024 || argument.Contains('\0'))
            {
                detail = "an invalid process argument was supplied";
                return McpError.InvalidRequest;
            }
        }

        if (options.WorkingDirectory is not null
            && (!Path.IsPathFullyQualified(options.WorkingDirectory)
                || !Directory.Exists(options.WorkingDirectory)))
        {
            detail = "the working directory must be an existing absolute path";
            return McpError.InvalidRequest;
        }

        if (options.EnvironmentVariables is { Count: > 32 })
        {
            detail = "too many environment variables";
            return McpError.InvalidRequest;
        }

        foreach ((string key, string value) in options.EnvironmentVariables ?? new Dictionary<string, string>())
        {
            if (!EnvironmentKey().IsMatch(key)
                || value.Length > 4_096
                || value.Contains('\0'))
            {
                detail = "an invalid environment variable was supplied";
                return McpError.InvalidRequest;
            }
        }

        if (options.MaxMessageBytes is < 1_024 or > 16_777_216
            || options.MaxTools is < 1 or > 1_024
            || options.MaxPages is < 1 or > 32
            || options.MaxSchemaBytes is < 256 or > 1_048_576
            || options.MaxArgumentsBytes is < 256 or > 1_048_576
            || options.EffectiveTimeout < TimeSpan.FromMilliseconds(100)
            || options.EffectiveTimeout > TimeSpan.FromMinutes(5))
        {
            detail = "one or more MCP limits are out of range";
            return McpError.InvalidRequest;
        }

        return McpError.None;
    }

    private static McpResult<T> Protocol<T>(string detail) where T : class =>
        new(McpError.Protocol, null, detail);

    private McpResult<McpCallOutcome> Protocol(string detail) =>
        new(McpError.Protocol, null, detail);

    private static string BuildMessage(long? id, string method, JsonElement? parameters)
    {
        JsonElement message = JsonObject(writer =>
        {
            writer.WriteString("jsonrpc", "2.0");
            if (id is not null)
            {
                writer.WriteNumber("id", id.Value);
            }

            writer.WriteString("method", method);
            if (parameters is not null)
            {
                writer.WritePropertyName("params");
                parameters.Value.WriteTo(writer);
            }
        });
        return message.GetRawText();
    }

    private static JsonElement JsonObject(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        using JsonDocument document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private static string Limit(string value, int length) =>
        value.Length <= length ? value : value[..length];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex ToolName();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentKey();

    private sealed record RpcOutcome(McpError Error, JsonElement Result, string? Detail);
}
