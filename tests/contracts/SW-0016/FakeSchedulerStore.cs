using Sereinwhile.Scheduler;

namespace SW0016.MemoryChecks;

/// <summary>
/// Deterministic in-memory scheduler used to verify the Dreaming worker's lease,
/// completion and release behavior without a database.
/// </summary>
internal sealed class FakeSchedulerStore : ISchedulerStore
{
    private readonly Queue<SchedulerTask> _pending = new();
    private readonly Dictionary<Guid, SchedulerTask> _tasks = [];

    public int ReleaseCount { get; private set; }

    public string? LastCheckpointPayload { get; private set; }

    public Guid? LastCompletedTaskId { get; private set; }

    public SchedulerTask Enqueue(string taskKey, string owner, Guid agentId, DateTimeOffset now)
    {
        var task = new SchedulerTask(
            owner,
            agentId,
            Guid.NewGuid(),
            taskKey,
            now,
            "worker fixture",
            SchedulerTaskState.Pending,
            null,
            null,
            0,
            0,
            0,
            1,
            now,
            now);
        _pending.Enqueue(task);
        _tasks[task.TaskId] = task;
        return task;
    }

    public ValueTask<EnqueueResult> EnqueueAsync(
        SchedulerTaskRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SchedulerTask task = Enqueue(request.TaskKey, request.OwnerUserId, request.AgentId, now);
        return ValueTask.FromResult(new EnqueueResult(SchedulerErrorCode.None, task, false));
    }

    public ValueTask<LeaseResult> LeaseNextAsync(
        string ownerUserId,
        Guid agentId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_pending.Count == 0)
        {
            return ValueTask.FromResult(new LeaseResult(SchedulerErrorCode.NoWork, null));
        }

        SchedulerTask task = _pending.Dequeue();
        var lease = new SchedulerLease(task, leaseOwner, now + leaseDuration, task.Version);
        return ValueTask.FromResult(new LeaseResult(SchedulerErrorCode.None, lease));
    }

    public ValueTask<CompletionResult> CompleteAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        string checkpointPayload,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_tasks.ContainsKey(lease.TaskId))
        {
            return ValueTask.FromResult(new CompletionResult(SchedulerErrorCode.TaskNotFound, null));
        }

        LastCheckpointPayload = checkpointPayload;
        LastCompletedTaskId = lease.TaskId;
        var checkpoint = new SchedulerCheckpoint(
            lease.OwnerUserId,
            lease.AgentId,
            lease.TaskId,
            checkpointPayload,
            lease.Version + 1,
            now);
        return ValueTask.FromResult(new CompletionResult(SchedulerErrorCode.None, checkpoint));
    }

    public ValueTask<SchedulerActionResult> ReleaseAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReleaseCount++;
        return ValueTask.FromResult(new SchedulerActionResult(SchedulerErrorCode.None));
    }

    public ValueTask<TaskReadResult> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(
            _tasks.TryGetValue(taskId, out SchedulerTask? task)
                ? new TaskReadResult(SchedulerErrorCode.None, task, null)
                : new TaskReadResult(SchedulerErrorCode.TaskNotFound, null, null));
    }

    public ValueTask<SchedulerActionResult> ConfigureAgentAsync(
        string ownerUserId,
        Guid agentId,
        long budgetLimit,
        bool available,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new SchedulerActionResult(SchedulerErrorCode.None));
    }

    public ValueTask<SchedulerActionResult> SetPausedAsync(
        string ownerUserId,
        Guid agentId,
        bool paused,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new SchedulerActionResult(SchedulerErrorCode.None));
    }
}
