using System.Collections.Concurrent;
using Npgsql;
using Sereinwhile.Cognition;
using Sereinwhile.Cognition.Postgres;
using Sereinwhile.ControlPlane;
using Sereinwhile.Memory;
using Sereinwhile.Motivation;

namespace Sereinwhile.Host;

/// <summary>
/// Deterministic motivation-gated consciousness worker. It wraps the rule-based
/// candidate generator and lets <see cref="MotivationSelector"/> pick at most one
/// candidate plus Rest. Motivation snapshots are process-local and reset on Host
/// restart; they never call a model or an external service.
/// </summary>
public sealed class HostMotivatedConsciousnessWorker : IConsciousnessWorker
{
    private readonly RuleBasedConsciousnessWorker _candidates = new();
    private readonly MotivationEngine _engine = new();
    private readonly MotivationSelector _selector = new();
    private readonly ConcurrentDictionary<(string OwnerUserId, Guid AgentId), MotivationSnapshot> _snapshots = new();

    public async ValueTask<IReadOnlyList<CognitiveProposal>> ProposeAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(cognitiveEvent);
        IReadOnlyList<CognitiveProposal> proposals = await _candidates
            .ProposeAsync(state, cognitiveEvent, cancellationToken)
            .ConfigureAwait(false);

        DateTimeOffset now = cognitiveEvent.OccurredAt;
        MotivationSnapshot snapshot = _snapshots.AddOrUpdate(
            (state.OwnerUserId, state.AgentId),
            key => CreateSnapshot(key.OwnerUserId, key.AgentId, now),
            (_, existing) => _engine.Advance(existing, now < existing.UpdatedAt ? existing.UpdatedAt : now));

        var assessments = new List<MotivationAssessment>(proposals.Count);
        CognitiveProposal? rest = null;
        foreach (CognitiveProposal proposal in proposals)
        {
            if (proposal.Action == CognitiveAction.Rest)
            {
                rest = proposal;
                continue;
            }

            assessments.Add(new MotivationAssessment(
                proposal,
                SemanticScores(proposal.Action),
                HardDenied: proposal.Action == CognitiveAction.ExecuteAuthorized,
                ContinuesResearch: proposal.Action is CognitiveAction.Explore
                    or CognitiveAction.Learn
                    or CognitiveAction.Observe,
                Redundancy: 0));
        }

        MotivationDecision decision = _selector.Select(snapshot, assessments);
        if (decision.Kind == MotivationDecisionKind.Action && decision.Selected is not null)
        {
            return rest is null
                ? [decision.Selected.Proposal]
                : [decision.Selected.Proposal, rest];
        }

        return rest is null ? Array.Empty<CognitiveProposal>() : [rest];
    }

    private MotivationSnapshot CreateSnapshot(string ownerUserId, Guid agentId, DateTimeOffset now)
    {
        var drives = Enum.GetValues<MotivationDrive>()
            .Select(drive => new MotivationDriveState(
                drive,
                Weight: 1.0,
                Baseline: 0.5,
                Level: 0.9,
                GrowthPerHour: 0.05,
                DecayPerHour: 0.1,
                Saturation: 1.0,
                SatisfactionFactor: 0.5))
            .ToArray();
        return _engine.CreateInitialSnapshot(ownerUserId, agentId, now, drives);
    }

    private static IReadOnlyDictionary<MotivationDrive, double> SemanticScores(CognitiveAction action)
    {
        double score = action switch
        {
            CognitiveAction.Learn => 0.9,
            CognitiveAction.Continue => 0.8,
            CognitiveAction.Propose => 0.7,
            CognitiveAction.Reflect => 0.7,
            CognitiveAction.Explore => 0.6,
            CognitiveAction.Observe => 0.5,
            CognitiveAction.Communicate => 0.4,
            CognitiveAction.Wait => 0.1,
            _ => 0.0,
        };
        return Enum.GetValues<MotivationDrive>()
            .ToDictionary(drive => drive, _ => score);
    }
}

/// <summary>
/// Opt-in local cognitive reflection loop. On each interval it lists the owner's
/// available Agents, submits one deterministic ReflectionDue event per Agent to
/// the durable cognitive kernel, and consolidates memory after a committed
/// Learn/Reflect action. Paused or revoked Agents are skipped. It never calls a
/// model, a tool or an external network service.
/// </summary>
public sealed class CognitiveHostedService : BackgroundService
{
    private readonly CognitiveKernel _kernel;
    private readonly IMemoryStore _memory;
    private readonly AgentControlService _control;
    private readonly PostgresAutonomyStore _autonomy;
    private readonly HostModelCognitionRunner _modelCognition;
    private readonly HostConfiguration _configuration;
    private readonly ILogger<CognitiveHostedService> _logger;
    private readonly DreamingEngine _dreaming = new();

