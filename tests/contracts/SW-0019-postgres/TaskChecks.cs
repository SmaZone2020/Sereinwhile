using Npgsql;
using Sereinwhile.Tasks;
using Sereinwhile.Tasks.Postgres;

namespace SW0019.PostgresChecks;

internal static class TaskChecks
{
    private const string Owner = "owner-tasks-pg";
    private static readonly Guid AgentId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000019");
    private static readonly Guid TaskId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid ApprovalTaskId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid ConcurrentTaskId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly Guid GuardTaskId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000024");
    private static readonly Guid GrantId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000025");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task LifecycleAndRestartAsync(string connectionString)
    {
        await using (var store = new PostgresTaskStore(connectionString))
        {
            var service = new DurableTaskService(store);
            Check.Equal(
                TaskError.None,
                (await service.CreateAsync(Plan(TaskId, 3), Now, CancellationToken.None)).Error,
                "A durable plan is created.");
            Check.Equal(
                TaskError.InvalidRequest,
                (await service.CreateAsync(Plan(TaskId, 3), Now, CancellationToken.None)).Error,
                "A duplicate durable task id is rejected.");
        }

        // A create-only restart must not lose the initial timestamp.
        await using (var afterCreate = new PostgresTaskStore(connectionString))
        {
            var service = new DurableTaskService(afterCreate);
            TaskResult created = await service.GetAsync(TaskId, Now.AddMinutes(1), CancellationToken.None);
            Check.Equal(TaskState.Created, created.Snapshot?.State, "The created state survives a restart.");
            Check.True(
                created.Snapshot!.UpdatedAt > Now.AddMinutes(-1),
                "The created timestamp is not the default value.");
            Check.Equal(
                TaskError.None,
                (await service.StartAsync(TaskId, Now, CancellationToken.None)).Error,
                "The durable task starts.");
            Check.Equal(
                TaskError.None,
                (await service.CheckpointAsync(TaskId, "step-1", "first output", Now.AddMinutes(1), CancellationToken.None)).Error,
                "The first durable checkpoint is written.");
        }

        // A new data source and service must read the committed aggregate.
        await using (var restarted = new PostgresTaskStore(connectionString))
        {
            var service = new DurableTaskService(restarted);
            TaskResult read = await service.GetAsync(TaskId, Now.AddMinutes(2), CancellationToken.None);
            Check.Equal(TaskState.Running, read.Snapshot?.State, "The state survives a store restart.");
            Check.Equal(1, read.Snapshot?.Checkpoints.Count, "The checkpoint survives a store restart.");
            Check.Equal("first output", read.Snapshot?.Checkpoints[0].Output, "The checkpoint output is durable.");
            Check.Equal("step-1", read.Snapshot?.Checkpoints[0].StepId, "The checkpoint step id is durable.");

            Check.Equal(
                TaskError.None,
                (await service.CheckpointAsync(TaskId, "step-2", "second output", Now.AddMinutes(3), CancellationToken.None)).Error,
                "The restarted service continues the plan.");
            Check.Equal(
                TaskError.None,
                (await service.CheckpointAsync(TaskId, "step-3", "third output", Now.AddMinutes(4), CancellationToken.None)).Error,
                "The last checkpoint completes the task.");
        }

        await using (var restarted = new PostgresTaskStore(connectionString))
        {
            TaskResult completed = await new DurableTaskService(restarted)
                .GetAsync(TaskId, Now.AddMinutes(5), CancellationToken.None);
            Check.Equal(TaskState.Completed, completed.Snapshot?.State, "Completion survives another restart.");
            Check.Equal(3, completed.Snapshot?.Checkpoints.Count, "All checkpoints survive another restart.");
            Check.Equal(3, completed.Snapshot?.NextStepIndex, "The next step index is durable.");
        }
    }

