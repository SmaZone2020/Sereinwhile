namespace Sereinwhile.Tasks;

/// <summary>
/// A complete task aggregate: the immutable plan plus the mutable snapshot,
/// approval cards and the persistence version. The version is incremented by the
/// store on every committed mutation.
/// </summary>
public sealed record TaskStateRecord(
    TaskPlan Plan,
    TaskState State,
    int NextStepIndex,
    IReadOnlyList<TaskCheckpoint> Checkpoints,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ToolApproval> Approvals,
    long Version)
{
    public TaskSnapshot Snapshot() =>
        new(Plan.TaskId, State, NextStepIndex, Checkpoints, UpdatedAt);
}

/// <summary>
/// Durable task storage. A transaction holds an exclusive per-task lock for its
/// whole lifetime, so load-modify-save cannot interleave with another writer.
/// </summary>
public interface ITaskStore
{
    Task<ITaskStoreTransaction> BeginAsync(Guid taskId, CancellationToken cancellationToken);

    Task<Guid?> FindApprovalTaskIdAsync(Guid approvalId, CancellationToken cancellationToken);

    Task<IReadOnlyList<TaskStateRecord>> ListAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken);
}

public sealed record TaskRecordListResult(
    TaskError Error,
    IReadOnlyList<TaskStateRecord> Records);

public sealed record TaskRecordResult(
    TaskError Error,
    TaskStateRecord? Record = null,
    string? Detail = null);

