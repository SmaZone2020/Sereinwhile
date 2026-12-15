using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.WorldModel;
using Sereinwhile.WorldModel.Postgres;

namespace Sereinwhile.Host;

internal static class HostWorldEndpoints
{
    private const int MaximumListedProjects = 100;

    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/world/projects",
            async (
                Guid agentId,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    IReadOnlyList<string> projects = await world.ListProjectsAsync(
                        configuration.OwnerUserId,
                        agentId,
                        MaximumListedProjects,
                        cancellationToken);
                    return Results.Ok(new WorldProjectListDto(projects));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/world/claims",
            async (
                Guid agentId,
                string? projectId,
                string? subject,
                string? predicate,
                DateTimeOffset? at,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (!IsProjectId(projectId))
                {
                    return Invalid("A valid projectId is required.");
                }

                try
                {
                    IReadOnlyList<WorldClaim> claims = await world.RecallAsync(
                        new WorldScope(configuration.OwnerUserId, agentId, projectId!),
                        at ?? DateTimeOffset.UtcNow,
                        subject,
                        predicate,
                        cancellationToken);
                    return Results.Ok(new WorldRecallDto(
                        claims.Select(WorldDtoMapper.FromClaim).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/world/claims",
            async (
                Guid agentId,
                RememberWorldClaimRequest request,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null
                    || !IsProjectId(request.ProjectId)
                    || request.Subject is null
                    || request.Predicate is null
                    || request.Value is null
                    || request.SourceKind is null
                    || request.SourceReference is null
                    || request.SourceHash is null
                    || !IsHash(request.SourceHash))
                {
                    return Invalid("The world claim is invalid.");
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                var claim = new WorldClaim(
                    request.ClaimId ?? Guid.NewGuid(),
                    new WorldScope(configuration.OwnerUserId, agentId, request.ProjectId),
                    request.Subject,
                    request.Predicate,
                    request.Value,
                    request.ValidFrom ?? now,
                    request.ValidUntil,
                    new WorldSource(
                        request.SourceKind,
                        request.SourceReference,
                        request.SourceHash,
                        request.SourceObservedAt ?? now),
                    ClaimStatus.Active,
                    request.DerivedFrom ?? Array.Empty<Guid>(),
                    Version: 1,
                    CreatedAt: now);
                try
                {
                    WorldResult result = await world.RememberAsync(claim, now, cancellationToken);
                    return result.Error switch
                    {
                        WorldError.None => Results.Ok(WorldDtoMapper.FromResult(result)),
                        WorldError.Conflict => Results.Conflict(WorldDtoMapper.FromResult(result)),
                        WorldError.Duplicate => Results.Conflict(WorldDtoMapper.FromResult(result)),
                        _ => Invalid(result.Detail ?? "The world claim is invalid."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/world/claims/{claimId:guid}",
            async (
                Guid agentId,
                Guid claimId,
                string? projectId,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (!IsProjectId(projectId))
                {
                    return Invalid("A valid projectId is required.");
                }

                try
                {
                    WorldClaim? claim = await world.GetAsync(
                        claimId,
                        new WorldScope(configuration.OwnerUserId, agentId, projectId!),
                        cancellationToken);
                    return claim is null
                        ? Results.NotFound(new ApiError("NotFound", "The world claim was not found."))
                        : Results.Ok(WorldDtoMapper.FromClaim(claim));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/world/claims/{claimId:guid}/supersede",
            async (
                Guid agentId,
                Guid claimId,
                WorldProjectRequest request,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null || !IsProjectId(request.ProjectId))
                {
                    return Invalid("A valid projectId is required.");
                }

                try
                {
                    WorldResult result = await world.SupersedeAsync(
                        claimId,
                        new WorldScope(configuration.OwnerUserId, agentId, request.ProjectId),
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error switch
                    {
                        WorldError.None => Results.Ok(WorldDtoMapper.FromResult(result)),
                        WorldError.NotFound => Results.NotFound(
                            new ApiError("NotFound", "The world claim was not found.")),
                        _ => Invalid(result.Detail ?? "The world claim cannot be superseded."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/world/claims/{claimId:guid}/delete",
            async (
                Guid agentId,
                Guid claimId,
                WorldProjectRequest request,
                AgentControlService control,
                PostgresWorldStore world,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null || !IsProjectId(request.ProjectId))
                {
                    return Invalid("A valid projectId is required.");
                }

                try
                {
                    WorldResult result = await world.DeleteAsync(
                        claimId,
                        new WorldScope(configuration.OwnerUserId, agentId, request.ProjectId),
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error switch
                    {
                        WorldError.None => Results.NoContent(),
                        WorldError.NotFound => Results.NotFound(
                            new ApiError("NotFound", "The world claim was not found.")),
                        _ => Invalid(result.Detail ?? "The world claim cannot be deleted."),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });
    }

    private static bool IsProjectId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && !value.Any(character => char.IsControl(character));

    private static bool IsHash(string value) =>
        value.Length is >= 32 and <= 128 && value.All(char.IsAsciiHexDigit);

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The world model store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
