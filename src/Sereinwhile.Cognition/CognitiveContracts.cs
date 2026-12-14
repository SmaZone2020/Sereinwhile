namespace Sereinwhile.Cognition;

/// <summary>
/// The four logical worker boundaries from the architecture. They are not four
/// independent personalities: one Agent has one authoritative consciousness
/// writer, while the subconscious, dreaming and execution boundaries may only
/// submit proposals or validated results.
/// </summary>
public enum CognitiveWorkerRole
{
    Subconscious = 0,
    Consciousness = 1,
    Dreaming = 2,
    Execution = 3,
}

/// <summary>
/// Event kinds understood by the deterministic cognitive slice. A heartbeat is a
/// wake check with no user activity; a reflection due event is an offline trigger.
/// </summary>
public enum CognitiveEventKind
{
    UserMessage = 0,
    ExternalSignal = 1,
    Heartbeat = 2,
    ReflectionDue = 3,
}

/// <summary>
/// Bounded candidate actions. Rest is always eligible and never produces an
/// external side effect.
/// </summary>
public enum CognitiveAction
{
    Observe = 0,
    Explore = 1,
    Learn = 2,
    Continue = 3,
    Reflect = 4,
    Propose = 5,
    ExecuteAuthorized = 6,
    Communicate = 7,
    Wait = 8,
    Rest = 9,
}

/// <summary>
/// Subconscious wake outcome. Sleep means no cycle is started.
/// </summary>
public enum WakeDecisionKind
{
    Sleep = 0,
    Wake = 1,
}

/// <summary>
/// Typed outcome codes. <see cref="None"/> is the only success value.
/// </summary>
public enum CognitiveErrorCode
{
    None = 0,
    InvalidRequest,
    VersionConflict,
    ProposalRejected,
    WorkerNotAllowed,
    ActionNotExecutable,
    GrantMissing,
    GrantExpired,
    GrantScopeMismatch,
    ExecutionUnavailable,
    Cancelled,
}

/// <summary>
/// One event submitted to an Agent. The event id is idempotent per owner and
/// Agent; the summary is a short reference, never a hidden reasoning trace.
/// </summary>
public sealed record CognitiveEvent(
    string EventId,
    string OwnerUserId,
    Guid AgentId,
    CognitiveEventKind Kind,
    string Summary,
    DateTimeOffset OccurredAt);