    public CognitiveHostedService(
        CognitiveKernel kernel,
        IMemoryStore memory,
        AgentControlService control,
        PostgresAutonomyStore autonomy,
        HostModelCognitionRunner modelCognition,
        HostConfiguration configuration,
        ILogger<CognitiveHostedService> logger)
    {
        _kernel = kernel;
        _memory = memory;
        _control = control;
        _autonomy = autonomy;
        _modelCognition = modelCognition;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int interval = _configuration.CognitiveIntervalSeconds ?? 300;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(interval));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunPassAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (NpgsqlException)
            {
                _logger.LogWarning("Cognitive pass skipped because cognitive or memory storage is unavailable.");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunPassAsync(CancellationToken cancellationToken)
    {
        AgentListResult agents = await _control.ListAgentsAsync(
            _configuration.OwnerUserId,
            cancellationToken).ConfigureAwait(false);
        if (!agents.Succeeded)
        {
            _logger.LogWarning(
                "Cognitive pass skipped because the Agent roster is unavailable ({Error}).",
                agents.Error);
            return;
        }

        foreach (AgentSnapshot agent in agents.Agents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (agent.Status != AgentStatus.Available)
            {
                continue;
            }

            AgentAutonomyState autonomy = await _autonomy
                .GetAsync(_configuration.OwnerUserId, agent.AgentId, cancellationToken)
                .ConfigureAwait(false);
            if (!autonomy.Settings.Cognitive && !autonomy.Settings.ModelCognition)
            {
                continue;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (autonomy.Settings.ModelCognition)
            {
                await _modelCognition
                    .RunOnceAsync(agent, now, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            var cognitiveEvent = new CognitiveEvent(
                $"reflection-{now.ToUnixTimeSeconds()}-{agent.AgentId:N}",
                _configuration.OwnerUserId,
                agent.AgentId,
                CognitiveEventKind.ReflectionDue,
                "Scheduled reflection.",
                now);
            EventProcessingResult processed = await _kernel
                .SubmitEventAsync(cognitiveEvent, cancellationToken)
                .ConfigureAwait(false);
            if (processed.Duplicate || processed.Cycle is null)
            {
                continue;
            }

            CycleResult cycle = processed.Cycle;
            if (cycle.Error != CognitiveErrorCode.None)
            {
                _logger.LogWarning(
                    "Cognitive cycle ended for Agent {AgentId} ({Error}).",
                    agent.AgentId,
                    cycle.Error);
                continue;
            }

            if (cycle.Commit?.Action is not (CognitiveAction.Learn or CognitiveAction.Reflect))
            {
                continue;
            }

            DreamingRun run = await _dreaming.ConsolidateAsync(
                _memory,
                _configuration.OwnerUserId,
                agent.AgentId,
                now,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (run.Created > 0)
            {
                _logger.LogInformation(
                    "Cognitive reflection for Agent {AgentId}: considered {Considered}, created {Created}, skipped {Skipped}.",
                    agent.AgentId,
                    run.Considered,
                    run.Created,
                    run.Skipped);
            }
        }
    }
}

public sealed record CognitiveCommitDto(
    string ProposalId,
    string Action,
    string Scope,
    string ExpectedOutcome,
    long Version,
    DateTimeOffset CommittedAt);

public sealed record CognitiveStatusDto(
    long Version,
    string? Focus,
    int PendingReflections,
    DateTimeOffset UpdatedAt,
    CognitiveCommitDto? Committed);

internal static class HostCognitionEndpoints
{
    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/cognition",
            async (
                Guid agentId,
                AgentControlService control,
                ICognitiveStore store,
                PostgresMotivationStore motivationStore,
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
                    BlackboardState state = await store.ReadAsync(
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken);
                    ProposalCommit? commit = await store.ReadCommittedAsync(
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken);
                    MotivationStateRecord? motivation = await motivationStore
                        .GetAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new CognitiveStatusDto(
                        state.Version,
                        state.Focus,
                        motivation?.PendingReflections ?? state.PendingReflections,
                        state.UpdatedAt,
                        commit is null
                            ? null
                            : new CognitiveCommitDto(
                                commit.ProposalId,
                                commit.Action.ToString(),
                                commit.Scope,
                                commit.ExpectedOutcome,
                                commit.Version,
                                commit.CommittedAt)));
                }
                catch (NpgsqlException)
                {
                    return Results.Json(
                        new ApiError("StoreFailure", "The cognitive store is unavailable."),
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });
    }
}
