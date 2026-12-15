using System.Text.Json;
using Sereinwhile.Tools;

namespace Sereinwhile.Host;

internal sealed record HostMcpCallResult(
    McpError Error,
    bool IsError,
    IReadOnlyList<ToolContentDto> Content);

/// <summary>
/// Shared bounded MCP invocation used by the owner tool execution endpoint and
/// the opt-in model tool-calling runner. The caller must perform task, grant and
/// approval preflight checks before calling; this helper only connects to the
/// allowlisted server, lists tools and performs one bounded call.
/// </summary>
internal static class HostMcpExecutor
{
    public static async Task<HostMcpCallResult> CallAsync(
        HostMcpRegistry registry,
        string effectiveToolName,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!registry.TryResolve(effectiveToolName, out string rawToolName, out McpServerOptions serverOptions))
        {
            return new HostMcpCallResult(McpError.InvalidRequest, false, Array.Empty<ToolContentDto>());
        }

        McpResult<McpClient> connected = await McpClient.ConnectAsync(serverOptions, cancellationToken)
            .ConfigureAwait(false);
        if (connected.Error != McpError.None || connected.Value is null)
        {
            return new HostMcpCallResult(connected.Error, false, Array.Empty<ToolContentDto>());
        }

        await using (McpClient client = connected.Value)
        {
            McpResult<IReadOnlyList<McpTool>> listed = await client
                .ListToolsAsync(cancellationToken)
                .ConfigureAwait(false);
            if (listed.Error != McpError.None)
            {
                return new HostMcpCallResult(listed.Error, false, Array.Empty<ToolContentDto>());
            }

            McpResult<McpCallOutcome> call = await client
                .CallToolAsync(rawToolName, arguments, cancellationToken)
                .ConfigureAwait(false);
            if (call.Error != McpError.None || call.Value is null)
            {
                return new HostMcpCallResult(call.Error, false, Array.Empty<ToolContentDto>());
            }

            return new HostMcpCallResult(
                McpError.None,
                call.Value.IsError,
                call.Value.Content
                    .Select(item => new ToolContentDto(item.Type, item.Text))
                    .ToArray());
        }
    }
}
