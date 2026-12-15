using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Tasks;
using Sereinwhile.Tasks.Postgres;
using Sereinwhile.Tools;

namespace Sereinwhile.Host;

public sealed record ToolGrantDto(
    Guid GrantId,
    string ToolName,
    string ResourcePrefix,
    string Class,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    long Version);

public sealed record ToolGrantListDto(IReadOnlyList<ToolGrantDto> Grants);

public sealed record ToolGrantResponseDto(ToolGrantDto? Grant);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IssueToolGrantRequest(
    Guid? GrantId,
    string ToolName,
    string ResourcePrefix,
    string Class,
    DateTimeOffset? ExpiresAt,
    int? ExpiresInSeconds);

public sealed record SkillSummaryDto(string Name, string Description, string Sha256, bool HasScripts);

public sealed record SkillDetailDto(string Name, string Description, string Body, string Sha256, bool HasScripts);

public sealed record SkillListDto(IReadOnlyList<SkillSummaryDto> Skills);

public sealed record ToolCatalogDto(
    IReadOnlyList<HostMcpToolDescriptor> McpTools,
    IReadOnlyList<SkillSummaryDto> Skills);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExecuteToolRequest(
    string ToolName,
    string Resource,
    string Class,
    Guid? ApprovalId,
    JsonElement? Arguments);

public sealed record ToolContentDto(string Type, string? Text);

public sealed record ToolExecutionDto(
    string ToolName,
    bool IsError,
    IReadOnlyList<ToolContentDto> Content);

