using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Profile;
using Sereinwhile.Profile.Postgres;

namespace Sereinwhile.Host;

internal static class HostProfileEndpoints
{
    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/profile/persona",
            async (
                Guid agentId,
                AgentControlService control,
                PostgresProfileStore profiles,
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
                    PersonaState? state = await profiles.GetPersonaAsync(
                        new ProfileScope(configuration.OwnerUserId, agentId),
                        cancellationToken);
                    return Results.Ok(new PersonaResponseDto(
                        state is null ? null : ProfileDtoMapper.FromPersona(state)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/profile/persona",
            async (
                Guid agentId,
                SetPersonaRequest request,
                AgentControlService control,
                PostgresProfileStore profiles,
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
                    || request.Name is null
                    || request.Tone is null
                    || request.Instructions is null
                    || request.Instructions.Count > 32
                    || request.Instructions.Any(instruction => instruction is null
                        || instruction.Length > 8_000
                        || ContainsDisallowedControl(instruction))
                    || request.Instructions.Sum(instruction => instruction.Length) > 24_000
                    || (request.RequestedPermissions is not null
                        && request.RequestedPermissions.Any(permission => string.IsNullOrWhiteSpace(permission)
                            || permission.Length > 128
                            || permission.Any(char.IsControl))))
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "The persona request is invalid."));
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                HashSet<string> ownerPermissions = agent.Grants
                    .Where(grant => !grant.Revoked && grant.ExpiresAt > now)
                    .Select(grant => grant.Capability)
                    .ToHashSet(StringComparer.Ordinal);
                var persona = new Persona(
                    request.PersonaId ?? Guid.NewGuid(),
                    request.Name,
                    request.Tone,
                    request.Instructions.ToArray(),
                    (request.RequestedPermissions ?? Array.Empty<string>())
                        .ToHashSet(StringComparer.Ordinal));
                try
                {
                    ProfileResult result = await profiles.ReplacePersonaAsync(
                        new ProfileScope(configuration.OwnerUserId, agentId),
                        persona,
                        ownerPermissions,
                        configuration.OwnerUserId,
                        now,
                        cancellationToken);
                    if (result.Error != ProfileError.None || result.Persona is null)
                    {
                        return ErrorResult(result.Error);
                    }

                    return Results.Ok(ProfileDtoMapper.FromPersona(result.Persona));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/profile/facts",
            async (
                Guid agentId,
                AgentControlService control,
                PostgresProfileStore profiles,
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
                    IReadOnlyList<ProfileFact> facts = await profiles.ListFactsAsync(
                        new ProfileScope(configuration.OwnerUserId, agentId),
                        cancellationToken);
                    return Results.Ok(new ProfileFactListDto(
                        facts.Select(ProfileDtoMapper.FromFact).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/profile/facts/{key}",
            async (
                Guid agentId,
                string key,
                AgentControlService control,
                PostgresProfileStore profiles,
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
                    ProfileFact? fact = await profiles.GetFactAsync(
                        new ProfileScope(configuration.OwnerUserId, agentId),
                        key,
                        cancellationToken);
                    return Results.Ok(new ProfileFactResponseDto(
                        fact is null ? null : ProfileDtoMapper.FromFact(fact)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/profile/facts/{key}",
            async (
                Guid agentId,
                string key,
                SetProfileFactRequest request,
                AgentControlService control,
                PostgresProfileStore profiles,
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

                if (request is null || request.Value is null || request.Source is null)
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "The profile fact is invalid."));
                }

                try
                {
                    ProfileResult result = await profiles.SetFactAsync(
                        new ProfileScope(configuration.OwnerUserId, agentId),
                        key,
                        request.Value,
                        request.Source,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    if (result.Error != ProfileError.None || result.Fact is null)
                    {
                        return ErrorResult(result.Error);
                    }

                    return Results.Ok(ProfileDtoMapper.FromFact(result.Fact));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });
    }

    private static bool ContainsDisallowedControl(string value) =>
        value.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t'));

    private static IResult ErrorResult(ProfileError error) => error switch
    {
        ProfileError.Denied => Results.Json(
            new ApiError("Denied", "The persona requests a permission the owner did not grant."),
            statusCode: StatusCodes.Status403Forbidden),
        ProfileError.NotFound => Results.NotFound(
            new ApiError("NotFound", "The profile resource was not found.")),
        ProfileError.Duplicate => Results.Conflict(
            new ApiError("Duplicate", "The profile resource already exists.")),
        ProfileError.PluginDenied => Results.Json(
            new ApiError("PluginDenied", "The plugin request is denied."),
            statusCode: StatusCodes.Status403Forbidden),
        _ => Results.BadRequest(new ApiError("InvalidRequest", "The profile request is invalid.")),
    };

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The profile store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
