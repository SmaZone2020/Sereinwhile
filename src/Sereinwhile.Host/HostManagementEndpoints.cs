using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Sereinwhile.Chat;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

internal static class HostManagementEndpoints
{
    private const long MaximumBudgetUnits = 1_000_000_000_000;

    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/management/agents",
            async (
                HttpContext context,
                AgentControlService control,
                ChatService chat,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    is { } denied)
                {
                    return denied;
                }

                AgentListResult result = await control
                    .ListAgentsAsync(configuration.OwnerUserId, cancellationToken)
                    .ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    return ControlFailure(result.Error);
                }

                var agents = new List<ManagementAgentDto>(result.Agents.Count);
                foreach (AgentSnapshot snapshot in result.Agents)
                {
                    agents.Add(await ToDtoAsync(snapshot, chat, configuration, null, cancellationToken)
                        .ConfigureAwait(false));
                }

                return Results.Ok(new ManagementAgentListDto(agents));
            });

        app.MapGet(
            "/api/management/agents/{agentId:guid}",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                ChatService chat,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    is { } denied)
                {
                    return denied;
                }

                AgentReadResult result = await control
                    .GetAgentAsync(configuration.OwnerUserId, agentId, cancellationToken)
                    .ConfigureAwait(false);
                if (!result.Found || result.Agent is null)
                {
                    return ControlFailure(result.Error);
                }

                return Results.Ok(await ToDtoAsync(result.Agent, chat, configuration, null, cancellationToken)
                    .ConfigureAwait(false));
            });

        app.MapPost(
            "/api/management/agents",
            async (
                HttpContext context,
                CreateManagementAgentRequest request,
                AgentControlService control,
                ChatService chat,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (request is null)
                {
                    return Invalid("The Agent request is invalid.");
                }

                if (!IsIdentifier(request.CommandId))
                {
                    return Invalid("commandId must be a bounded identifier.");
                }

                string name = string.IsNullOrWhiteSpace(request.Name)
                    ? HostPrompts.DefaultPersonaName
                    : request.Name.Trim();
                if (name.Length is 0 or > 128 || name.Any(char.IsControl))
                {
                    return Invalid("The Agent name is invalid.");
                }

                if (request.BudgetLimitUnits is not { } budgetLimit
                    || budgetLimit is < 0 or > MaximumBudgetUnits)
                {
                    return Invalid("budgetLimitUnits is required and must be a non-negative bounded integer.");
                }

                if (!TryResolveModel(
                        configuration,
                        request.Provider,
                        request.Model,
                        request.SecretKeyName,
                        out AgentModelConfiguration? model,
                        out IResult? modelError)
                    || model is null)
                {
                    return modelError!;
                }

                if (request.AgentId == Guid.Empty)
                {
                    return Invalid("agentId must be a non-empty GUID when provided.");
                }

                Guid agentId = request.AgentId ?? DeriveAgentId(configuration.OwnerUserId, request.CommandId!);
                var grant = new GrantDefinition(
                    $"grant-{agentId:N}-model-completion",
                    configuration.Capability,
                    configuration.Operation,
                    configuration.Purpose,
                    ResourceScope.ForScope(configuration.ScopeId),
                    HostOnboardingDefaults.ManagementGrantExpiry,
                    ApprovalMode.PreApproved);
                var budget = new BudgetAllocationDefinition(BudgetCategory.UserInteraction, budgetLimit);
                var command = new CreateAgentCommand(
                    configuration.OwnerUserId,
                    agentId,
                    request.CommandId!,
                    name,
                    model,
                    [grant],
                    [budget]);

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "management",
                    "agent.create",
                    "agent",
                    agentId.ToString("D"),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                AgentCommandResult created = await control
                    .CreateAgentAsync(command, cancellationToken)
                    .ConfigureAwait(false);
                if (!created.Succeeded || created.Agent is null)
                {
                    await audit.CompleteBestEffortAsync(handle, "Failed", created.Error.ToString())
                        .ConfigureAwait(false);
                    return ControlFailure(created.Error);
                }

                AgentSnapshot snapshot = created.Agent;
                bool idempotent = created.WasIdempotent;
                if (snapshot.Status == AgentStatus.Paused && snapshot.Version == 1)
                {
                    AgentCommandResult resumed = await control
                        .ChangeStatusAsync(
                            new ChangeAgentStatusCommand(
                                configuration.OwnerUserId,
                                agentId,
                                $"mgmt-{agentId:N}-resume",
                                snapshot.Version,
                                AgentControlOperation.Resume),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (!resumed.Succeeded || resumed.Agent is null)
                    {
                        await audit.CompleteBestEffortAsync(handle, "Failed", resumed.Error.ToString())
                            .ConfigureAwait(false);
                        return ControlFailure(resumed.Error);
                    }

                    snapshot = resumed.Agent;
                }

                try
                {
                    await audit.CompleteRequiredAsync(
                        handle,
                        idempotent ? "Replayed" : "Succeeded",
                        null,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (HostAuditUnavailableException)
                {
                    return AuditUnavailable();
                }

                return Results.Ok(await ToDtoAsync(snapshot, chat, configuration, idempotent, cancellationToken)
                    .ConfigureAwait(false));
            });

        app.MapPut(
            "/api/management/agents/{agentId:guid}/model",
            async (
                HttpContext context,
                Guid agentId,
                ConfigureManagementAgentModelRequest request,
                AgentControlService control,
                ChatService chat,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (request is null
                    || !IsIdentifier(request.CommandId)
                    || request.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 1)
                {
                    return Invalid("commandId and expectedVersion are required.");
                }

                if (!TryResolveModel(
                        configuration,
                        request.Provider,
                        request.Model,
                        request.SecretKeyName,
                        out AgentModelConfiguration? model,
                        out IResult? modelError)
                    || model is null)
                {
                    return modelError!;
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "management",
                    "agent.configure_model",
                    "agent",
                    agentId.ToString("D"),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                AgentCommandResult result = await control
                    .ConfigureModelAsync(
                        new ConfigureAgentModelCommand(
                            configuration.OwnerUserId,
                            agentId,
                            request.CommandId!,
                            expectedVersion,
                            model),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await CompleteMutationAsync(
                    result,
                    handle,
                    audit,
                    chat,
                    configuration,
                    cancellationToken).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/management/agents/{agentId:guid}/pause",
            (HttpContext context, Guid agentId, ChangeManagementAgentStatusRequest request,
                AgentControlService control, ChatService chat, HostAuditRecorder audit,
                HostRateLimiter rateLimiter, CancellationToken cancellationToken) =>
                ChangeStatusAsync(
                    context,
                    agentId,
                    request,
                    AgentControlOperation.Pause,
                    configuration,
                    authService,
                    control,
                    chat,
                    audit,
                    rateLimiter,
                    cancellationToken));

        app.MapPost(
            "/api/management/agents/{agentId:guid}/resume",
            (HttpContext context, Guid agentId, ChangeManagementAgentStatusRequest request,
                AgentControlService control, ChatService chat, HostAuditRecorder audit,
                HostRateLimiter rateLimiter, CancellationToken cancellationToken) =>
                ChangeStatusAsync(
                    context,
                    agentId,
                    request,
                    AgentControlOperation.Resume,
                    configuration,
                    authService,
                    control,
                    chat,
                    audit,
                    rateLimiter,
                    cancellationToken));

        app.MapPost(
            "/api/management/agents/{agentId:guid}/revoke",
            (HttpContext context, Guid agentId, ChangeManagementAgentStatusRequest request,
                AgentControlService control, ChatService chat, HostAuditRecorder audit,
                HostRateLimiter rateLimiter, CancellationToken cancellationToken) =>
                ChangeStatusAsync(
                    context,
                    agentId,
                    request,
                    AgentControlOperation.Revoke,
                    configuration,
                    authService,
                    control,
                    chat,
                    audit,
                    rateLimiter,
                    cancellationToken));

        app.MapGet(
            "/api/management/audit",
            async (
                HttpContext context,
                string? category,
                string? cursor,
                int? limit,
                HostAuditStore auditStore,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    is { } denied)
                {
                    return denied;
                }

                int pageSize = limit ?? 50;
                if (pageSize is < 1 or > HostAuditStore.MaximumPageSize
                    || (category is not null && !HostAuditStore.IsValidCategory(category))
                    || (cursor is not null && !HostAuditStore.TryParseCursor(cursor, out _, out _)))
                {
                    return Invalid("The audit query is invalid.");
                }

                try
                {
                    HostAuditPage page = await auditStore.ReadAsync(
                        configuration.OwnerUserId,
                        category,
                        cursor,
                        pageSize,
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ManagementAuditListDto(
                        page.Events.Select(record => new ManagementAuditEventDto(
                            record.AuditId,
                            record.AgentId,
                            record.OccurredAt,
                            record.Category,
                            record.Action,
                            record.TargetKind,
                            record.TargetId,
                            record.ResourcePrefix,
                            record.ToolClass,
                            record.Outcome,
                            record.ErrorCode)).ToArray(),
                        page.NextCursor));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The audit store is unavailable.");
                }
            });
    }

    internal static async Task<IResult?> RequireManagementAsync(
        HttpContext context,
        HostConfiguration configuration,
        OwnerAuthService authService,
        CancellationToken cancellationToken)
    {
        if (!configuration.DevNoAuth)
        {
            if (context.Items.ContainsKey(HostAuthMiddleware.AuthMethodItemKey))
            {
                return null;
            }

            return Results.Json(
                new ApiError("Unauthorized", "Owner authentication is required."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        // Explicit dev no-auth remains chat-only. Management routes fail closed
        // unless a pre-existing owner session cookie still authenticates; access
        // tokens are forbidden in dev no-auth mode by configuration validation.
        string? token = authService.ReadSessionCookie(context.Request);
        if (!string.IsNullOrEmpty(token))
        {
            try
            {
                if (await authService.ValidateSessionAsync(token, cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }
            }
            catch (DbException)
            {
                return StoreUnavailable("The owner session store is unavailable.");
            }
        }

        return Results.Json(
            new ApiError(
                "ManagementRequiresOwnerAuth",
                "Agent management requires owner authentication; dev no-auth mode cannot access management routes."),
            statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> ChangeStatusAsync(
        HttpContext context,
        Guid agentId,
        ChangeManagementAgentStatusRequest request,
        AgentControlOperation operation,
        HostConfiguration configuration,
        OwnerAuthService authService,
        AgentControlService control,
        ChatService chat,
        HostAuditRecorder audit,
        HostRateLimiter rateLimiter,
        CancellationToken cancellationToken)
    {
        if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
            is { } denied)
        {
            return denied;
        }

        if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
            is { } limited)
        {
            return limited;
        }

        if (request is null
            || !IsIdentifier(request.CommandId)
            || request.ExpectedVersion is not { } expectedVersion
            || expectedVersion < 1)
        {
            return Invalid("commandId and expectedVersion are required.");
        }

        string action = operation switch
        {
            AgentControlOperation.Pause => "agent.pause",
            AgentControlOperation.Resume => "agent.resume",
            AgentControlOperation.Revoke => "agent.revoke",
            _ => "agent.status",
        };
        HostAuditHandle? handle = await BeginAuditAsync(
            audit,
            agentId,
            "management",
            action,
            "agent",
            agentId.ToString("D"),
            cancellationToken).ConfigureAwait(false);
        if (handle is null)
        {
            return AuditUnavailable();
        }

        AgentCommandResult result = await control
            .ChangeStatusAsync(
                new ChangeAgentStatusCommand(
                    configuration.OwnerUserId,
                    agentId,
                    request.CommandId!,
                    expectedVersion,
                    operation),
                cancellationToken)
            .ConfigureAwait(false);
        return await CompleteMutationAsync(
            result,
            handle,
            audit,
            chat,
            configuration,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IResult> CompleteMutationAsync(
        AgentCommandResult result,
        HostAuditHandle handle,
        HostAuditRecorder audit,
        ChatService chat,
        HostConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!result.Succeeded || result.Agent is null)
        {
            await audit.CompleteBestEffortAsync(handle, "Failed", result.Error.ToString())
                .ConfigureAwait(false);
            return ControlFailure(result.Error);
        }

        try
        {
            await audit.CompleteRequiredAsync(
                handle,
                result.WasIdempotent ? "Replayed" : "Succeeded",
                null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return AuditUnavailable();
        }

        return Results.Ok(await ToDtoAsync(
            result.Agent,
            chat,
            configuration,
            result.WasIdempotent,
            cancellationToken).ConfigureAwait(false));
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        Guid? agentId,
        string category,
        string action,
        string targetKind,
        string targetId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await audit.BeginRequiredAsync(
                agentId,
                category,
                action,
                targetKind,
                targetId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static async Task<ManagementAgentDto> ToDtoAsync(
        AgentSnapshot snapshot,
        ChatService chat,
        HostConfiguration configuration,
        bool? wasIdempotent,
        CancellationToken cancellationToken)
    {
        BudgetDto? budget = null;
        ChatBudgetResult budgetResult = await chat
            .GetBudgetAsync(configuration.OwnerUserId, snapshot.AgentId, cancellationToken)
            .ConfigureAwait(false);
        if (budgetResult.Succeeded && budgetResult.Budget is not null)
        {
            budget = DtoMapper.FromBudget(budgetResult.Budget);
        }

        return new ManagementAgentDto(
            snapshot.AgentId,
            snapshot.Name,
            snapshot.Status.ToString(),
            snapshot.Version,
            snapshot.PolicyVersion,
            snapshot.Model.Provider,
            snapshot.Model.Model,
            snapshot.CreatedAt,
            snapshot.UpdatedAt,
            snapshot.Grants.Select(grant => new ManagementGrantDto(
                grant.GrantId,
                grant.Capability,
                grant.Operation,
                grant.Purpose,
                grant.Scope.ToString(),
                grant.ApprovalMode.ToString(),
                grant.ExpiresAt,
                grant.Revoked)).ToArray(),
            snapshot.Budgets.Select(item => new ManagementBudgetDto(
                item.Category.ToString(),
                item.LimitUnits)).ToArray(),
            budget,
            wasIdempotent);
    }

    private static bool TryResolveModel(
        HostConfiguration configuration,
        string? provider,
        string? model,
        string? secretKeyName,
        out AgentModelConfiguration? resolved,
        out IResult? error)
    {
        resolved = null;
        error = null;
        ModelProviderRoute? route = configuration.Route;
        if (route is null || !route.IsValid)
        {
            error = Results.Json(
                new ApiError(
                    "ProviderNotReady",
                    "The host trusted provider route is not configured; configure it in the Host environment and restart."),
                statusCode: StatusCodes.Status409Conflict);
            return false;
        }

        bool any = provider is not null || model is not null || secretKeyName is not null;
        bool all = provider is not null && model is not null && secretKeyName is not null;
        if (any && !all)
        {
            error = Invalid("provider, model and secretKeyName must be provided together.");
            return false;
        }

        if (any
            && (!string.Equals(provider, route.Provider, StringComparison.Ordinal)
                || !string.Equals(model, route.ModelId, StringComparison.Ordinal)
                || !string.Equals(secretKeyName, route.SecretKeyName, StringComparison.Ordinal)))
        {
            error = Results.BadRequest(new ApiError(
                "ModelRouteMismatch",
                "The model must match the host trusted provider route."));
            return false;
        }

        resolved = new AgentModelConfiguration(route.Provider, route.ModelId, route.SecretKeyName);
        return true;
    }

    private static Guid DeriveAgentId(string ownerUserId, string commandId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"sereinwhile-management-agent:{ownerUserId}:{commandId}"));
        byte[] bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static bool IsIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return false;
            }

            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or ':' or '/' or '@'))
            {
                return false;
            }
        }

        return true;
    }

    private static IResult ControlFailure(AgentControlError error) => error switch
    {
        AgentControlError.InvalidRequest or AgentControlError.ConfigurationInvalid =>
            Invalid("The Agent request is invalid."),
        AgentControlError.AgentNotFound =>
            Results.Json(
                new ApiError("AgentNotFound", "The Agent was not found."),
                statusCode: StatusCodes.Status404NotFound),
        AgentControlError.AgentAlreadyExists =>
            Results.Conflict(new ApiError("AgentAlreadyExists", "The Agent already exists.")),
        AgentControlError.VersionConflict =>
            Results.Conflict(new ApiError("VersionConflict", "The Agent version does not match expectedVersion.")),
        AgentControlError.IdempotencyConflict =>
            Results.Conflict(new ApiError("IdempotencyConflict", "The command id conflicts with an existing command.")),
        AgentControlError.AgentPaused =>
            Results.Conflict(new ApiError("AgentPaused", "The Agent is paused.")),
        AgentControlError.AgentRevoked =>
            Results.Conflict(new ApiError("AgentRevoked", "The Agent is revoked.")),
        AgentControlError.PolicyDenied =>
            Results.Json(
                new ApiError("PolicyDenied", "The capability policy denied the request."),
                statusCode: StatusCodes.Status403Forbidden),
        AgentControlError.Cancelled =>
            Results.BadRequest(new ApiError("Cancelled", "The request was cancelled.")),
        AgentControlError.StoreFailure =>
            StoreUnavailable("The Agent store is unavailable."),
        _ => Results.Json(
            new ApiError("Unexpected", "The Agent request failed."),
            statusCode: StatusCodes.Status500InternalServerError),
    };

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError(
                "AuditUnavailable",
                "The management mutation cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult StoreUnavailable(string message) =>
        Results.Json(
            new ApiError("StoreFailure", message),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