    public static async Task ApprovalAndAuthorizationAsync(string connectionString)
    {
        Guid approvalId;
        await using (var store = new PostgresTaskStore(connectionString))
        {
            var service = new DurableTaskService(store);
            Check.Equal(
                TaskError.None,
                (await service.CreateAsync(Plan(ApprovalTaskId, 2), Now, CancellationToken.None)).Error,
                "The approval task is created.");
            Check.Equal(
                TaskError.None,
                (await service.StartAsync(ApprovalTaskId, Now, CancellationToken.None)).Error,
                "The approval task starts.");
            TaskResult requested = await service.RequestApprovalAsync(
                ApprovalTaskId,
                new ToolScope("send", "mail/outbox", ToolClass.External),
                "Send the report.",
                Now.AddMinutes(1),
                null,
                CancellationToken.None);
            Check.Equal(TaskError.None, requested.Error, "A durable approval card is requested.");
            Check.Equal(ApprovalState.Pending, requested.Approval?.State, "The durable card is pending.");
            approvalId = requested.Approval!.ApprovalId;
        }

        await using (var store = new PostgresTaskStore(connectionString))
        {
            var service = new DurableTaskService(store);
            Check.Equal(
                TaskError.GrantDenied,
                (await service.DecideAsync(
                    approvalId,
                    ApprovalState.Approved,
                    "other-owner",
                    Now.AddMinutes(2),
                    CancellationToken.None)).Error,
                "A non-owner actor cannot decide a durable card.");

            TaskResult decided = await service.DecideAsync(
                approvalId,
                ApprovalState.Approved,
                Owner,
                Now.AddMinutes(2),
                CancellationToken.None);
            Check.Equal(TaskError.None, decided.Error, "The pending card is decided after a restart.");
            Check.Equal(ApprovalState.Approved, decided.Approval?.State, "The card is approved durably.");

            ToolGrant grant = Grant(ToolClass.External, "send", "mail");
            var scope = new ToolScope("send", "mail/outbox", ToolClass.External);
            Check.Equal(
                TaskError.None,
                (await service.AuthorizeToolAsync(ApprovalTaskId, scope, grant, approvalId, Now.AddMinutes(3), CancellationToken.None)).Error,
                "The approved external scope is authorized after a restart.");
            Check.Equal(
                TaskError.ScopeMismatch,
                (await service.AuthorizeToolAsync(
                    ApprovalTaskId,
                    new ToolScope("send", "mail/other", ToolClass.External),
                    grant,
                    approvalId,
                    Now.AddMinutes(3),
                    CancellationToken.None)).Error,
                "A different scope does not reuse the durable approval.");

            TaskResult second = await service.RequestApprovalAsync(
                ApprovalTaskId,
                new ToolScope("send", "mail/secret", ToolClass.External),
                "A second external action.",
                Now.AddMinutes(4),
                null,
                CancellationToken.None);
            TaskResult rejected = await service.DecideAsync(
                second.Approval!.ApprovalId,
                ApprovalState.Rejected,
                Owner,
                Now.AddMinutes(5),
                CancellationToken.None);
            Check.Equal(ApprovalState.Rejected, rejected.Approval?.State, "The second card is rejected durably.");
            Check.Equal(
                TaskError.ApprovalRequired,
                (await service.AuthorizeToolAsync(
                    ApprovalTaskId,
                    new ToolScope("send", "mail/secret", ToolClass.External),
                    grant,
                    second.Approval.ApprovalId,
                    Now.AddMinutes(6),
                    CancellationToken.None)).Error,
                "A rejected durable card cannot authorize execution.");

            TaskResult expiring = await service.RequestApprovalAsync(
                ApprovalTaskId,
                new ToolScope("send", "mail/expired", ToolClass.External),
                "A card that expires.",
                Now.AddMinutes(7),
                TimeSpan.FromSeconds(30),
                CancellationToken.None);
            Check.Equal(
                TaskError.ApprovalExpired,
                (await service.DecideAsync(
                    expiring.Approval!.ApprovalId,
                    ApprovalState.Approved,
                    Owner,
                    Now.AddMinutes(8),
                    CancellationToken.None)).Error,
                "An expired durable card cannot be approved after a restart.");
            Check.Equal(
                TaskError.ApprovalRequired,
                (await service.AuthorizeToolAsync(
                    ApprovalTaskId,
                    new ToolScope("send", "mail/expired", ToolClass.External),
                    grant,
                    expiring.Approval.ApprovalId,
                    Now.AddMinutes(8),
                    CancellationToken.None)).Error,
                "An expired durable card cannot authorize execution.");
        }
    }

    public static async Task ConcurrentWritersAsync(string connectionString)
    {
        await using var first = new PostgresTaskStore(connectionString);
        await using var second = new PostgresTaskStore(connectionString);
        var firstService = new DurableTaskService(first);
        var secondService = new DurableTaskService(second);

        Check.Equal(
            TaskError.None,
            (await firstService.CreateAsync(Plan(ConcurrentTaskId, 2), Now, CancellationToken.None)).Error,
            "The concurrent task is created.");
        Check.Equal(
            TaskError.None,
            (await firstService.StartAsync(ConcurrentTaskId, Now, CancellationToken.None)).Error,
            "The concurrent task starts.");

        Task<TaskResult> left = firstService.CheckpointAsync(
            ConcurrentTaskId, "step-1", "left", Now.AddMinutes(1), CancellationToken.None);
        Task<TaskResult> right = secondService.CheckpointAsync(
            ConcurrentTaskId, "step-1", "right", Now.AddMinutes(1), CancellationToken.None);
        TaskResult[] results = await Task.WhenAll(left, right);
        Check.Equal(1, results.Count(result => result.Error == TaskError.None), "Exactly one concurrent checkpoint wins.");
        Check.Equal(1, results.Count(result => result.Error == TaskError.StepMismatch), "The other concurrent checkpoint is rejected.");

        TaskResult read = await firstService.GetAsync(ConcurrentTaskId, Now.AddMinutes(2), CancellationToken.None);
        Check.Equal(1, read.Snapshot?.Checkpoints.Count, "Only one concurrent checkpoint is persisted.");
    }

