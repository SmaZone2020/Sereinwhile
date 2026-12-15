using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Evolution;
using Sereinwhile.Evolution.Postgres;

namespace Sereinwhile.Host;

internal static class HostEvolutionEndpoints
{
    private const int DefaultListLimit = 50;
    private const int MaximumListLimit = 100;

    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/evolution/proposals",
            async (
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                int boundedLimit = limit ?? DefaultListLimit;
                if (boundedLimit is < 1 or > MaximumListLimit)
                {
                    return Invalid("The evolution list limit is invalid.");
                }

                try
                {
                    IReadOnlyList<EvolutionProposal> proposals = await evolution.ListProposalsAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        boundedLimit,
                        cancellationToken);
                    return Results.Ok(new EvolutionProposalListDto(
                        proposals.Select(EvolutionDtoMapper.FromProposal).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/evolution/experiments",
            async (
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                int boundedLimit = limit ?? DefaultListLimit;
                if (boundedLimit is < 1 or > MaximumListLimit)
                {
                    return Invalid("The evolution list limit is invalid.");
                }

                try
                {
                    IReadOnlyList<LabExperiment> experiments = await evolution.ListExperimentsAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        boundedLimit,
                        cancellationToken);
                    return Results.Ok(new LabExperimentListDto(
                        experiments.Select(EvolutionDtoMapper.FromExperiment).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/proposals",
            async (
                Guid agentId,
                CreateEvolutionProposalRequest request,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null
                    || request.Title is null
                    || request.Rationale is null
                    || request.SourceHash is null
                    || !TryParseKind(request.Kind, out ProposalKind kind))
                {
                    return Invalid("The evolution proposal is invalid.");
                }

                try
                {
                    EvolutionResult result = await evolution.CreateProposalAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        request.ProposalId ?? Guid.NewGuid(),
                        kind,
                        request.Title,
                        request.Rationale,
                        request.SourceHash,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == EvolutionError.None
                        ? Results.Ok(EvolutionDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/evolution/proposals/{proposalId:guid}",
            async (
                Guid agentId,
                Guid proposalId,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    EvolutionProposal? proposal = await evolution.GetProposalAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        proposalId,
                        cancellationToken);
                    return proposal is null
                        ? Results.NotFound(new ApiError("NotFound", "The evolution proposal was not found."))
                        : Results.Ok(new EvolutionResponseDto(EvolutionDtoMapper.FromProposal(proposal), null));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/proposals/{proposalId:guid}/review",
            async (
                Guid agentId,
                Guid proposalId,
                ReviewEvolutionProposalRequest request,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                HostEventPublisher publisher,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null)
                {
                    return Invalid("The review request is invalid.");
                }

                try
                {
                    EvolutionResult result = await evolution.ReviewAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        proposalId,
                        configuration.OwnerUserId,
                        request.Approve,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    if (result.Error != EvolutionError.None)
                    {
                        return ErrorResult(result.Error);
                    }

                    if (result.Proposal is { } proposal)
                    {
                        await publisher.PublishAsync(
                            Guid.NewGuid(),
                            "evolution.reviewed",
                            agentId,
                            "Proposal",
                            request.Approve
                                ? "Evolution proposal approved"
                                : "Evolution proposal rejected",
                            $"Proposal {proposal.ProposalId:D} was {proposal.State} by the owner.",
                            [$"evolution:{proposal.ProposalId:D}"],
                            "evolution",
                            cancellationToken).ConfigureAwait(false);
                    }

                    return Results.Ok(EvolutionDtoMapper.FromResult(result));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/proposals/{proposalId:guid}/revoke",
            async (
                Guid agentId,
                Guid proposalId,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    EvolutionResult result = await evolution.RevokeAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        proposalId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == EvolutionError.None
                        ? Results.Ok(EvolutionDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/proposals/{proposalId:guid}/experiments",
            async (
                Guid agentId,
                Guid proposalId,
                StartLabExperimentRequest request,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null || request.Hypothesis is null)
                {
                    return Invalid("The lab experiment is invalid.");
                }

                try
                {
                    EvolutionResult result = await evolution.StartExperimentAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        request.ExperimentId ?? Guid.NewGuid(),
                        proposalId,
                        request.Hypothesis,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == EvolutionError.None
                        ? Results.Ok(EvolutionDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/evolution/experiments/{experimentId:guid}",
            async (
                Guid agentId,
                Guid experimentId,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    LabExperiment? experiment = await evolution.GetExperimentAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        experimentId,
                        cancellationToken);
                    return experiment is null
                        ? Results.NotFound(new ApiError("NotFound", "The lab experiment was not found."))
                        : Results.Ok(new EvolutionResponseDto(null, EvolutionDtoMapper.FromExperiment(experiment)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/experiments/{experimentId:guid}/complete",
            async (
                Guid agentId,
                Guid experimentId,
                CompleteLabExperimentRequest request,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null || request.Metrics is null)
                {
                    return Invalid("The lab experiment result is invalid.");
                }

                try
                {
                    EvolutionResult result = await evolution.CompleteExperimentAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        experimentId,
                        request.Metrics,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == EvolutionError.None
                        ? Results.Ok(EvolutionDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/evolution/experiments/{experimentId:guid}/abort",
            async (
                Guid agentId,
                Guid experimentId,
                AgentControlService control,
                PostgresEvolutionStore evolution,
                CancellationToken cancellationToken) =>
            {
                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    EvolutionResult result = await evolution.AbortExperimentAsync(
                        new EvolutionScope(configuration.OwnerUserId, agentId),
                        experimentId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == EvolutionError.None
                        ? Results.Ok(EvolutionDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });
    }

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

    private static bool TryParseKind(string? value, out ProposalKind kind)
    {
        kind = default;
        return value is not null
            && value.Length > 0
            && value.All(char.IsLetter)
            && Enum.TryParse(value, ignoreCase: false, out kind)
            && Enum.IsDefined(kind);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult ErrorResult(EvolutionError error) => error switch
    {
        EvolutionError.NotFound => Results.NotFound(
            new ApiError("NotFound", "The evolution resource was not found.")),
        EvolutionError.StateConflict or EvolutionError.NotApproved => Results.Conflict(
            new ApiError(error.ToString(), "The evolution operation conflicts with its current state.")),
        EvolutionError.Denied => Results.Json(
            new ApiError("Denied", "The evolution operation is denied."),
            statusCode: StatusCodes.Status403Forbidden),
        _ => Results.BadRequest(new ApiError("InvalidRequest", "The evolution request is invalid.")),
    };

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The evolution store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
