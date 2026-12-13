using Sereinwhile.Scheduler;

namespace SW0012.SchedulerChecks;

internal static class SchedulerChecks
{
    private const string Owner = "owner-scheduler";
    private static readonly Guid AgentId = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000012");
    private static readonly Guid TaskOne = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000013");
    private static readonly Guid TaskTwo = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000014");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T04:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task RunSeedAsync(PostgresSchedulerStore store)
    {
        SchedulerActionResult configured = await store
            .ConfigureAgentAsync(Owner, AgentId, budgetLimit: 10, available: true, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, configured.Error, "The scheduler agent is configured.");

        SchedulerTaskRequest firstRequest = Request(TaskOne, "wake-one", Now.AddSeconds(-1), "first", cost: 6);
        EnqueueResult first = await store.EnqueueAsync(firstRequest, Now, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, first.Error, "The first wake is enqueued.");
        Check.True(first.Duplicate == false, "The first wake is new.");
        EnqueueResult duplicate = await store.EnqueueAsync(firstRequest, Now, CancellationToken.None)
            .ConfigureAwait(false);
        Check.True(duplicate.Duplicate, "The same wake key is idempotent.");
        EnqueueResult conflict = await store.EnqueueAsync(
                Request(TaskOne, "wake-one", Now.AddSeconds(-1), "changed", cost: 6),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(
            SchedulerErrorCode.DuplicateWakeConflict,
            conflict.Error,
            "A changed payload on the same wake key conflicts.");

        LeaseResult lease = await store.LeaseNextAsync(
                Owner,
                AgentId,
                "worker-a",
                Now,
                TimeSpan.FromHours(1),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, lease.Error, "The due wake is leased.");
        Check.True(lease.Lease is not null, "The lease is present.");
        Check.Equal(TaskOne, lease.Lease!.TaskId, "The first task is leased.");
        Check.Equal(1, lease.Lease.Task.Attempt, "The first lease is attempt 1.");
        LeaseResult secondLease = await store.LeaseNextAsync(
                Owner,
                AgentId,
                "worker-b",
                Now,
                TimeSpan.FromHours(1),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.NoWork, secondLease.Error, "A leased wake cannot be leased twice.");

        EnqueueResult second = await store.EnqueueAsync(
                Request(TaskTwo, "wake-two", Now.AddSeconds(-1), "second", cost: 4),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, second.Error, "The second wake is enqueued.");

        SchedulerActionResult paused = await store
            .SetPausedAsync(Owner, AgentId, paused: true, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, paused.Error, "The scheduler agent can be paused.");
        LeaseResult pausedLease = await store.LeaseNextAsync(
                Owner,
                AgentId,
                "worker-a",
                Now,
                TimeSpan.FromHours(1),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.AgentPaused, pausedLease.Error, "A paused agent cannot lease work.");
        await store.SetPausedAsync(Owner, AgentId, paused: false, CancellationToken.None).ConfigureAwait(false);

        SchedulerActionResult reduced = await store
            .ConfigureAgentAsync(Owner, AgentId, budgetLimit: 6, available: true, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, reduced.Error, "The limit can be reduced to the committed amount.");
        LeaseResult exhausted = await store.LeaseNextAsync(
                Owner,
                AgentId,
                "worker-a",
                Now,
                TimeSpan.FromHours(1),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(
            SchedulerErrorCode.BudgetExhausted,
            exhausted.Error,
            "A lease cannot exceed the hard scheduler budget.");
        await store.ConfigureAgentAsync(Owner, AgentId, budgetLimit: 10, available: true, CancellationToken.None)
            .ConfigureAwait(false);

        CompletionResult completed = await store.CompleteAsync(
                lease.Lease,
                Now.AddMinutes(1),
                "checkpoint-one",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, completed.Error, "The first task completes.");
        Check.True(completed.Checkpoint is not null, "The completion writes a checkpoint.");
        TaskReadResult readOne = await store.ReadAsync(Owner, AgentId, TaskOne, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerTaskState.Completed, readOne.Task?.State, "The first task is completed.");
        Check.Equal("checkpoint-one", readOne.Checkpoint?.Payload, "The first checkpoint is durable.");

        LeaseResult[] concurrent = await Task.WhenAll(
                store.LeaseNextAsync(Owner, AgentId, "worker-a", Now.AddMinutes(2), TimeSpan.FromSeconds(1), CancellationToken.None).AsTask(),
                store.LeaseNextAsync(Owner, AgentId, "worker-b", Now.AddMinutes(2), TimeSpan.FromSeconds(1), CancellationToken.None).AsTask())
            .ConfigureAwait(false);
        LeaseResult winner = concurrent.Single(result => result.Error == SchedulerErrorCode.None);
        LeaseResult loser = concurrent.Single(result => result.Error != SchedulerErrorCode.None);
        Check.Equal(TaskTwo, winner.Lease!.TaskId, "The second task is leased once.");
        Check.Equal(SchedulerErrorCode.NoWork, loser.Error, "The duplicate lease finds no work.");
        Check.Equal(1, winner.Lease.Task.Attempt, "The second task lease is attempt 1.");
    }

    public static async Task RunRestartAsync(PostgresSchedulerStore store)
    {
        TaskReadResult first = await store.ReadAsync(Owner, AgentId, TaskOne, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerTaskState.Completed, first.Task?.State, "The completed task survives restart.");
        Check.Equal("checkpoint-one", first.Checkpoint?.Payload, "The first checkpoint survives restart.");

        TaskReadResult second = await store.ReadAsync(Owner, AgentId, TaskTwo, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerTaskState.Leased, second.Task?.State, "The short lease survives restart as Leased.");

        LeaseResult takeover = await store.LeaseNextAsync(
                Owner,
                AgentId,
                "worker-c",
                Now.AddHours(2),
                TimeSpan.FromHours(1),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, takeover.Error, "An expired lease can be taken over after restart.");
        Check.Equal(TaskTwo, takeover.Lease!.TaskId, "The resumed task is the second task.");
        Check.Equal(2, takeover.Lease.Task.Attempt, "The resumed lease is attempt 2.");
        Check.Equal(4L, takeover.Lease.Task.ReservedUnits, "The existing budget reservation is reused.");

        CompletionResult completed = await store.CompleteAsync(
                takeover.Lease,
                Now.AddHours(2).AddMinutes(1),
                "checkpoint-two",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerErrorCode.None, completed.Error, "The resumed task completes.");
        TaskReadResult resumed = await store.ReadAsync(Owner, AgentId, TaskTwo, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(SchedulerTaskState.Completed, resumed.Task?.State, "The resumed task is completed.");
        Check.Equal("checkpoint-two", resumed.Checkpoint?.Payload, "The resumed checkpoint is durable.");
    }

    private static SchedulerTaskRequest Request(
        Guid taskId,
        string key,
        DateTimeOffset dueAt,
        string reason,
        long cost) =>
        new(Owner, AgentId, taskId, key, dueAt, reason, cost);
}