    public static async Task GuardsAndSchemaAsync(string connectionString)
    {
        await using var store = new PostgresTaskStore(connectionString);
        var service = new DurableTaskService(store);
        Check.Equal(
            TaskError.NotFound,
            (await service.GetAsync(Guid.NewGuid(), Now, CancellationToken.None)).Error,
            "An unknown durable task is not found.");
        Check.Equal(
            TaskError.NotFound,
            (await service.StartAsync(Guid.NewGuid(), Now, CancellationToken.None)).Error,
            "An unknown durable task cannot start.");
        Check.Equal(
            TaskError.NotFound,
            (await service.DecideAsync(Guid.NewGuid(), ApprovalState.Approved, Owner, Now, CancellationToken.None)).Error,
            "An unknown durable approval is not found.");

        Check.Equal(
            TaskError.None,
            (await service.CreateAsync(Plan(GuardTaskId, 2), Now, CancellationToken.None)).Error,
            "The guarded task is created.");
        Check.Equal(
            TaskError.InvalidState,
            (await service.RequestApprovalAsync(
                GuardTaskId,
                new ToolScope("send", "mail", ToolClass.External),
                "not running",
                Now,
                null,
                CancellationToken.None)).Error,
            "Approvals require a running durable task.");
        Check.Equal(
            TaskError.None,
            (await service.StartAsync(GuardTaskId, Now, CancellationToken.None)).Error,
            "The guarded task starts.");
        Check.Equal(
            TaskError.None,
            (await service.CancelAsync(GuardTaskId, Now.AddMinutes(1), CancellationToken.None)).Error,
            "The guarded task is cancelled.");
        Check.Equal(
            TaskState.Cancelled,
            (await service.GetAsync(GuardTaskId, Now.AddMinutes(1), CancellationToken.None)).Snapshot?.State,
            "The cancellation is durable.");
        Check.Equal(
            TaskError.None,
            (await service.CancelAsync(GuardTaskId, Now.AddMinutes(2), CancellationToken.None)).Error,
            "Durable cancellation is idempotent.");
        Check.Equal(
            TaskError.InvalidState,
            (await service.CheckpointAsync(GuardTaskId, "step-1", "late", Now.AddMinutes(3), CancellationToken.None)).Error,
            "A cancelled durable task rejects checkpoints.");
    }

    public static async Task RestoreValidationAsync(string connectionString)
    {
        await using var store = new PostgresTaskStore(connectionString);
        var service = new DurableTaskService(store);
        Guid inconsistentId = Guid.Parse("c3f3f3c0-0d1b-4a6e-9a51-000000000026");
        Check.Equal(
            TaskError.None,
            (await service.CreateAsync(Plan(inconsistentId, 2), Now, CancellationToken.None)).Error,
            "The validation task is created.");

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(CancellationToken.None);
            await using var command = new NpgsqlCommand(
                "UPDATE sereinwhile.task SET next_step_index = 2 WHERE task_id = @task",
                connection);
            command.Parameters.AddWithValue("task", inconsistentId);
            Check.Equal(1, await command.ExecuteNonQueryAsync(CancellationToken.None), "The stored aggregate is made inconsistent.");
        }

        bool rejected = false;
        try
        {
            await service.GetAsync(inconsistentId, Now, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }

        Check.True(rejected, "An inconsistent stored aggregate fails closed.");
    }

    private static TaskPlan Plan(Guid id, int steps) =>
        new(
            id,
            Owner,
            AgentId,
            "A durable task",
            Enumerable.Range(1, steps).Select(index => new TaskStep($"step-{index}", $"Step {index}")).ToArray(),
            Now.AddHours(1),
            Math.Max(steps, 4));

    private static ToolGrant Grant(ToolClass toolClass, string toolName, string prefix) =>
        new(
            GrantId,
            Owner,
            AgentId,
            toolName,
            prefix,
            toolClass,
            Now.AddMinutes(-1),
            Now.AddHours(1),
            RevokedAt: null,
            Version: 1);
}
