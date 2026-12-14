namespace Sereinwhile.Tasks;

public enum TaskState
{
    Created = 0,
    Running,
    Completed,
    Cancelled,
}

public enum ToolClass
{
    ReadOnly = 0,
    Mutating,
    External,
}

public enum ApprovalState
{
    Pending = 0,
    Approved,
    Rejected,
    Revoked,
}

public sealed record TaskStep(string StepId, string Description);

public sealed record TaskPlan(
    Guid TaskId,
    string OwnerUserId,
    Guid AgentId,
    string Title,
    IReadOnlyList<TaskStep> Steps,
    DateTimeOffset Deadline,
    int MaxCheckpoints);

public sealed record TaskCheckpoint(string StepId, string Output, DateTimeOffset At);

public sealed record TaskSnapshot(
    Guid TaskId,
    TaskState State,
    int NextStepIndex,
    IReadOnlyList<TaskCheckpoint> Checkpoints,
    DateTimeOffset UpdatedAt);

public sealed record ToolScope(string ToolName, string Resource, ToolClass Class);

public sealed record ToolGrant(
    Guid GrantId,
    string OwnerUserId,
    Guid AgentId,
    string ToolName,
    string ResourcePrefix,
    ToolClass Class,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    long Version);

/// <summary>
/// The approval card exposes the exact proposed tool/resource/class scope. It
/// never contains a credential or an execution result.
/// </summary>
public sealed record ToolApproval(
    Guid ApprovalId,
    Guid TaskId,
    ToolScope Scope,
    string Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    ApprovalState State,
    string? DecidedBy,
    DateTimeOffset? DecidedAt);

public enum TaskError
{
    None = 0,
    InvalidRequest,
    NotFound,
    InvalidState,
    CheckpointLimit,
    DuplicateCheckpoint,
    StepMismatch,
    Expired,
    GrantDenied,
    ApprovalRequired,
    ApprovalExpired,
    ApprovalDecided,
    ScopeMismatch,
}

public sealed record TaskResult(
    TaskError Error,
    TaskSnapshot? Snapshot = null,
    ToolApproval? Approval = null,
    string? Detail = null);

public sealed record ToolDecision(TaskError Error, string Detail);
