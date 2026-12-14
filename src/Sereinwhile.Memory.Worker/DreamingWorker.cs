using System.Text.Json;
using Sereinwhile.Scheduler;

namespace Sereinwhile.Memory.Worker;

public enum DreamingWorkerError
{
    None = 0,
    InvalidRequest,
    NoWork,
    LeaseFailed,
    AgentMismatch,
    TaskMismatch,
    SchedulerFailed,
}

public sealed record DreamingWorkerOptions(
    string OwnerUserId,
    Guid AgentId,
    string LeaseOwner,
    TimeSpan LeaseDuration,
    TimeSpan RetryDelay,
    DreamingOptions? Dreaming = null);

public sealed record DreamingWorkerResult(
    DreamingWorkerError Error,
    DreamingRun? Run,
    SchedulerTask? Task,
    SchedulerCheckpoint? Checkpoint,
    string? Detail = null);

/// <summary>
/// One deterministic Dreaming pass over the durable scheduler. It leases one
/// task for the owner/Agent, accepts only a <c>dreaming</c> or
/// <c>dreaming:*</c> key, runs <see cref="DreamingEngine"/> against the memory
/// store and completes with a bounded JSON checkpoint. A mismatched task is
/// released, never executed. Lease expiry remains the recovery path for a
/// crash; this class does not run a background loop.
/// </summary>
public sealed class DreamingWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async ValueTask<DreamingWorkerResult> RunOnceAsync(
        ISchedulerStore scheduler,
        IMemoryStore memory,
        DreamingWorkerOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(options);

        if (!IsIdentifier(options.OwnerUserId)
            || options.AgentId == Guid.Empty
            || !IsIdentifier(options.LeaseOwner)
            || options.LeaseDuration < TimeSpan.FromSeconds(1)
            || options.LeaseDuration > TimeSpan.FromHours(1)
            || options.RetryDelay < TimeSpan.Zero
            || options.RetryDelay > TimeSpan.FromHours(1)
            || now == default)
        {
            return new DreamingWorkerResult(
                DreamingWorkerError.InvalidRequest,
                null,
                null,
                null,
                "invalid worker options");
        }

        LeaseResult lease = await scheduler.LeaseNextAsync(
            options.OwnerUserId,
            options.AgentId,
            options.LeaseOwner,
            now,
            options.LeaseDuration,
            cancellationToken).ConfigureAwait(false);
        if (lease.Error == SchedulerErrorCode.NoWork)
        {
            return new DreamingWorkerResult(DreamingWorkerError.NoWork, null, null, null);
        }

        if (lease.Error != SchedulerErrorCode.None || lease.Lease is null)
        {
            return new DreamingWorkerResult(
                DreamingWorkerError.LeaseFailed,
                null,
                null,
                null,
                lease.Error.ToString());
        }

        SchedulerLease leased = lease.Lease;
        if (!string.Equals(leased.OwnerUserId, options.OwnerUserId, StringComparison.Ordinal)
            || leased.AgentId != options.AgentId)
        {
            SchedulerActionResult released = await scheduler.ReleaseAsync(
                leased,
                now,
                options.RetryDelay,
                cancellationToken).ConfigureAwait(false);
            return new DreamingWorkerResult(
                DreamingWorkerError.AgentMismatch,
                null,
                leased.Task,
                null,
                released.Error.ToString());
        }

        if (!IsDreamingTask(leased.Task.TaskKey))
        {
            SchedulerActionResult released = await scheduler.ReleaseAsync(
                leased,
                now,
                options.RetryDelay,
                cancellationToken).ConfigureAwait(false);
            return new DreamingWorkerResult(
                DreamingWorkerError.TaskMismatch,
                null,
                leased.Task,
                null,
                released.Error.ToString());
        }

        DreamingRun run = await new DreamingEngine().ConsolidateAsync(
            memory,
            options.OwnerUserId,
            options.AgentId,
            now,
            options.Dreaming,
            cancellationToken).ConfigureAwait(false);

        string payload = JsonSerializer.Serialize(
            new { considered = run.Considered, created = run.Created, skipped = run.Skipped },
            JsonOptions);
        CompletionResult completion = await scheduler.CompleteAsync(
            leased,
            now,
            payload,
            cancellationToken).ConfigureAwait(false);
        if (completion.Error != SchedulerErrorCode.None || completion.Checkpoint is null)
        {
            return new DreamingWorkerResult(
                DreamingWorkerError.SchedulerFailed,
                run,
                leased.Task,
                null,
                completion.Error.ToString());
        }

        return new DreamingWorkerResult(
            DreamingWorkerError.None,
            run,
            leased.Task,
            completion.Checkpoint);
    }

    private static bool IsDreamingTask(string taskKey) =>
        string.Equals(taskKey, "dreaming", StringComparison.Ordinal)
        || taskKey.StartsWith("dreaming:", StringComparison.Ordinal);

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
