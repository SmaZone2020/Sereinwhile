namespace Sereinwhile.Cognition;

/// <summary>
/// The authoritative commit boundary for one Agent. Workers only observe,
/// propose or validate; this class performs the optimistic commit and never calls
/// a model or an external tool.
/// </summary>
public sealed class CognitiveKernel
{
    private readonly ICognitiveStore _store;
    private readonly ISubconsciousWorker _subconscious;
    private readonly IConsciousnessWorker _consciousness;
    private readonly IDreamingWorker _dreaming;
    private readonly IExecutionWorker _execution;
    private readonly TimeProvider _clock;

    public CognitiveKernel(
        ICognitiveStore store,
        ISubconsciousWorker subconscious,
        IConsciousnessWorker consciousness,
        IDreamingWorker dreaming,
        IExecutionWorker execution,
        TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _subconscious = subconscious ?? throw new ArgumentNullException(nameof(subconscious));
        _consciousness = consciousness ?? throw new ArgumentNullException(nameof(consciousness));
        _dreaming = dreaming ?? throw new ArgumentNullException(nameof(dreaming));
        _execution = execution ?? throw new ArgumentNullException(nameof(execution));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Records an event idempotently. A sleeping subconscious starts no cycle; a
    /// waking one receives bounded proposals from consciousness and commits at
    /// most one non-Rest action.
    /// </summary>
    public async ValueTask<EventProcessingResult> SubmitEventAsync(
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken = default)
    {
        ValidateEvent(cognitiveEvent);
        EventRecordResult recorded = await _store
            .RecordEventAsync(cognitiveEvent, cancellationToken)
            .ConfigureAwait(false);
        if (recorded.Duplicate)
        {
            return new EventProcessingResult(
                cognitiveEvent.EventId,
                Duplicate: true,
                WakeDecision.Sleep("The event was already recorded."),
                Cycle: null,
                recorded.State.Version);
        }

        WakeDecision wake = await _subconscious
            .ObserveAsync(recorded.State, cognitiveEvent, cancellationToken)
            .ConfigureAwait(false);
        if (!IsValidWake(wake))
        {
            return new EventProcessingResult(
                cognitiveEvent.EventId,
                Duplicate: false,
                wake,
                new CycleResult(
                    CognitiveErrorCode.InvalidRequest,
                    CognitiveAction.Rest,
                    null,
                    Array.Empty<CognitiveProposal>(),
                    recorded.State.Version),
                recorded.State.Version);
        }

        if (wake.Kind == WakeDecisionKind.Sleep)
        {
            return new EventProcessingResult(
                cognitiveEvent.EventId,
                Duplicate: false,
                wake,
                Cycle: null,
                recorded.State.Version);
        }

        IReadOnlyList<CognitiveProposal>? proposals = await _consciousness
            .ProposeAsync(recorded.State, cognitiveEvent, cancellationToken)
            .ConfigureAwait(false);
        CycleResult cycle = await CommitProposalsCoreAsync(
                recorded.State,
                CognitiveWorkerRole.Consciousness,
                proposals,
                cancellationToken)
            .ConfigureAwait(false);
        return new EventProcessingResult(
            cognitiveEvent.EventId,
            Duplicate: false,
            wake,
            cycle,
            cycle.Version);
    }

    /// <summary>
    /// Runs one offline dreaming cycle. The dreaming worker may only propose
    /// reflection or proposal actions; empty output means Rest.
    /// </summary>
    public async ValueTask<CycleResult> RunDreamCycleAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(ownerUserId, agentId);
        BlackboardState state = await _store
            .ReadAsync(ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<CognitiveProposal>? proposals = await _dreaming
            .ReflectAsync(state, cancellationToken)
            .ConfigureAwait(false);
        return await CommitProposalsCoreAsync(
                state,
                CognitiveWorkerRole.Dreaming,
                proposals,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit proposal commit path used by the deterministic fixture and by a
    /// future scheduler. It is not a worker API and still enforces role, version
    /// and Rest rules.
    /// </summary>
    public async ValueTask<CycleResult> CommitProposalsAsync(
        string ownerUserId,
        Guid agentId,
        CognitiveWorkerRole source,
        IReadOnlyList<CognitiveProposal>? proposals,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(ownerUserId, agentId);
        BlackboardState state = await _store
            .ReadAsync(ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false);
        return await CommitProposalsCoreAsync(state, source, proposals, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Executes only the latest committed ExecuteAuthorized action. The worker
    /// receives no store reference, so it cannot mutate cognitive state.
    /// </summary>
    public async ValueTask<ExecutionResult> ExecuteAsync(
        string ownerUserId,
        Guid agentId,
        ProposalCommit commit,
        ExecutionGrant? grant,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(ownerUserId, agentId);
        ArgumentNullException.ThrowIfNull(commit);
        ProposalCommit? latest = await _store
            .ReadCommittedAsync(ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (latest is null
            || !string.Equals(latest.ProposalId, commit.ProposalId, StringComparison.Ordinal)
            || latest.Version != commit.Version
            || latest.Action != commit.Action
            || !string.Equals(latest.Scope, commit.Scope, StringComparison.Ordinal))
        {
            return new ExecutionResult(
                CognitiveErrorCode.ProposalRejected,
                string.Empty,
                "No matching committed action exists.");
        }

        if (latest.Action != CognitiveAction.ExecuteAuthorized)
        {
            return new ExecutionResult(
                CognitiveErrorCode.ActionNotExecutable,
                string.Empty,
                "Only an authorized execution proposal can enter the execution boundary.");
        }

        var request = new ExecutionRequest(
            ownerUserId,
            agentId,
            latest,
            grant,
            _clock.GetUtcNow());
        ExecutionResult? result = await _execution
            .ExecuteAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return result ?? new ExecutionResult(
            CognitiveErrorCode.ExecutionUnavailable,
            string.Empty,
            "The execution worker returned no result.");
    }

    private async ValueTask<CycleResult> CommitProposalsCoreAsync(
        BlackboardState state,
        CognitiveWorkerRole source,
        IReadOnlyList<CognitiveProposal>? proposals,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source is CognitiveWorkerRole.Subconscious or CognitiveWorkerRole.Execution)
        {
            return new CycleResult(
                CognitiveErrorCode.WorkerNotAllowed,
                CognitiveAction.Rest,
                null,
                Array.Empty<CognitiveProposal>(),
                state.Version);
        }

        if (proposals is null)
        {
            return new CycleResult(
                CognitiveErrorCode.InvalidRequest,
                CognitiveAction.Rest,
                null,
                Array.Empty<CognitiveProposal>(),
                state.Version);
        }

        if (proposals.Count == 0)
        {
            return CycleResult.Rest(state.Version);
        }

        foreach (CognitiveProposal proposal in proposals)
        {
            if (proposal.ExpectedVersion != state.Version)
            {
                return new CycleResult(
                    CognitiveErrorCode.VersionConflict,
                    CognitiveAction.Rest,
                    null,
                    Array.Empty<CognitiveProposal>(),
                    state.Version);
            }
        }

        var rejected = new List<CognitiveProposal>();
        var valid = new List<CognitiveProposal>();
        var proposalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (CognitiveProposal proposal in proposals)
        {
            if (!proposalIds.Add(proposal.ProposalId)
                || !ValidateProposal(proposal, source, state.Version))
            {
                rejected.Add(proposal);
                continue;
            }

            valid.Add(proposal);
        }

        if (valid.Count == 0)
        {
            return new CycleResult(
                CognitiveErrorCode.ProposalRejected,
                CognitiveAction.Rest,
                null,
                rejected,
                state.Version);
        }

        if (source == CognitiveWorkerRole.Consciousness
            && !valid.Exists(static proposal => proposal.Action == CognitiveAction.Rest))
        {
            return new CycleResult(
                CognitiveErrorCode.ProposalRejected,
                CognitiveAction.Rest,
                null,
                valid,
                state.Version);
        }

        CognitiveProposal best = Select(valid);
        foreach (CognitiveProposal proposal in valid)
        {
            if (!string.Equals(proposal.ProposalId, best.ProposalId, StringComparison.Ordinal))
            {
                rejected.Add(proposal);
            }
        }

        if (best.Action == CognitiveAction.Rest)
        {
            return new CycleResult(
                CognitiveErrorCode.None,
                CognitiveAction.Rest,
                null,
                rejected,
                state.Version);
        }

        CommitResult committed = await _store
            .CommitAsync(
                state.OwnerUserId,
                state.AgentId,
                state.Version,
                best,
                _clock.GetUtcNow(),
                cancellationToken)
            .ConfigureAwait(false);
        if (committed.Error != CognitiveErrorCode.None || committed.Commit is null)
        {
            return new CycleResult(
                committed.Error == CognitiveErrorCode.None
                    ? CognitiveErrorCode.VersionConflict
                    : committed.Error,
                CognitiveAction.Rest,
                null,
                rejected,
                committed.State.Version);
        }

        return new CycleResult(
            CognitiveErrorCode.None,
            best.Action,
            committed.Commit,
            rejected,
            committed.Commit.Version);
    }

    private static CognitiveProposal Select(IReadOnlyList<CognitiveProposal> proposals) =>
        proposals
            .OrderByDescending(static proposal => Rank(proposal.Action))
            .ThenBy(static proposal => proposal.EstimatedCost)
            .ThenBy(static proposal => proposal.ProposalId, StringComparer.Ordinal)
            .First();

    private static int Rank(CognitiveAction action) => action switch
    {
        CognitiveAction.Continue => 6,
        CognitiveAction.Learn => 5,
        CognitiveAction.Observe => 4,
        CognitiveAction.Explore => 3,
        CognitiveAction.Propose => 2,
        CognitiveAction.Communicate => 1,
        CognitiveAction.ExecuteAuthorized => 1,
        CognitiveAction.Reflect => 1,
        CognitiveAction.Wait => 0,
        CognitiveAction.Rest => 0,
        _ => -1,
    };

    private static bool ValidateProposal(
        CognitiveProposal proposal,
        CognitiveWorkerRole source,
        long version)
    {
        if (proposal.Source != source
            || !IsActionAllowed(source, proposal.Action)
            || proposal.ExpectedVersion != version
            || !IsBoundedText(proposal.ProposalId, 128)
            || !IsBoundedText(proposal.Scope, 512)
            || !IsBoundedText(proposal.ExpectedOutcome, 2_000)
            || proposal.EstimatedCost < 0
            || proposal.ResidualRisk < 0
            || proposal.ResidualRisk > 1
            || proposal.EvidenceRefs is null
            || proposal.EvidenceRefs.Count > 16)
        {
            return false;
        }

        foreach (string evidence in proposal.EvidenceRefs)
        {
            if (!IsBoundedText(evidence, 256))
            {
                return false;
            }
        }

        return proposal.Action == CognitiveAction.Rest || proposal.EvidenceRefs.Count > 0;
    }

    private static bool IsActionAllowed(CognitiveWorkerRole source, CognitiveAction action) =>
        source switch
        {
            CognitiveWorkerRole.Consciousness => Enum.IsDefined(action),
            CognitiveWorkerRole.Dreaming => action is CognitiveAction.Reflect
                or CognitiveAction.Propose,
            _ => false,
        };

    private static bool IsValidWake(WakeDecision? wake) =>
        wake is not null
        && IsBoundedText(wake.Reason, 512)
        && wake.EvidenceRefs is not null
        && wake.EvidenceRefs.Count <= 16
        && (wake.Kind != WakeDecisionKind.Wake || wake.EvidenceRefs.Count > 0);

    private static void ValidateEvent(CognitiveEvent cognitiveEvent)
    {
        ArgumentNullException.ThrowIfNull(cognitiveEvent);
        ValidateKey(cognitiveEvent.OwnerUserId, cognitiveEvent.AgentId);
        if (!IsBoundedText(cognitiveEvent.EventId, 128)
            || !IsBoundedText(cognitiveEvent.Summary, 2_000)
            || cognitiveEvent.OccurredAt == default)
        {
            throw new ArgumentException("The cognitive event is invalid.", nameof(cognitiveEvent));
        }
    }

    private static void ValidateKey(string ownerUserId, Guid agentId)
    {
        if (!IsBoundedText(ownerUserId, 128))
        {
            throw new ArgumentException("A bounded owner id is required.", nameof(ownerUserId));
        }

        if (agentId == Guid.Empty)
        {
            throw new ArgumentException("An Agent id is required.", nameof(agentId));
        }
    }

    private static bool IsBoundedText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
}