public interface ITaskStoreTransaction : IAsyncDisposable
{
    Task<TaskStateRecord?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(TaskStateRecord record, CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Async facade over the deterministic <see cref="TaskRuntime"/>. Every mutation
/// runs inside one store transaction: load the aggregate, apply the existing
/// runtime transition, save and commit. Read-only calls never write.
/// </summary>
public sealed class DurableTaskService(ITaskStore store)
{
    public Task<TaskResult> CreateAsync(
        TaskPlan plan,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ExecuteAsync(
            plan.TaskId,
            (_, runtime) => runtime.Create(plan, now),
            cancellationToken);
    }

    public Task<TaskResult> StartAsync(
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            taskId,
            (_, runtime) => runtime.Start(taskId, now),
            cancellationToken);

    public Task<TaskResult> CheckpointAsync(
        Guid taskId,
        string stepId,
        string output,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            taskId,
            (_, runtime) => runtime.Checkpoint(taskId, stepId, output, now),
            cancellationToken);

    public Task<TaskResult> CancelAsync(
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            taskId,
            (_, runtime) => runtime.Cancel(taskId, now),
            cancellationToken);

    public Task<TaskResult> RequestApprovalAsync(
        Guid taskId,
        ToolScope scope,
        string reason,
        DateTimeOffset now,
        TimeSpan? lifetime,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ExecuteAsync(
            taskId,
            (_, runtime) => runtime.RequestApproval(taskId, scope, reason, now, lifetime),
            cancellationToken);
    }

    public Task<TaskResult> StartAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteOwnedAsync(
            taskId,
            ownerUserId,
            agentId,
            (_, runtime) => runtime.Start(taskId, now),
            cancellationToken);

    public Task<TaskResult> CheckpointAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        string stepId,
        string output,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteOwnedAsync(
            taskId,
            ownerUserId,
            agentId,
            (_, runtime) => runtime.Checkpoint(taskId, stepId, output, now),
            cancellationToken);

    public Task<TaskResult> CancelAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ExecuteOwnedAsync(
            taskId,
            ownerUserId,
            agentId,
            (_, runtime) => runtime.Cancel(taskId, now),
            cancellationToken);

    public Task<TaskResult> RequestApprovalAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        ToolScope scope,
        string reason,
        DateTimeOffset now,
        TimeSpan? lifetime,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ExecuteOwnedAsync(
            taskId,
            ownerUserId,
            agentId,
            (_, runtime) => runtime.RequestApproval(taskId, scope, reason, now, lifetime),
            cancellationToken);
    }

    public async Task<TaskResult> DecideAsync(
        Guid approvalId,
        ApprovalState decision,
        string actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Guid? taskId = await store.FindApprovalTaskIdAsync(approvalId, cancellationToken)
            .ConfigureAwait(false);
        if (taskId is null)
        {
            return new TaskResult(TaskError.NotFound, null, null, "approval not found");
        }

        return await ExecuteAsync(
                taskId.Value,
                (record, runtime) => record is not null
                    && !string.Equals(record.Plan.OwnerUserId, actor, StringComparison.Ordinal)
                    ? new TaskResult(TaskError.GrantDenied, record.Snapshot(), null, "actor is not the task owner")
                    : runtime.Decide(approvalId, decision, actor, now),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TaskResult> DecideAsync(
        Guid taskId,
        Guid approvalId,
        string ownerUserId,
        Guid agentId,
        ApprovalState decision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Guid? actualTaskId = await store.FindApprovalTaskIdAsync(approvalId, cancellationToken)
            .ConfigureAwait(false);
        if (actualTaskId != taskId)
        {
            return new TaskResult(TaskError.NotFound, null, null, "approval not found");
        }

        return await ExecuteOwnedAsync(
                taskId,
                ownerUserId,
                agentId,
                (_, runtime) => runtime.Decide(approvalId, decision, ownerUserId, now),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ToolDecision> AuthorizeToolAsync(
        Guid taskId,
        ToolScope scope,
        ToolGrant grant,
        Guid? approvalId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(grant);
        await using ITaskStoreTransaction transaction = await store.BeginAsync(taskId, cancellationToken)
            .ConfigureAwait(false);
        TaskStateRecord? record = await transaction.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return new ToolDecision(TaskError.NotFound, "task not found");
        }

        return TaskRuntime.Restore(record).AuthorizeTool(taskId, scope, grant, approvalId, now);
    }

    public async Task<TaskResult> GetAsync(
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using ITaskStoreTransaction transaction = await store.BeginAsync(taskId, cancellationToken)
            .ConfigureAwait(false);
        TaskStateRecord? record = await transaction.LoadAsync(cancellationToken).ConfigureAwait(false);
        return record is null
            ? new TaskResult(TaskError.NotFound, null, null, "task not found")
            : TaskRuntime.Restore(record).Get(taskId, now);
    }

    public async Task<TaskResult> GetAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using ITaskStoreTransaction transaction = await store.BeginAsync(taskId, cancellationToken)
            .ConfigureAwait(false);
        TaskStateRecord? record = await transaction.LoadAsync(cancellationToken).ConfigureAwait(false);
        return record is null || !Owns(record, ownerUserId, agentId)
            ? new TaskResult(TaskError.NotFound, null, null, "task not found")
            : TaskRuntime.Restore(record).Get(taskId, now);
    }

    public async Task<TaskRecordListResult> ListAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || limit is < 1 or > 100)
        {
            return new TaskRecordListResult(TaskError.InvalidRequest, Array.Empty<TaskStateRecord>());
        }

        IReadOnlyList<TaskStateRecord> records = await store
            .ListAsync(ownerUserId, agentId, limit, cancellationToken)
            .ConfigureAwait(false);
        return new TaskRecordListResult(TaskError.None, records);
    }

    public async Task<TaskRecordResult> GetRecordAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || taskId == Guid.Empty)
        {
            return new TaskRecordResult(TaskError.NotFound, null, "task not found");
        }

