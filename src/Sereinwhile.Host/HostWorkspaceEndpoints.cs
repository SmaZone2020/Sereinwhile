using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Workspace;

namespace Sereinwhile.Host;

public sealed record WorkspaceRootDto(
    string WorkspaceId,
    string RootPath,
    IReadOnlyList<string> AllowedPrefixes,
    IReadOnlyList<string> AllowedOperations,
    string State,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

public sealed record WorkspaceRootListDto(IReadOnlyList<WorkspaceRootDto> Roots);

public sealed record WorkspaceRootResponseDto(WorkspaceRootDto? Root);

public sealed record WorkspaceGrantDto(
    Guid GrantId,
    string WorkspaceId,
    IReadOnlyList<string> RelativePrefixes,
    IReadOnlyList<string> Operations,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    long Version);

public sealed record WorkspaceGrantListDto(IReadOnlyList<WorkspaceGrantDto> Grants);

public sealed record WorkspaceGrantResponseDto(WorkspaceGrantDto? Grant);

public sealed record WorkspaceCommandDto(
    string Name,
    IReadOnlyList<string> AllowedArguments,
    int MaxExecutionSeconds,
    int MaxOutputBytes);

public sealed record WorkspaceCommandListDto(IReadOnlyList<WorkspaceCommandDto> Commands);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RegisterWorkspaceRootRequest(
    string? WorkspaceId,
    string? RootPath,
    IReadOnlyList<string>? AllowedPrefixes,
    IReadOnlyList<string>? AllowedOperations);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateWorkspaceRootRequest(
    long? ExpectedVersion,
    IReadOnlyList<string>? AllowedPrefixes,
    IReadOnlyList<string>? AllowedOperations,
    string? State);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RevokeWorkspaceRequest(long? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IssueWorkspaceGrantRequest(
    Guid? GrantId,
    string? WorkspaceId,
    IReadOnlyList<string>? RelativePrefixes,
    IReadOnlyList<string>? Operations,
    DateTimeOffset? ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceOperationRequest(
    Guid? GrantId,
    string? Operation,
    string? RelativePath,
    string? Content,
    string? ExpectedSha256,
    bool? CreateOnly,
    string? Command,
    IReadOnlyList<string>? Arguments);

internal enum WorkspaceOperationKind
{
    Read,
    List,
    Stat,
    Write,
    Execute,
}

internal static class HostWorkspaceEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService,
        HostWorkspaceCommandCatalog commands)
    {
        app.MapGet(
            "/api/workspace/commands",
            async (
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                return Results.Ok(new WorkspaceCommandListDto(
                    commands.Commands
                        .OrderBy(command => command.Name, StringComparer.Ordinal)
                        .Select(command => new WorkspaceCommandDto(
                            command.Name,
                            command.AllowedArguments.ToArray(),
                            command.MaxExecutionSeconds,
                            command.MaxOutputBytes))
                        .ToArray()));
            });

        app.MapGet(
            "/api/workspace/roots",
            async (
                HttpContext context,
                PostgresWorkspaceStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                try
                {
                    WorkspaceRootListResult result = await store
                        .ListRootsAsync(configuration.OwnerUserId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new WorkspaceRootListDto(result.Roots.Select(ToDto).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/workspace/roots/{workspaceId}",
            async (
                HttpContext context,
                string workspaceId,
                PostgresWorkspaceStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (!IsWorkspaceId(workspaceId))
                {
                    return Invalid("The workspace id is invalid.");
                }

                try
                {
                    WorkspaceRootResult result = await store
                        .GetRootAsync(configuration.OwnerUserId, workspaceId, cancellationToken)
                        .ConfigureAwait(false);
                    return result.Error switch
                    {
                        WorkspaceStoreError.None when result.Root is not null =>
                            Results.Ok(new WorkspaceRootResponseDto(ToDto(result.Root))),
                        WorkspaceStoreError.NotFound => NotFound("The workspace root was not found."),
                        _ => Invalid("The workspace request is invalid."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/workspace/roots",
            async (
                HttpContext context,
                RegisterWorkspaceRootRequest request,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (request is null
                    || !IsWorkspaceId(request.WorkspaceId)
                    || request.RootPath is null
                    || request.AllowedPrefixes is null
                    || request.AllowedOperations is null)
                {
                    return Invalid("The workspace root request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId: null,
                    "management",
                    "workspace.root.create",
                    "workspace_root",
                    request.WorkspaceId,
                    resourcePrefix: null,
                    toolClass: null,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                WorkspaceFileError? rootError = null;
                string rootFull = string.Empty;
                if (!TryParsePrefixes(request.AllowedPrefixes, out IReadOnlyList<string> prefixes)
                    || !TryParseOperations(request.AllowedOperations, out HashSet<WorkspaceOperation> operations)
                    || !WorkspaceFileSystem.TryResolveRoot(request.RootPath, out rootFull, out rootError))
                {
                    string code = rootError?.Code ?? "InvalidRequest";
                    string message = rootError?.Message ?? "The workspace root request is invalid.";
                    int status = rootError?.StatusCode ?? 400;
                    return await FailAsync(audit, handle, code, message, status).ConfigureAwait(false);
                }

                string workspaceId = request.WorkspaceId!;
                DateTimeOffset now = clock.GetUtcNow();
                try
                {
                    WorkspaceRootResult result = await store
                        .CreateRootAsync(
                            configuration.OwnerUserId,
                            workspaceId,
                            rootFull,
                            prefixes,
                            operations,
                            now,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != WorkspaceStoreError.None || result.Root is null)
                    {
                        return result.Error == WorkspaceStoreError.Conflict
                            ? await FailAsync(audit, handle, "Conflict", "A workspace root with this id already exists.", 409)
                                .ConfigureAwait(false)
                            : await FailAsync(audit, handle, "InvalidRequest", "The workspace root request is invalid.", 400)
                                .ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(new WorkspaceRootResponseDto(ToDto(result.Root)));
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });

        app.MapPut(
            "/api/workspace/roots/{workspaceId}",
            async (
                HttpContext context,
                string workspaceId,
                UpdateWorkspaceRootRequest request,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (!IsWorkspaceId(workspaceId)
                    || request is null
                    || request.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 1)
                {
                    return Invalid("The workspace root update request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId: null,
                    "management",
                    "workspace.root.update",
                    "workspace_root",
                    workspaceId,
                    resourcePrefix: null,
                    toolClass: null,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                if (!TryParsePrefixes(request.AllowedPrefixes, out IReadOnlyList<string> prefixes)
                    || !TryParseOperations(request.AllowedOperations, out HashSet<WorkspaceOperation> operations)
                    || !TryParseState(request.State, out WorkspaceState state))
                {
                    return await FailAsync(audit, handle, "InvalidRequest", "The workspace root update request is invalid.", 400)
                        .ConfigureAwait(false);
                }

                try
                {
                    WorkspaceRootResult result = await store
                        .UpdateRootAsync(
                            configuration.OwnerUserId,
                            workspaceId,
                            expectedVersion,
                            prefixes,
                            operations,
                            state,
                            clock.GetUtcNow(),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != WorkspaceStoreError.None || result.Root is null)
                    {
                        return await StoreErrorAsync(audit, handle, result.Error).ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(new WorkspaceRootResponseDto(ToDto(result.Root)));
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });

        app.MapPost(
            "/api/workspace/roots/{workspaceId}/revoke",
            async (
                HttpContext context,
                string workspaceId,
                RevokeWorkspaceRequest request,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (!IsWorkspaceId(workspaceId)
                    || request is null
                    || request.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 1)
                {
                    return Invalid("The workspace root revoke request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId: null,
                    "management",
                    "workspace.root.revoke",
                    "workspace_root",
                    workspaceId,
                    resourcePrefix: null,
                    toolClass: null,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                try
                {
                    WorkspaceRootResult result = await store
                        .RevokeRootAsync(
                            configuration.OwnerUserId,
                            workspaceId,
                            expectedVersion,
                            clock.GetUtcNow(),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != WorkspaceStoreError.None || result.Root is null)
                    {
                        return await StoreErrorAsync(audit, handle, result.Error).ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(new WorkspaceRootResponseDto(ToDto(result.Root)));
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/workspace/grants",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresWorkspaceStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    WorkspaceGrantListResult result = await store
                        .ListGrantsAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new WorkspaceGrantListDto(result.Grants.Select(ToDto).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/workspace/grants",
            async (
                HttpContext context,
                Guid agentId,
                IssueWorkspaceGrantRequest request,
                AgentControlService control,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (request is null
                    || !IsWorkspaceId(request.WorkspaceId)
                    || request.RelativePrefixes is null
                    || request.Operations is null
                    || request.GrantId == Guid.Empty)
                {
                    return Invalid("The workspace grant request is invalid.");
                }

                Guid grantId = request.GrantId ?? Guid.NewGuid();
                string workspaceId = request.WorkspaceId!;
                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "management",
                    "workspace.grant.issue",
                    "workspace_grant",
                    grantId.ToString("D", CultureInfo.InvariantCulture),
                    resourcePrefix: null,
                    toolClass: null,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                DateTimeOffset now = clock.GetUtcNow();
                if (!TryParsePrefixes(request.RelativePrefixes, out IReadOnlyList<string> prefixes)
                    || !TryParseOperations(request.Operations, out HashSet<WorkspaceOperation> operations))
                {
                    return await FailAsync(audit, handle, "InvalidRequest", "The workspace grant request is invalid.", 400)
                        .ConfigureAwait(false);
                }

                if (request.ExpiresAt is { } expiresAt
                    && (expiresAt <= now || expiresAt > now.AddDays(365)))
                {
                    return await FailAsync(
                        audit,
                        handle,
                        "InvalidRequest",
                        "Grant expiry must be in the future and within 365 days.",
                        400).ConfigureAwait(false);
                }

                try
                {
                    WorkspaceRootResult rootResult = await store
                        .GetRootAsync(configuration.OwnerUserId, workspaceId, cancellationToken)
                        .ConfigureAwait(false);
                    if (rootResult.Error == WorkspaceStoreError.StoreFailure)
                    {
                        return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                            .ConfigureAwait(false);
                    }

                    if (rootResult.Root is null)
                    {
                        return await FailAsync(audit, handle, "WorkspaceNotFound", "The workspace root was not found.", 404)
                            .ConfigureAwait(false);
                    }

                    if (rootResult.Root.RevokedAt is not null)
                    {
                        return await FailAsync(audit, handle, "DeniedRevoked", "The workspace root is revoked.", 403)
                            .ConfigureAwait(false);
                    }

                    if (!PrefixedInRoot(prefixes, rootResult.Root.AllowedPrefixes)
                        || !operations.All(operation => rootResult.Root.AllowedOperations.Contains(operation)))
                    {
                        return await FailAsync(
                            audit,
                            handle,
                            "DeniedScope",
                            "The grant must narrow the registered workspace root prefixes and operations.",
                            403).ConfigureAwait(false);
                    }

                    WorkspaceGrantResult result = await store
                        .IssueGrantAsync(
                            configuration.OwnerUserId,
                            agentId,
                            grantId,
                            workspaceId,
                            prefixes,
                            operations,
                            now,
                            request.ExpiresAt,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != WorkspaceStoreError.None || result.Grant is null)
                    {
                        return await StoreErrorAsync(audit, handle, result.Error).ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(new WorkspaceGrantResponseDto(ToDto(result.Grant)));
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/workspace/grants/{grantId:guid}/revoke",
            async (
                HttpContext context,
                Guid agentId,
                Guid grantId,
                RevokeWorkspaceRequest request,
                AgentControlService control,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (grantId == Guid.Empty
                    || request is null
                    || request.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 1)
                {
                    return Invalid("The workspace grant revoke request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "management",
                    "workspace.grant.revoke",
                    "workspace_grant",
                    grantId.ToString("D", CultureInfo.InvariantCulture),
                    resourcePrefix: null,
                    toolClass: null,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                try
                {
                    WorkspaceGrantResult result = await store
                        .RevokeGrantAsync(
                            configuration.OwnerUserId,
                            agentId,
                            grantId,
                            expectedVersion,
                            clock.GetUtcNow(),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != WorkspaceStoreError.None || result.Grant is null)
                    {
                        return await StoreErrorAsync(audit, handle, result.Error).ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(new WorkspaceGrantResponseDto(ToDto(result.Grant)));
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/workspace/operations",
            async (
                HttpContext context,
                Guid agentId,
                WorkspaceOperationRequest request,
                AgentControlService control,
                PostgresWorkspaceStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                HostWorkspaceCommandCatalog commandCatalog,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!TryValidateOperationRequest(
                        request,
                        out Guid grantId,
                        out WorkspaceOperationKind kind,
                        out IReadOnlyList<string> arguments))
                {
                    return Invalid("The workspace operation request is invalid.");
                }

                string normalizedPreview = WorkspaceRuntime.TryNormalizeRelative(
                    request.RelativePath!,
                    out string preview,
                    out _)
                    ? preview
                    : string.Empty;
                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "workspace",
                    ActionFor(kind),
                    kind == WorkspaceOperationKind.Execute ? "workspace_command" : "workspace_file",
                    grantId == Guid.Empty ? null : grantId.ToString("D", CultureInfo.InvariantCulture),
                    normalizedPreview.Length is > 0 and <= 512 ? normalizedPreview : null,
                    kind is WorkspaceOperationKind.Read or WorkspaceOperationKind.List or WorkspaceOperationKind.Stat
                        ? "ReadOnly"
                        : "Mutating",
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                WorkspaceGrantRecord? grant;
                try
                {
                    WorkspaceGrantResult grantResult = await store
                        .GetGrantAsync(configuration.OwnerUserId, agentId, grantId, cancellationToken)
                        .ConfigureAwait(false);
                    if (grantResult.Error == WorkspaceStoreError.StoreFailure)
                    {
                        return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                            .ConfigureAwait(false);
                    }

                    grant = grantResult.Grant;
                    if (grant is null)
                    {
                        WorkspaceGrantResult other = await store
                            .FindGrantForOwnerAsync(configuration.OwnerUserId, grantId, cancellationToken)
                            .ConfigureAwait(false);
                        if (other.Error == WorkspaceStoreError.StoreFailure)
                        {
                            return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                                .ConfigureAwait(false);
                        }

                        bool otherAgent = other.Grant is not null && other.Grant.AgentId != agentId;
                        return await FailAsync(
                            audit,
                            handle,
                            otherAgent ? "DeniedScope" : "DeniedNoGrant",
                            otherAgent
                                ? "The grant does not belong to this Agent."
                                : "No workspace grant matches this grant id.",
                            otherAgent ? 403 : 403).ConfigureAwait(false);
                    }

                    WorkspaceRootResult rootResult = await store
                        .GetRootAsync(configuration.OwnerUserId, grant.WorkspaceId, cancellationToken)
                        .ConfigureAwait(false);
                    if (rootResult.Error == WorkspaceStoreError.StoreFailure)
                    {
                        return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                            .ConfigureAwait(false);
                    }

                    if (rootResult.Root is null)
                    {
                        return await FailAsync(audit, handle, "DeniedNoGrant", "The workspace root was not found.", 403)
                            .ConfigureAwait(false);
                    }

                    WorkspaceRootRecord root = rootResult.Root;
                    if (root.RevokedAt is not null)
                    {
                        return await FailAsync(audit, handle, "DeniedRevoked", "The workspace root is revoked.", 403)
                            .ConfigureAwait(false);
                    }

                    var scope = new WorkspaceScope(
                        root.WorkspaceId,
                        root.RootPath,
                        root.AllowedPrefixes,
                        root.AllowedOperations);
                    WorkspaceRuntime runtime;
                    try
                    {
                        runtime = new WorkspaceRuntime(scope);
                    }
                    catch (ArgumentException)
                    {
                        return await FailAsync(audit, handle, "DeniedInvalid", "The workspace root configuration is invalid.", 403)
                            .ConfigureAwait(false);
                    }

                    if (root.State == WorkspaceState.Locked)
                    {
                        runtime.Lock();
                    }
                    else if (root.State == WorkspaceState.Offline)
                    {
                        runtime.GoOffline();
                    }

                    var runtimeGrant = new WorkspaceGrant(
                        grant.GrantId,
                        grant.OwnerUserId,
                        grant.AgentId,
                        grant.WorkspaceId,
                        grant.RelativePrefixes,
                        grant.Operations,
                        grant.IssuedAt,
                        grant.ExpiresAt,
                        grant.RevokedAt,
                        grant.Version);
                    WorkspaceAuthorization authorization = runtime.Authorize(
                        runtimeGrant,
                        new WorkspaceRequest(
                            configuration.OwnerUserId,
                            agentId,
                            RuntimeOperation(kind),
                            request.RelativePath!),
                        clock.GetUtcNow());
                    if (authorization.Decision != WorkspaceDecision.Allowed
                        || authorization.NormalizedPath is null)
                    {
                        return await FailAsync(
                            audit,
                            handle,
                            authorization.Decision.ToString(),
                            authorization.Reason,
                            403).ConfigureAwait(false);
                    }

                    string normalizedPath = authorization.NormalizedPath;
                    if (WorkspaceFileSystem.IsSecretPath(normalizedPath))
                    {
                        return await FailAsync(
                            audit,
                            handle,
                            "DeniedSecretFile",
                            "Secret-like workspace paths are not readable or writable.",
                            403).ConfigureAwait(false);
                    }

                    if (kind == WorkspaceOperationKind.Execute)
                    {
                        if (commandCatalog.IsEmpty)
                        {
                            return await FailAsync(
                                audit,
                                handle,
                                "WorkspaceExecutionUnavailable",
                                "No host-configured workspace command is available.",
                                409).ConfigureAwait(false);
                        }

                        if (request.Command is null
                            || !commandCatalog.TryGet(request.Command, out WorkspaceCommandDefinition? definition)
                            || definition is null)
                        {
                            return await FailAsync(
                                audit,
                                handle,
                                "WorkspaceCommandNotAllowed",
                                "The workspace command is not in the host allowlist.",
                                403).ConfigureAwait(false);
                        }

                        if (arguments.Count > 16
                            || arguments.Count > definition.AllowedArguments.Count
                            || arguments.Any(argument => !definition.AllowedArguments.Contains(argument, StringComparer.Ordinal)))
                        {
                            return await FailAsync(
                                audit,
                                handle,
                                "WorkspaceInvalidArguments",
                                "The workspace command arguments are not allowed.",
                                400).ConfigureAwait(false);
                        }

                        WorkspaceFileOutcome<WorkspaceExecuteResultDto> executed = await WorkspaceFileSystem
                            .ExecuteAsync(
                                root.WorkspaceId,
                                root.RootPath,
                                normalizedPath,
                                definition,
                                arguments,
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (executed.Error is not null || executed.Value is null)
                        {
                            return await FailErrorAsync(audit, handle, executed.Error!).ConfigureAwait(false);
                        }

                        if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                        {
                            return AuditUnavailable();
                        }

                        return Results.Ok(executed.Value);
                    }

                    if (kind == WorkspaceOperationKind.Write)
                    {
                        WorkspaceFileOutcome<WorkspaceWriteResultDto> written = WorkspaceFileSystem.Write(
                            root.WorkspaceId,
                            root.RootPath,
                            normalizedPath,
                            request.Content,
                            request.ExpectedSha256,
                            request.CreateOnly ?? false);
                        if (written.Error is not null || written.Value is null)
                        {
                            return await FailErrorAsync(audit, handle, written.Error!).ConfigureAwait(false);
                        }

                        if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                        {
                            return AuditUnavailable();
                        }

                        return Results.Ok(written.Value);
                    }

                    if (kind == WorkspaceOperationKind.List)
                    {
                        WorkspaceFileOutcome<WorkspaceListResultDto> listed = WorkspaceFileSystem.List(
                            root.WorkspaceId,
                            root.RootPath,
                            normalizedPath);
                        if (listed.Error is not null || listed.Value is null)
                        {
                            return await FailErrorAsync(audit, handle, listed.Error!).ConfigureAwait(false);
                        }

                        if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                        {
                            return AuditUnavailable();
                        }

                        return Results.Ok(listed.Value);
                    }

                    if (kind == WorkspaceOperationKind.Stat)
                    {
                        WorkspaceFileOutcome<WorkspaceStatResultDto> stat = WorkspaceFileSystem.Stat(
                            root.WorkspaceId,
                            root.RootPath,
                            normalizedPath);
                        if (stat.Error is not null || stat.Value is null)
                        {
                            return await FailErrorAsync(audit, handle, stat.Error!).ConfigureAwait(false);
                        }

                        if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                        {
                            return AuditUnavailable();
                        }

                        return Results.Ok(stat.Value);
                    }

                    WorkspaceFileOutcome<WorkspaceReadResultDto> read = WorkspaceFileSystem.Read(
                        root.WorkspaceId,
                        root.RootPath,
                        normalizedPath);
                    if (read.Error is not null || read.Value is null)
                    {
                        return await FailErrorAsync(audit, handle, read.Error!).ConfigureAwait(false);
                    }

                    if (!await CompleteAsync(audit, handle, cancellationToken).ConfigureAwait(false))
                    {
                        return AuditUnavailable();
                    }

                    return Results.Ok(read.Value);
                }
                catch (NpgsqlException)
                {
                    return await FailAsync(audit, handle, "StoreFailure", "The workspace store is unavailable.", 503)
                        .ConfigureAwait(false);
                }
            });
    }

    private static bool TryValidateOperationRequest(
        WorkspaceOperationRequest? request,
        out Guid grantId,
        out WorkspaceOperationKind kind,
        out IReadOnlyList<string> arguments)
    {
        grantId = Guid.Empty;
        kind = default;
        arguments = [];
        if (request is null
            || request.GrantId is not { } requestedGrant
            || requestedGrant == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Operation)
            || request.RelativePath is null
            || request.Arguments is { } rawArguments && rawArguments.Any(value => value is null))
        {
            return false;
        }

        string operation = request.Operation;
        if (!Enum.TryParse(operation, ignoreCase: false, out kind)
            || !Enum.IsDefined(kind)
            || int.TryParse(operation, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        grantId = requestedGrant;
        arguments = request.Arguments ?? [];
        return kind switch
        {
            WorkspaceOperationKind.Read
                or WorkspaceOperationKind.List
                or WorkspaceOperationKind.Stat =>
                request.Content is null
                && request.ExpectedSha256 is null
                && request.CreateOnly is null
                && request.Command is null
                && request.Arguments is null,
            WorkspaceOperationKind.Write =>
                request.Content is not null
                && request.Command is null
                && request.Arguments is null,
            WorkspaceOperationKind.Execute =>
                !string.IsNullOrWhiteSpace(request.Command)
                && request.Command.Length <= 64
                && request.Content is null
                && request.ExpectedSha256 is null
                && request.CreateOnly is null,
            _ => false,
        };
    }

    private static WorkspaceOperation RuntimeOperation(WorkspaceOperationKind kind) => kind switch
    {
        WorkspaceOperationKind.Write => WorkspaceOperation.Write,
        WorkspaceOperationKind.Execute => WorkspaceOperation.Execute,
        _ => WorkspaceOperation.Read,
    };

    private static string ActionFor(WorkspaceOperationKind kind) => kind switch
    {
        WorkspaceOperationKind.Read => "workspace.file.read",
        WorkspaceOperationKind.List => "workspace.file.list",
        WorkspaceOperationKind.Stat => "workspace.file.stat",
        WorkspaceOperationKind.Write => "workspace.file.write",
        _ => "workspace.command.execute",
    };

    private static bool TryParsePrefixes(
        IReadOnlyList<string>? values,
        out IReadOnlyList<string> prefixes)
    {
        prefixes = [];
        if (values is null || values.Count is < 1 or > 32)
        {
            return false;
        }

        var result = new List<string>(values.Count);
        foreach (string? value in values)
        {
            if (string.IsNullOrWhiteSpace(value)
                || value.Length > 512
                || value.Any(char.IsControl)
                || !WorkspaceRuntime.TryNormalizeRelative(value, out string normalized, out _)
                || normalized.Length == 0
                || normalized.Length > 512
                || result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            result.Add(normalized);
        }

        prefixes = result;
        return true;
    }

    private static bool TryParseOperations(
        IReadOnlyList<string>? values,
        out HashSet<WorkspaceOperation> operations)
    {
        operations = [];
        if (values is null || values.Count is < 1 or > 3)
        {
            return false;
        }

        foreach (string? value in values)
        {
            if (string.IsNullOrWhiteSpace(value)
                || int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || !Enum.TryParse(value, ignoreCase: false, out WorkspaceOperation operation)
                || !Enum.IsDefined(operation)
                || !operations.Add(operation))
            {
                return false;
            }
        }

        return operations.Count == values.Count;
    }

    private static bool TryParseState(string? value, out WorkspaceState state)
    {
        state = default;
        return !string.IsNullOrWhiteSpace(value)
            && !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            && Enum.TryParse(value, ignoreCase: false, out state)
            && Enum.IsDefined(state);
    }

    private static bool PrefixedInRoot(
        IReadOnlyList<string> grantPrefixes,
        IReadOnlyList<string> rootPrefixes) =>
        grantPrefixes.All(grantPrefix =>
            rootPrefixes.Any(rootPrefix =>
                string.Equals(rootPrefix, grantPrefix, StringComparison.OrdinalIgnoreCase)
                || grantPrefix.StartsWith(rootPrefix + "/", StringComparison.OrdinalIgnoreCase)));

    private static WorkspaceRootDto ToDto(WorkspaceRootRecord root) =>
        new(
            root.WorkspaceId,
            root.RootPath,
            root.AllowedPrefixes.ToArray(),
            root.AllowedOperations
                .OrderBy(operation => (int)operation)
                .Select(operation => operation.ToString())
                .ToArray(),
            root.State.ToString(),
            root.Version,
            root.CreatedAt,
            root.UpdatedAt,
            root.RevokedAt);

    private static WorkspaceGrantDto ToDto(WorkspaceGrantRecord grant) =>
        new(
            grant.GrantId,
            grant.WorkspaceId,
            grant.RelativePrefixes.ToArray(),
            grant.Operations
                .OrderBy(operation => (int)operation)
                .Select(operation => operation.ToString())
                .ToArray(),
            grant.IssuedAt,
            grant.ExpiresAt,
            grant.RevokedAt,
            grant.Version);

    private static async Task<IResult> StoreErrorAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        WorkspaceStoreError error)
    {
        string code = error switch
        {
            WorkspaceStoreError.VersionConflict => "VersionConflict",
            WorkspaceStoreError.NotFound => "NotFound",
            WorkspaceStoreError.Conflict => "Conflict",
            WorkspaceStoreError.StoreFailure => "StoreFailure",
            _ => "InvalidRequest",
        };
        int status = error switch
        {
            WorkspaceStoreError.VersionConflict => 409,
            WorkspaceStoreError.NotFound => 404,
            WorkspaceStoreError.Conflict => 409,
            WorkspaceStoreError.StoreFailure => 503,
            _ => 400,
        };
        string message = error switch
        {
            WorkspaceStoreError.VersionConflict => "The workspace version does not match expectedVersion.",
            WorkspaceStoreError.NotFound => "The workspace resource was not found.",
            WorkspaceStoreError.Conflict => "The workspace resource conflicts with its current state.",
            WorkspaceStoreError.StoreFailure => "The workspace store is unavailable.",
            _ => "The workspace request is invalid.",
        };
        await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
        return Results.Json(new ApiError(code, message), statusCode: status);
    }

    private static async Task<IResult> FailErrorAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        WorkspaceFileError error) =>
        await FailAsync(audit, handle, error.Code, error.Message, error.StatusCode).ConfigureAwait(false);

    private static async Task<IResult> FailAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        string code,
        string message,
        int status)
    {
        await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
        return Results.Json(new ApiError(code, message), statusCode: status);
    }

    private static async Task<bool> CompleteAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        CancellationToken cancellationToken)
    {
        try
        {
            await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (HostAuditUnavailableException)
        {
            return false;
        }
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        Guid? agentId,
        string category,
        string action,
        string? targetKind,
        string? targetId,
        string? resourcePrefix,
        string? toolClass,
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
                resourcePrefix,
                toolClass,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static async Task<IResult?> RequireManagementAsync(
        HttpContext context,
        HostConfiguration configuration,
        OwnerAuthService authService,
        CancellationToken cancellationToken) =>
        await HostManagementEndpoints.RequireManagementAsync(
            context,
            configuration,
            authService,
            cancellationToken).ConfigureAwait(false);

    private static async Task<IResult?> RequireAgentAsync(
        AgentControlService control,
        HostConfiguration configuration,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        (_, IResult? error) = await HostAgentGuard.RequireAsync(
            control,
            configuration.OwnerUserId,
            agentId,
            cancellationToken).ConfigureAwait(false);
        return error;
    }

    private static bool IsWorkspaceId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-');

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult NotFound(string message) =>
        Results.NotFound(new ApiError("NotFound", message));

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError(
                "AuditUnavailable",
                "The workspace request cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The workspace store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
