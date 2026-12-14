namespace Sereinwhile.Scheduler;

/// <summary>
/// Durable wake states. A lease is a temporary ownership claim; completion or
/// release is the only way to settle the reserved budget.
/// </summary>
public enum SchedulerTaskState
{
    Pending = 0,
    Leased = 1,
    Completed = 2,
    Failed = 3,
}

/// <summary>
/// Typed scheduler outcomes. <see cref="None"/> is the only success value;
/// <see cref="NoWork"/> is a valid empty lease result.
/// </summary>
public enum SchedulerErrorCode
{
    None = 0,
    InvalidRequest,
    DuplicateWakeConflict,
    NoWork,
    TaskNotFound,
    LeaseConflict,
    LeaseExpired,
    AgentPaused,
    BudgetNotConfigured,
    BudgetExhausted,
    BudgetLimitBelowCommitted,
    StoreFailure,
}

/// <summary>
/// One idempotent wake request. The wake key is unique per owner and Agent; the
/// task id is stable for retries.
/// </summary>
public sealed record SchedulerTaskRequest(
    string OwnerUserId,
    Guid AgentId,
    Guid TaskId,
    string TaskKey,
    DateTimeOffset DueAt,
    string Reason,
    long CostUnits);

/// <summary>
/// Persisted wake. Version is the optimistic guard for lease and completion.
/// </summary>
public sealed record SchedulerTask(
    string OwnerUserId,
    Guid AgentId,
    Guid TaskId,
    string TaskKey,
    DateTimeOffset DueAt,
    string Reason,
    SchedulerTaskState State,
    string? LeaseOwner,
    DateTimeOffset? LeaseUntil,
    int Attempt,
    long CostUnits,
    long ReservedUnits,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// A live lease returned to one scheduler worker.
/// </summary>
public sealed record SchedulerLease(
    SchedulerTask Task,
    string LeaseOwner,
    DateTimeOffset LeaseUntil,
    long Version)
{
    public string OwnerUserId => Task.OwnerUserId;

    public Guid AgentId => Task.AgentId;

    public Guid TaskId => Task.TaskId;
}

/// <summary>
/// Durable checkpoint written with completion in the same transaction.
/// </summary>
public sealed record SchedulerCheckpoint(
    string OwnerUserId,
    Guid AgentId,
    Guid TaskId,
    string Payload,
    long Version,
    DateTimeOffset UpdatedAt);

public sealed record EnqueueResult(
    SchedulerErrorCode Error,
    SchedulerTask? Task,
    bool Duplicate);

public sealed record LeaseResult(
    SchedulerErrorCode Error,
    SchedulerLease? Lease);

public sealed record CompletionResult(
    SchedulerErrorCode Error,
    SchedulerCheckpoint? Checkpoint);

public sealed record SchedulerActionResult(SchedulerErrorCode Error);

public sealed record TaskReadResult(
    SchedulerErrorCode Error,
    SchedulerTask? Task,
    SchedulerCheckpoint? Checkpoint);

/// <summary>
/// Durable scheduler boundary. The PostgreSQL implementation owns lease
/// acquisition, budget reservation, completion and checkpoint in transactions.
/// </summary>
public interface ISchedulerStore
{
    ValueTask<EnqueueResult> EnqueueAsync(
        SchedulerTaskRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    ValueTask<LeaseResult> LeaseNextAsync(
        string ownerUserId,
        Guid agentId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken);

    ValueTask<CompletionResult> CompleteAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        string checkpointPayload,
        CancellationToken cancellationToken);

    ValueTask<SchedulerActionResult> ReleaseAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        TimeSpan retryDelay,
        CancellationToken cancellationToken);

    ValueTask<TaskReadResult> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid taskId,
        CancellationToken cancellationToken);

    ValueTask<SchedulerActionResult> ConfigureAgentAsync(
        string ownerUserId,
        Guid agentId,
        long budgetLimit,
        bool available,
        CancellationToken cancellationToken);

    ValueTask<SchedulerActionResult> SetPausedAsync(
        string ownerUserId,
        Guid agentId,
        bool paused,
        CancellationToken cancellationToken);
}
