using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

/// <summary>
/// Durable per-Agent autonomy opt-ins. Every flag defaults to false; an absent
/// row is the same as all-off with version zero. Paused and revoked Agents may
/// still store settings, while every loop independently checks Agent status.
/// </summary>
public sealed record AgentAutonomySettings(
    bool Dreaming,
    bool Cognitive,
    bool ModelCognition,
    bool Radar,
    bool WorldWatch,
    bool ToolCalling = false,
    bool MemoryExtraction = false)
{
    public static AgentAutonomySettings AllOff { get; } = new(
        Dreaming: false,
        Cognitive: false,
        ModelCognition: false,
        Radar: false,
        WorldWatch: false,
        ToolCalling: false,
        MemoryExtraction: false);
}

public sealed record AgentAutonomyState(
    AgentAutonomySettings Settings,
    long Version,
    DateTimeOffset? UpdatedAt);

public enum AutonomyUpdateError
{
    None = 0,
    VersionConflict,
    StoreFailure,
}

public sealed record AutonomyUpdateResult(
    AutonomyUpdateError Error,
    AgentAutonomyState? State);

public sealed class PostgresAutonomyStore
{
    private readonly string _connectionString;

    public PostgresAutonomyStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task<AgentAutonomyState> GetAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(ownerUserId, agentId);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT dreaming, cognitive, model_cognition, radar, world_watch,
                   tool_calling, memory_extraction, version, updated_at
            FROM sereinwhile.agent_autonomy_setting
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new AgentAutonomyState(AgentAutonomySettings.AllOff, 0, null);
        }

        return new AgentAutonomyState(
            new AgentAutonomySettings(
                reader.GetBoolean(0),
                reader.GetBoolean(1),
                reader.GetBoolean(2),
                reader.GetBoolean(3),
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                reader.GetBoolean(6)),
            reader.GetInt64(7),
            new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)));
    }

    public async Task<AutonomyUpdateResult> UpdateAsync(
        string ownerUserId,
        Guid agentId,
        long expectedVersion,
        AgentAutonomySettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(ownerUserId, agentId);
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);
            if (expectedVersion == 0)
            {
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.agent_autonomy_setting (
                        owner_user_id, agent_id, dreaming, cognitive, model_cognition, radar, world_watch,
                        tool_calling, memory_extraction, version, created_at, updated_at)
                    VALUES (@owner, @agent, @dreaming, @cognitive, @model, @radar, @world,
                            @toolCalling, @memoryExtraction, 1, @now, @now)
                    ON CONFLICT (owner_user_id, agent_id) DO NOTHING
                    """,
                    connection,
                    transaction);
                AddSettingsParameters(insert, ownerUserId, agentId, settings);
                AddTimestamp(insert, "now", now);
                int inserted = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                if (inserted == 0)
                {
                    return new AutonomyUpdateResult(AutonomyUpdateError.VersionConflict, null);
                }

                return new AutonomyUpdateResult(
                    AutonomyUpdateError.None,
                    new AgentAutonomyState(settings, 1, now));
            }

            await using (var update = new NpgsqlCommand(
                """
                UPDATE sereinwhile.agent_autonomy_setting
                SET dreaming = @dreaming,
                    cognitive = @cognitive,
                    model_cognition = @model,
                    radar = @radar,
                    world_watch = @world,
                    tool_calling = @toolCalling,
                    memory_extraction = @memoryExtraction,
                    version = version + 1,
                    updated_at = @now
                WHERE owner_user_id = @owner AND agent_id = @agent AND version = @expectedVersion
                RETURNING version, updated_at
                """,
                connection,
                transaction))
            {
                AddSettingsParameters(update, ownerUserId, agentId, settings);
                update.Parameters.AddWithValue("expectedVersion", expectedVersion);
                AddTimestamp(update, "now", now);
                await using NpgsqlDataReader reader = await update.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    await reader.DisposeAsync().ConfigureAwait(false);
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return new AutonomyUpdateResult(AutonomyUpdateError.VersionConflict, null);
                }

                long version = reader.GetInt64(0);
                DateTimeOffset updatedAt = new(DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc));
                await reader.DisposeAsync().ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new AutonomyUpdateResult(
                    AutonomyUpdateError.None,
                    new AgentAutonomyState(settings, version, updatedAt));
            }
        }
        catch (NpgsqlException)
        {
            return new AutonomyUpdateResult(AutonomyUpdateError.StoreFailure, null);
        }
    }

    private static void AddSettingsParameters(
        NpgsqlCommand command,
        string ownerUserId,
        Guid agentId,
        AgentAutonomySettings settings)
    {
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("dreaming", settings.Dreaming);
        command.Parameters.AddWithValue("cognitive", settings.Cognitive);
        command.Parameters.AddWithValue("model", settings.ModelCognition);
        command.Parameters.AddWithValue("radar", settings.Radar);
        command.Parameters.AddWithValue("world", settings.WorldWatch);
        command.Parameters.AddWithValue("toolCalling", settings.ToolCalling);
        command.Parameters.AddWithValue("memoryExtraction", settings.MemoryExtraction);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static void ValidateKey(string ownerUserId, Guid agentId)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId) || ownerUserId.Length > 128 || agentId == Guid.Empty)
        {
            throw new ArgumentException("A valid owner and Agent id are required.");
        }
    }
}

public sealed record ModelCognitionPrerequisites(
    bool ProviderRouteReady,
    bool ModelGrantActive,
    bool BudgetAllocated)
{
    public bool Ready => ProviderRouteReady && ModelGrantActive && BudgetAllocated;
}

public enum ModelCognitionPrerequisiteError
{
    None = 0,
    ProviderNotReady,
    ModelGrantMissing,
    BudgetAllocationMissing,
    ModelCognitionRequired,
}

public static class AutonomyPrerequisites
{
    public static ModelCognitionPrerequisites Evaluate(
        AgentSnapshot agent,
        HostConfiguration configuration,
        IProviderRouteResolver routes,
        IProviderSecretResolver secrets,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(secrets);

        ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(configuration, secrets);
        bool providerReady = readiness.Ready
            && routes.TryResolve(agent.Model, out ModelProviderRoute? route)
            && route is not null;

        ResourceScope requestScope = ResourceScope.ForScope(configuration.ScopeId);
        bool grantActive = agent.PolicyVersion == configuration.PolicyVersion
            && agent.Grants.Any(grant =>
                !grant.Revoked
                && grant.ExpiresAt > now
                && string.Equals(grant.Capability, configuration.Capability, StringComparison.Ordinal)
                && string.Equals(grant.Operation, configuration.Operation, StringComparison.Ordinal)
                && string.Equals(grant.Purpose, configuration.Purpose, StringComparison.Ordinal)
                && grant.ApprovalMode == ApprovalMode.PreApproved
                && grant.Scope.Covers(requestScope));
        bool budgetAllocated = agent.Budgets.Any(budget =>
            budget.Category == BudgetCategory.UserInteraction && budget.LimitUnits > 0);
        return new ModelCognitionPrerequisites(providerReady, grantActive, budgetAllocated);
    }

    public static ModelCognitionPrerequisiteError FirstMissing(ModelCognitionPrerequisites prerequisites)
    {
        ArgumentNullException.ThrowIfNull(prerequisites);
        if (!prerequisites.ProviderRouteReady)
        {
            return ModelCognitionPrerequisiteError.ProviderNotReady;
        }

        if (!prerequisites.ModelGrantActive)
        {
            return ModelCognitionPrerequisiteError.ModelGrantMissing;
        }

        if (!prerequisites.BudgetAllocated)
        {
            return ModelCognitionPrerequisiteError.BudgetAllocationMissing;
        }

        return ModelCognitionPrerequisiteError.None;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AutonomySettingsRequest(
    bool? Dreaming,
    bool? Cognitive,
    bool? ModelCognition,
    bool? Radar,
    bool? WorldWatch,
    bool? ToolCalling = null,
    bool? MemoryExtraction = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateAutonomyRequest(
    long? ExpectedVersion,
    AutonomySettingsRequest? Settings);

public sealed record AutonomySettingsDto(
    bool Dreaming,
    bool Cognitive,
    bool ModelCognition,
    bool Radar,
    bool WorldWatch,
    bool ToolCalling,
    bool MemoryExtraction);

public sealed record AutonomyPrerequisitesDto(
    bool ProviderRouteReady,
    bool ModelGrantActive,
    bool BudgetAllocated,
    bool Ready);

public sealed record AutonomyStateDto(
    Guid AgentId,
    string Status,
    long Version,
    AutonomySettingsDto Settings,
    DateTimeOffset? UpdatedAt,
    AutonomyPrerequisitesDto ModelCognitionPrerequisites);

internal static class HostAutonomyEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/autonomy",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresAutonomyStore store,
                IProviderRouteResolver routes,
                IProviderSecretResolver secrets,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await HostManagementEndpoints.RequireManagementAsync(
                        context,
                        configuration,
                        authService,
                        cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken).ConfigureAwait(false);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    AgentAutonomyState state = await store
                        .GetAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(ToDto(agent, state, routes, secrets, configuration, clock.GetUtcNow()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/autonomy",
            async (
                HttpContext context,
                Guid agentId,
                UpdateAutonomyRequest request,
                AgentControlService control,
                PostgresAutonomyStore store,
                IProviderRouteResolver routes,
                IProviderSecretResolver secrets,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await HostManagementEndpoints.RequireManagementAsync(
                        context,
                        configuration,
                        authService,
                        cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken).ConfigureAwait(false);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (!TryReadRequest(request, out long expectedVersion, out AgentAutonomySettings settings))
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "The autonomy settings request is invalid."));
                }

                HostAuditHandle? handle = await BeginAuditAsync(audit, agentId, cancellationToken)
                    .ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                DateTimeOffset now = clock.GetUtcNow();
                ModelCognitionPrerequisites prerequisites = AutonomyPrerequisites.Evaluate(
                    agent,
                    configuration,
                    routes,
                    secrets,
                    now);
                if (settings.ToolCalling && !settings.ModelCognition)
                {
                    await audit.CompleteBestEffortAsync(
                        handle,
                        "Failed",
                        ModelCognitionPrerequisiteError.ModelCognitionRequired.ToString()).ConfigureAwait(false);
                    return PrerequisiteFailure(ModelCognitionPrerequisiteError.ModelCognitionRequired);
                }

                if (settings.ModelCognition || settings.ToolCalling || settings.MemoryExtraction)
                {
                    ModelCognitionPrerequisiteError missing = AutonomyPrerequisites.FirstMissing(prerequisites);
                    if (missing != ModelCognitionPrerequisiteError.None)
                    {
                        await audit.CompleteBestEffortAsync(handle, "Failed", missing.ToString())
                            .ConfigureAwait(false);
                        return PrerequisiteFailure(missing);
                    }
                }

                AutonomyUpdateResult updated = await store
                    .UpdateAsync(
                        configuration.OwnerUserId,
                        agentId,
                        expectedVersion,
                        settings,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (updated.Error != AutonomyUpdateError.None || updated.State is null)
                {
                    string code = updated.Error == AutonomyUpdateError.VersionConflict
                        ? "VersionConflict"
                        : "StoreFailure";
                    await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
                    return updated.Error switch
                    {
                        AutonomyUpdateError.VersionConflict => Results.Conflict(
                            new ApiError("VersionConflict", "The autonomy settings version does not match expectedVersion.")),
                        _ => StoreUnavailable(),
                    };
                }

                try
                {
                    await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (HostAuditUnavailableException)
                {
                    return AuditUnavailable();
                }

                return Results.Ok(ToDto(agent, updated.State, routes, secrets, configuration, now));
            });
    }

    private static bool TryReadRequest(
        UpdateAutonomyRequest? request,
        out long expectedVersion,
        out AgentAutonomySettings settings)
    {
        expectedVersion = 0;
        settings = AgentAutonomySettings.AllOff;
        if (request is null
            || request.ExpectedVersion is not { } version
            || version < 0
            || request.Settings is not { } flags
            || flags.Dreaming is not { } dreaming
            || flags.Cognitive is not { } cognitive
            || flags.ModelCognition is not { } model
            || flags.Radar is not { } radar
            || flags.WorldWatch is not { } world)
        {
            return false;
        }

        expectedVersion = version;
        settings = new AgentAutonomySettings(
            dreaming,
            cognitive,
            model,
            radar,
            world,
            flags.ToolCalling ?? false,
            flags.MemoryExtraction ?? false);
        return true;
    }

    private static AutonomyStateDto ToDto(
        AgentSnapshot agent,
        AgentAutonomyState state,
        IProviderRouteResolver routes,
        IProviderSecretResolver secrets,
        HostConfiguration configuration,
        DateTimeOffset now)
    {
        ModelCognitionPrerequisites prerequisites = AutonomyPrerequisites.Evaluate(
            agent,
            configuration,
            routes,
            secrets,
            now);
        return new AutonomyStateDto(
            agent.AgentId,
            agent.Status.ToString(),
            state.Version,
            new AutonomySettingsDto(
                state.Settings.Dreaming,
                state.Settings.Cognitive,
                state.Settings.ModelCognition,
                state.Settings.Radar,
                state.Settings.WorldWatch,
                state.Settings.ToolCalling,
                state.Settings.MemoryExtraction),
            state.UpdatedAt,
            new AutonomyPrerequisitesDto(
                prerequisites.ProviderRouteReady,
                prerequisites.ModelGrantActive,
                prerequisites.BudgetAllocated,
                prerequisites.Ready));
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await audit.BeginRequiredAsync(
                agentId,
                "management",
                "autonomy.update",
                "agent",
                agentId.ToString("D", CultureInfo.InvariantCulture),
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static IResult PrerequisiteFailure(ModelCognitionPrerequisiteError error) => error switch
    {
        ModelCognitionPrerequisiteError.ProviderNotReady => Results.Conflict(new ApiError(
            "ProviderNotReady",
            "The Host provider route is not ready for this Agent; configure it in the Host environment and restart.")),
        ModelCognitionPrerequisiteError.ModelGrantMissing => Results.Conflict(new ApiError(
            "ModelGrantMissing",
            "Model cognition requires an active matching model grant.")),
        ModelCognitionPrerequisiteError.BudgetAllocationMissing => Results.Conflict(new ApiError(
            "BudgetAllocationMissing",
            "Model cognition requires a positive hard user-interaction budget allocation.")),
        ModelCognitionPrerequisiteError.ModelCognitionRequired => Results.Conflict(new ApiError(
            "ModelCognitionRequired",
            "Tool calling requires model cognition to be enabled for this Agent.")),
        _ => Results.BadRequest(new ApiError("InvalidRequest", "The autonomy settings request is invalid.")),
    };

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError(
                "AuditUnavailable",
                "The autonomy update cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The autonomy settings store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