/// <summary>
/// Immutable blackboard projection. Version is the optimistic write guard.
/// PendingReflections is a bounded count used by the dreaming boundary.
/// </summary>
public sealed record BlackboardState(
    string OwnerUserId,
    Guid AgentId,
    long Version,
    string? Focus,
    int PendingReflections,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Wake result with only reference-bearing evidence; no prompt or private
/// reasoning trace is stored.
/// </summary>
public sealed record WakeDecision(
    WakeDecisionKind Kind,
    string Reason,
    IReadOnlyList<string> EvidenceRefs)
{
    public static WakeDecision Sleep(string reason) =>
        new(WakeDecisionKind.Sleep, reason, Array.Empty<string>());

    public static WakeDecision Wake(string reason, IReadOnlyList<string> evidenceRefs) =>
        new(WakeDecisionKind.Wake, reason, evidenceRefs);
}

/// <summary>
/// A worker proposal. It is not a committed action: the kernel validates the
/// source role, version, fields and evidence before any mutation.
/// </summary>
public sealed record CognitiveProposal(
    string ProposalId,
    CognitiveWorkerRole Source,
    CognitiveAction Action,
    string Scope,
    string ExpectedOutcome,
    IReadOnlyList<string> EvidenceRefs,
    decimal EstimatedCost,
    decimal ResidualRisk,
    long ExpectedVersion);

/// <summary>
/// The durable action record committed by the kernel. Execution may only target
/// the latest committed action and must not mutate the blackboard.
/// </summary>
public sealed record ProposalCommit(
    string ProposalId,
    CognitiveAction Action,
    string Scope,
    string ExpectedOutcome,
    long Version,
    DateTimeOffset CommittedAt);

/// <summary>
/// One bounded cycle outcome. Rest is a real outcome without a committed action
/// and without a version change.
/// </summary>
public sealed record CycleResult(
    CognitiveErrorCode Error,
    CognitiveAction Decision,
    ProposalCommit? Commit,
    IReadOnlyList<CognitiveProposal> Rejected,
    long Version)
{
    public static CycleResult Rest(long version, IReadOnlyList<CognitiveProposal>? rejected = null) =>
        new(
            CognitiveErrorCode.None,
            CognitiveAction.Rest,
            null,
            rejected ?? Array.Empty<CognitiveProposal>(),
            version);
}

/// <summary>
/// Result of submitting one event. A duplicate event is acknowledged without
/// running another cycle.
/// </summary>
public sealed record EventProcessingResult(
    string EventId,
    bool Duplicate,
    WakeDecision Wake,
    CycleResult? Cycle,
    long Version);

/// <summary>
/// Event recording result used by the kernel. Duplicate events are idempotent and
/// return the current blackboard state.
/// </summary>
public sealed record EventRecordResult(bool Duplicate, BlackboardState State);

/// <summary>
/// Optimistic commit result. A version conflict leaves the stored state intact.
/// </summary>
public sealed record CommitResult(
    CognitiveErrorCode Error,
    ProposalCommit? Commit,
    BlackboardState State);

/// <summary>
/// Explicit grant for one execution action and scope. The worker checks the
/// action, scope and expiry against the trusted request time.
/// </summary>
public sealed record ExecutionGrant(
    string GrantId,
    CognitiveAction Action,
    string Scope,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Execution request assembled by the kernel after it verifies the latest
/// committed action. The worker receives no store reference.
/// </summary>
public sealed record ExecutionRequest(
    string OwnerUserId,
    Guid AgentId,
    ProposalCommit Commit,
    ExecutionGrant? Grant,
    DateTimeOffset Now);

/// <summary>
/// Execution boundary result. A null handler is an explicit
/// <see cref="CognitiveErrorCode.ExecutionUnavailable"/>; this slice never claims
/// an external action when no authorized handler is configured.
/// </summary>
public sealed record ExecutionResult(
    CognitiveErrorCode Error,
    string ReceiptId,
    string Detail)
{
    public bool Succeeded => Error == CognitiveErrorCode.None;
}

/// <summary>
/// Durable-store boundary for the cognitive kernel. The in-memory implementation
/// is the deterministic slice; persistence and leases belong to SW-0012.
/// </summary>
public interface ICognitiveStore
{
    ValueTask<EventRecordResult> RecordEventAsync(
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken);

    ValueTask<BlackboardState> ReadAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken);

    ValueTask<CommitResult> CommitAsync(
        string ownerUserId,
        Guid agentId,
        long expectedVersion,
        CognitiveProposal proposal,
        DateTimeOffset committedAt,
        CancellationToken cancellationToken);

    ValueTask<ProposalCommit?> ReadCommittedAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Subconscious boundary: wake or sleep only. It cannot commit or execute.
/// </summary>
public interface ISubconsciousWorker
{
    ValueTask<WakeDecision> ObserveAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Consciousness boundary: bounded candidate proposals including Rest. It cannot
/// commit or execute.
/// </summary>
public interface IConsciousnessWorker
{
    ValueTask<IReadOnlyList<CognitiveProposal>> ProposeAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Dreaming boundary: offline reflection proposals only. It cannot propose
/// external actions or mutate user data.
/// </summary>
public interface IDreamingWorker
{
    ValueTask<IReadOnlyList<CognitiveProposal>> ReflectAsync(
        BlackboardState state,
        CancellationToken cancellationToken);
}

/// <summary>
/// Execution boundary: validate an explicit grant and delegate to an authorized
/// handler. It receives no blackboard writer.
/// </summary>
public interface IExecutionWorker
{
    ValueTask<ExecutionResult> ExecuteAsync(
        ExecutionRequest request,
        CancellationToken cancellationToken);
}