internal static class HostToolEndpoints
{
    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/tools",
            (HostMcpRegistry registry, HostSkillCatalog skills) =>
                Results.Ok(new ToolCatalogDto(
                    registry.ListTools(),
                    skills.List().Select(FromSkillSummary).ToArray())));

        app.MapGet(
            "/api/skills",
            (HostSkillCatalog skills) =>
                Results.Ok(new SkillListDto(skills.List().Select(FromSkillSummary).ToArray())));

        app.MapGet(
            "/api/skills/{name}",
            (string name, HostSkillCatalog skills) =>
            {
                ReviewedSkill? skill = skills.Get(name);
                return skill is null
                    ? Results.NotFound(new ApiError("NotFound", "The skill was not found."))
                    : Results.Ok(new SkillDetailDto(
                        skill.Name,
                        skill.Description,
                        skill.Body,
                        skill.Sha256,
                        skill.HasScripts));
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/tool-grants",
            async (
                Guid agentId,
                AgentControlService control,
                PostgresToolGrantStore grants,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } error)
                {
                    return error;
                }

                try
                {
                    IReadOnlyList<ToolGrant> items = await grants.ListAsync(
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken,
                        limit: 200);
                    return Results.Ok(new ToolGrantListDto(items.Select(FromGrant).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tool-grants",
            async (
                Guid agentId,
                IssueToolGrantRequest request,
                AgentControlService control,
                PostgresToolGrantStore grants,
                HostMcpRegistry registry,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } error)
                {
                    return error;
                }

                if (request is null
                    || string.IsNullOrWhiteSpace(request.ToolName)
                    || string.IsNullOrWhiteSpace(request.ResourcePrefix)
                    || !TryParseToolClass(request.Class, out ToolClass toolClass))
                {
                    return Invalid("The tool grant request is invalid.");
                }

                if (!registry.Contains(request.ToolName))
                {
                    return Invalid("The tool is not configured on this Host.");
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                DateTimeOffset expiresAt;
                if (request.ExpiresAt is not null)
                {
                    expiresAt = request.ExpiresAt.Value;
                }
                else if (request.ExpiresInSeconds is { } seconds)
                {
                    if (seconds is < 60 or > 31_536_000)
                    {
                        return Invalid("The grant lifetime is invalid.");
                    }

                    expiresAt = now.AddSeconds(seconds);
                }
                else
                {
                    expiresAt = now.AddHours(1);
                }

                if (expiresAt <= now || expiresAt > now.AddDays(365))
                {
                    return Invalid("The grant expiry is invalid.");
                }

                var grant = new ToolGrant(
                    request.GrantId ?? Guid.NewGuid(),
                    configuration.OwnerUserId,
                    agentId,
                    request.ToolName,
                    request.ResourcePrefix,
                    toolClass,
                    now,
                    expiresAt,
                    RevokedAt: null,
                    Version: 1);
                try
                {
                    ToolGrantStoreResult result = await grants.IssueAsync(grant, cancellationToken);
                    return result.Error switch
                    {
                        ToolGrantStoreError.None when result.Grant is not null =>
                            Results.Ok(new ToolGrantResponseDto(FromGrant(result.Grant))),
                        ToolGrantStoreError.Duplicate =>
                            Results.Conflict(new ApiError("Duplicate", "The tool grant already exists.")),
                        _ => Invalid("The tool grant is invalid."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tool-grants/{grantId:guid}/revoke",
            async (
                Guid agentId,
                Guid grantId,
                AgentControlService control,
                PostgresToolGrantStore grants,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } error)
                {
                    return error;
                }

                try
                {
                    ToolGrantStoreResult result = await grants.RevokeAsync(
                        configuration.OwnerUserId,
                        agentId,
                        grantId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error switch
                    {
                        ToolGrantStoreError.None when result.Grant is not null =>
                            Results.Ok(new ToolGrantResponseDto(FromGrant(result.Grant))),
                        ToolGrantStoreError.NotFound =>
                            Results.NotFound(new ApiError("NotFound", "The tool grant was not found.")),
                        _ => Invalid("The tool grant request is invalid."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/tools/execute",
            async (
                HttpContext context,
                Guid agentId,
                Guid taskId,
                ExecuteToolRequest request,
                AgentControlService control,
                PostgresToolGrantStore grants,
                DurableTaskService tasks,
                HostMcpRegistry registry,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                CancellationToken cancellationToken) =>
            {
                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ToolExecution) is { } limited)
                {
                    return limited;
                }

                string outcome = "Failed";
                string? errorCode = "InvalidRequest";
                string? resourcePrefix = null;
                string? toolClassText = null;
                string? toolName = request?.ToolName;
                try
                {
                    (AgentSnapshot? agent, IResult? agentError) = await HostAgentGuard.RequireAsync(
                        control,
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken);
                    if (agentError is not null || agent is null)
                    {
                        errorCode = "AgentUnavailable";
                        return agentError!;
                    }

                    if (agent.Status != AgentStatus.Available)
                    {
                        errorCode = "AgentUnavailable";
                        return Results.Json(
                            new ApiError("AgentUnavailable", "The Agent is not available for tool execution."),
                            statusCode: StatusCodes.Status403Forbidden);
                    }

                    if (request is null
                        || string.IsNullOrWhiteSpace(request.ToolName)
                        || string.IsNullOrWhiteSpace(request.Resource)
                        || !TryParseToolClass(request.Class, out ToolClass toolClass))
                    {
                        return Invalid("The tool execution request is invalid.");
                    }

                    toolClassText = toolClass.ToString();
                    if (!registry.TryResolve(request.ToolName, out string rawToolName, out McpServerOptions serverOptions))
                    {
                        errorCode = "ToolNotConfigured";
                        return Invalid("The tool is not configured on this Host.");
                    }

                    JsonElement arguments = request.Arguments is { } supplied
                        && supplied.ValueKind != JsonValueKind.Undefined
                        ? supplied
                        : EmptyArguments();
                    if (arguments.ValueKind != JsonValueKind.Object
                        || JsonSerializer.SerializeToUtf8Bytes(arguments).Length > serverOptions.MaxArgumentsBytes)
                    {
                        errorCode = "InvalidArguments";
                        return Invalid("The tool arguments are invalid.");
                    }

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    try
                    {
                        TaskResult ownership = await tasks.GetAsync(
                            taskId,
                            configuration.OwnerUserId,
                            agentId,
                            now,
                            cancellationToken);
                        if (ownership.Error != TaskError.None)
                        {
                            errorCode = ownership.Error.ToString();
                            return TaskErrorResult(ownership.Error);
                        }

                        ToolGrantStoreResult grant = await grants.FindActiveAsync(
                            configuration.OwnerUserId,
                            agentId,
                            request.ToolName,
                            request.Resource,
                            toolClass,
                            now,
                            cancellationToken);
                        if (grant.Error == ToolGrantStoreError.InvalidRequest)
                        {
                            errorCode = "InvalidRequest";
                            return Invalid("The tool scope is invalid.");
                        }

                        if (grant.Error != ToolGrantStoreError.None || grant.Grant is null)
                        {
                            errorCode = "GrantDenied";
                            return Results.Json(
                                new ApiError("GrantDenied", "No active tool grant covers this call."),
                                statusCode: StatusCodes.Status403Forbidden);
                        }

                        resourcePrefix = grant.Grant.ResourcePrefix;
                        ToolDecision decision = await tasks.AuthorizeToolAsync(
                            taskId,
                            new ToolScope(request.ToolName, request.Resource, toolClass),
                            grant.Grant,
                            request.ApprovalId,
                            now,
                            cancellationToken);
                        if (decision.Error != TaskError.None)
                        {
                            errorCode = decision.Error.ToString();
                            return TaskErrorResult(decision.Error);
                        }

                        McpResult<McpClient> connected = await McpClient.ConnectAsync(serverOptions, cancellationToken)
                            .ConfigureAwait(false);
                        if (connected.Error != McpError.None || connected.Value is null)
                        {
                            errorCode = connected.Error.ToString();
                            return McpErrorResult(connected.Error);
                        }

                        await using (McpClient client = connected.Value)
                        {
                            McpResult<IReadOnlyList<McpTool>> listed = await client
                                .ListToolsAsync(cancellationToken)
                                .ConfigureAwait(false);
                            if (listed.Error != McpError.None)
                            {
                                errorCode = listed.Error.ToString();
                                return McpErrorResult(listed.Error);
                            }

                            McpResult<McpCallOutcome> call = await client
                                .CallToolAsync(rawToolName, arguments, cancellationToken)
                                .ConfigureAwait(false);
                            if (call.Error != McpError.None || call.Value is null)
                            {
                                errorCode = call.Error.ToString();
                                return McpErrorResult(call.Error);
                            }

                            outcome = call.Value.IsError ? "ToolError" : "Succeeded";
                            errorCode = call.Value.IsError ? "ToolReportedError" : null;
                            return Results.Ok(new ToolExecutionDto(
                                request.ToolName,
                                call.Value.IsError,
                                call.Value.Content
                                    .Select(item => new ToolContentDto(item.Type, item.Text))
                                    .ToArray()));
                        }
                    }
                    catch (NpgsqlException)
                    {
                        errorCode = "StoreFailure";
                        return StoreUnavailable();
                    }
                }
                finally
                {
                    await audit.TryRecordAsync(
                        agentId,
                        category: "tool",
                        action: "tool.execute",
                        targetKind: "tool",
                        targetId: BoundAuditText(toolName),
                        resourcePrefix: BoundAuditText(resourcePrefix, 512),
                        toolClassText,
                        outcome,
                        errorCode,
                        CancellationToken.None).ConfigureAwait(false);
                }
            });
    }

    private static JsonElement EmptyArguments()
    {
        using JsonDocument document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static SkillSummaryDto FromSkillSummary(ReviewedSkill skill) =>
        new(skill.Name, skill.Description, skill.Sha256, skill.HasScripts);

    private static ToolGrantDto FromGrant(ToolGrant grant) =>
        new(
            grant.GrantId,
            grant.ToolName,
            grant.ResourcePrefix,
            grant.Class.ToString(),
            grant.IssuedAt,
            grant.ExpiresAt,
            grant.RevokedAt,
            grant.Version);

    private static async Task<IResult?> RejectAgentAsync(
        AgentControlService control,
        HostConfiguration configuration,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
            control,
            configuration.OwnerUserId,
            agentId,
            cancellationToken);
        return error is not null || agent is null ? error! : null;
    }

    private static bool TryParseToolClass(string? value, out ToolClass toolClass)
    {
        toolClass = default;
        return value is not null
            && value.Length > 0
            && value.All(char.IsLetter)
            && Enum.TryParse(value, ignoreCase: false, out toolClass)
            && Enum.IsDefined(toolClass);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult TaskErrorResult(TaskError error) => error switch
    {
        TaskError.NotFound => Results.NotFound(
            new ApiError("NotFound", "The task was not found.")),
        TaskError.GrantDenied or TaskError.ApprovalRequired or TaskError.ApprovalExpired
            or TaskError.ApprovalDecided or TaskError.ScopeMismatch => Results.Json(
                new ApiError(error.ToString(), "The tool call is not authorized."),
                statusCode: StatusCodes.Status403Forbidden),
        TaskError.InvalidState or TaskError.Expired => Results.Conflict(
            new ApiError(error.ToString(), "The task is not executable in its current state.")),
        _ => Invalid("The tool execution request is invalid."),
    };

    private static IResult McpErrorResult(McpError error)
    {
        string code = error == McpError.None ? "Transport" : error.ToString();
        int status = error switch
        {
            McpError.InvalidRequest => StatusCodes.Status400BadRequest,
            McpError.ToolNotListed => StatusCodes.Status403Forbidden,
            McpError.TooLarge => StatusCodes.Status413PayloadTooLarge,
            McpError.Timeout => StatusCodes.Status504GatewayTimeout,
            _ => StatusCodes.Status502BadGateway,
        };
        return Results.Json(new ApiError(code, "The tool server could not complete the call."), statusCode: status);
    }

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The tool grant store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static string? BoundAuditText(string? value, int maximumLength = 128) =>
        value is null
            ? null
            : value.Length is > 0 && value.Length <= maximumLength && !value.Any(char.IsControl)
                ? value
                : "invalid";
}