        await using ITaskStoreTransaction transaction = await store.BeginAsync(taskId, cancellationToken)
            .ConfigureAwait(false);
        TaskStateRecord? record = await transaction.LoadAsync(cancellationToken).ConfigureAwait(false);
        return record is null || !Owns(record, ownerUserId, agentId)
            ? new TaskRecordResult(TaskError.NotFound, null, "task not found")
            : new TaskRecordResult(TaskError.None, record);
    }

    private Task<TaskResult> ExecuteOwnedAsync(
        Guid taskId,
        string ownerUserId,
        Guid agentId,
        Func<TaskStateRecord?, TaskRuntime, TaskResult> apply,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            taskId,
            (record, runtime) => record is not null && !Owns(record, ownerUserId, agentId)
                ? new TaskResult(TaskError.NotFound, null, null, "task not found")
                : apply(record, runtime),
            cancellationToken);

    private static bool Owns(TaskStateRecord record, string ownerUserId, Guid agentId) =>
        string.Equals(record.Plan.OwnerUserId, ownerUserId, StringComparison.Ordinal)
        && record.Plan.AgentId == agentId;

    private async Task<TaskResult> ExecuteAsync(
        Guid taskId,
        Func<TaskStateRecord?, TaskRuntime, TaskResult> apply,
        CancellationToken cancellationToken)
    {
        await using ITaskStoreTransaction transaction = await store.BeginAsync(taskId, cancellationToken)
            .ConfigureAwait(false);
        TaskStateRecord? record = await transaction.LoadAsync(cancellationToken).ConfigureAwait(false);
        TaskRuntime runtime = record is null ? new TaskRuntime() : TaskRuntime.Restore(record);

        TaskResult result = apply(record, runtime);
        if (result.Error != TaskError.None)
        {
            return result;
        }

        await transaction.SaveAsync(runtime.Export((record?.Version ?? 0) + 1), cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }
}

/// <summary>
/// Process-local store used by deterministic fixtures and ephemeral callers.
/// Each transaction holds a per-task semaphore until disposal.
/// </summary>
public sealed class InMemoryTaskStore : ITaskStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, TaskStateRecord> _records = [];
    private readonly Dictionary<Guid, SemaphoreSlim> _locks = [];

    public async Task<ITaskStoreTransaction> BeginAsync(
        Guid taskId,
        CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;
        lock (_gate)
        {
            if (!_locks.TryGetValue(taskId, out gate!))
            {
                gate = new SemaphoreSlim(1, 1);
                _locks.Add(taskId, gate);
            }
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Transaction(this, taskId, gate);
    }

    public Task<Guid?> FindApprovalTaskIdAsync(Guid approvalId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            TaskStateRecord? record = _records.Values.FirstOrDefault(candidate =>
                candidate.Approvals.Any(approval => approval.ApprovalId == approvalId));
            return Task.FromResult(record is null ? null : (Guid?)record.Plan.TaskId);
        }
    }

    public Task<IReadOnlyList<TaskStateRecord>> ListAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId) || agentId == Guid.Empty || limit < 1)
        {
            return Task.FromResult<IReadOnlyList<TaskStateRecord>>(Array.Empty<TaskStateRecord>());
        }

        lock (_gate)
        {
            IReadOnlyList<TaskStateRecord> records = _records.Values
                .Where(record => string.Equals(record.Plan.OwnerUserId, ownerUserId, StringComparison.Ordinal)
                    && record.Plan.AgentId == agentId)
                .OrderByDescending(record => record.UpdatedAt)
                .ThenBy(record => record.Plan.TaskId)
                .Take(limit)
                .Select(record => record with
                {
                    Checkpoints = record.Checkpoints.ToArray(),
                    Approvals = record.Approvals.ToArray(),
                })
                .ToArray();
            return Task.FromResult(records);
        }
    }

    private TaskStateRecord? Read(Guid taskId)
    {
        lock (_gate)
        {
            return _records.TryGetValue(taskId, out TaskStateRecord? record)
                ? record with { Checkpoints = record.Checkpoints.ToArray(), Approvals = record.Approvals.ToArray() }
                : null;
        }
    }

    private void Write(TaskStateRecord record)
    {
        lock (_gate)
        {
            _records[record.Plan.TaskId] = record;
        }
    }

    private sealed class Transaction(InMemoryTaskStore store, Guid taskId, SemaphoreSlim gate) : ITaskStoreTransaction
    {
        // shortcut: in-memory transactions do not roll back; this store is fixture-only and the service saves only immediately before commit.
        private bool _disposed;

        public Task<TaskStateRecord?> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(store.Read(taskId));

        public Task SaveAsync(TaskStateRecord record, CancellationToken cancellationToken)
        {
            store.Write(record);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                gate.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
