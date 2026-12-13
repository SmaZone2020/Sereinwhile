namespace Sereinwhile.Cognition;

/// <summary>
/// Deterministic optimistic store for the SW-0010 slice. It proves event
/// idempotency and version conflicts without pretending to be durable; SW-0012
/// replaces it with PostgreSQL leases and checkpoints.
/// </summary>
public sealed class InMemoryCognitiveStore : ICognitiveStore
{
    private readonly object _gate = new();
    private readonly Dictionary<AgentKey, AgentRecord> _records = [];
    private readonly TimeProvider _clock;

    public InMemoryCognitiveStore(
        TimeProvider? clock = null,
        IEnumerable<BlackboardState>? initialStates = null)
    {
        _clock = clock ?? TimeProvider.System;
        if (initialStates is null)
        {
            return;
        }

        foreach (BlackboardState state in initialStates)
        {
            ValidateState(state);
            var key = new AgentKey(state.OwnerUserId, state.AgentId);
            if (!_records.TryAdd(key, new AgentRecord(state)))
            {
                throw new ArgumentException(
                    "Initial cognitive states must be unique per owner and Agent.",
                    nameof(initialStates));
            }
        }
    }

    public ValueTask<EventRecordResult> RecordEventAsync(
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(cognitiveEvent);
        ValidateKey(cognitiveEvent.OwnerUserId, cognitiveEvent.AgentId);
        if (!IsIdentifier(cognitiveEvent.EventId))
        {
            throw new ArgumentException("The event id is required.", nameof(cognitiveEvent));
        }

        lock (_gate)
        {
            AgentRecord record = GetOrCreate(cognitiveEvent.OwnerUserId, cognitiveEvent.AgentId);
            bool duplicate = !record.EventIds.Add(cognitiveEvent.EventId);
            return ValueTask.FromResult(new EventRecordResult(duplicate, record.State));
        }
    }

    public ValueTask<BlackboardState> ReadAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(ownerUserId, agentId);
        lock (_gate)
        {
            return ValueTask.FromResult(GetOrCreate(ownerUserId, agentId).State);
        }
    }

    public ValueTask<CommitResult> CommitAsync(
        string ownerUserId,
        Guid agentId,
        long expectedVersion,
        CognitiveProposal proposal,
        DateTimeOffset committedAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proposal);
        ValidateKey(ownerUserId, agentId);

        lock (_gate)
        {
            AgentRecord record = GetOrCreate(ownerUserId, agentId);
            if (expectedVersion < 0
                || record.State.Version != expectedVersion
                || proposal.ExpectedVersion != expectedVersion)
            {
                return ValueTask.FromResult(new CommitResult(
                    CognitiveErrorCode.VersionConflict,
                    null,
                    record.State));
            }

            if (proposal.Action == CognitiveAction.Rest)
            {
                return ValueTask.FromResult(new CommitResult(
                    CognitiveErrorCode.ProposalRejected,
                    null,
                    record.State));
            }

            long nextVersion;
            try
            {
                nextVersion = checked(record.State.Version + 1);
            }
            catch (OverflowException)
            {
                return ValueTask.FromResult(new CommitResult(
                    CognitiveErrorCode.VersionConflict,
                    null,
                    record.State));
            }

            string? focus = proposal.Action is CognitiveAction.Observe
                or CognitiveAction.Explore
                or CognitiveAction.Learn
                or CognitiveAction.Continue
                or CognitiveAction.Propose
                ? proposal.Scope
                : record.State.Focus;
            BlackboardState next = record.State with
            {
                Version = nextVersion,
                Focus = focus,
                UpdatedAt = committedAt,
            };
            var commit = new ProposalCommit(
                proposal.ProposalId,
                proposal.Action,
                proposal.Scope,
                proposal.ExpectedOutcome,
                nextVersion,
                committedAt);
            record.State = next;
            record.Committed = commit;
            return ValueTask.FromResult(new CommitResult(
                CognitiveErrorCode.None,
                commit,
                next));
        }
    }

    public ValueTask<ProposalCommit?> ReadCommittedAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(ownerUserId, agentId);
        lock (_gate)
        {
            return ValueTask.FromResult(GetOrCreate(ownerUserId, agentId).Committed);
        }
    }

    private AgentRecord GetOrCreate(string ownerUserId, Guid agentId)
    {
        var key = new AgentKey(ownerUserId, agentId);
        if (_records.TryGetValue(key, out AgentRecord? existing))
        {
            return existing;
        }

        var initial = new BlackboardState(
            ownerUserId,
            agentId,
            Version: 0,
            Focus: null,
            PendingReflections: 0,
            UpdatedAt: _clock.GetUtcNow());
        var created = new AgentRecord(initial);
        _records.Add(key, created);
        return created;
    }

    private static void ValidateState(BlackboardState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ValidateKey(state.OwnerUserId, state.AgentId);
        if (state.Version < 0 || state.PendingReflections < 0)
        {
            throw new ArgumentException("Cognitive counters cannot be negative.", nameof(state));
        }
    }

    private static void ValidateKey(string ownerUserId, Guid agentId)
    {
        if (!IsIdentifier(ownerUserId))
        {
            throw new ArgumentException("A bounded owner id is required.", nameof(ownerUserId));
        }

        if (agentId == Guid.Empty)
        {
            throw new ArgumentException("An Agent id is required.", nameof(agentId));
        }
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private readonly record struct AgentKey(string OwnerUserId, Guid AgentId);

    private sealed class AgentRecord(BlackboardState state)
    {
        public BlackboardState State { get; set; } = state;

        public ProposalCommit? Committed { get; set; }

        public HashSet<string> EventIds { get; } = new(StringComparer.Ordinal);
    }
}
