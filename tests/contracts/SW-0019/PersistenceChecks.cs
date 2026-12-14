using Sereinwhile.Tasks;

namespace SW0019.TaskChecks;

internal static class PersistenceChecks
{
    private const string Owner = "owner-durable";
    private static readonly Guid AgentId = Guid.Parse("b2f2f3c0-0d1b-4a6e-9a51-000000000019");
    private static readonly Guid TaskId = Guid.Parse("b2f2f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid GrantId = Guid.Parse("b2f2f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task DurableServiceRoundTripAsync()
    {
        var store = new InMemoryTaskStore();
        var service = new DurableTaskService(store);
        TaskPlan plan = new(
            TaskId,
            Owner,
            AgentId,
            "A durable task",
            [new TaskStep("step-1", "First"), new TaskStep("step-2", "Second")],
            Now.AddHours(1),
            4);

        Check.Equal(TaskError.None, (await service.CreateAsync(plan, Now, CancellationToken.None)).Error, "A durable plan is created.");
        Check.Equal(TaskError.None, (await service.StartAsync(TaskId, Now, CancellationToken.None)).Error, "The durable task starts.");
        Check.Equal(
            TaskError.None,
            (await service.CheckpointAsync(TaskId, "step-1", "first output", Now.AddMinutes(1), CancellationToken.None)).Error,
            "A durable checkpoint is written.");

        // A fresh service and store reader see the committed aggregate.
        var restarted = new DurableTaskService(store);
        TaskResult read = await restarted.GetAsync(TaskId, Now.AddMinutes(2), CancellationToken.None);
        Check.Equal(TaskState.Running, read.Snapshot?.State, "The durable state survives a service restart.");
        Check.Equal(1, read.Snapshot?.Checkpoints.Count, "The durable checkpoint survives a service restart.");
        Check.Equal("first output", read.Snapshot?.Checkpoints[0].Output, "The checkpoint output is durable.");

        Check.Equal(
            TaskError.None,
            (await restarted.CheckpointAsync(TaskId, "step-2", "second output", Now.AddMinutes(3), CancellationToken.None)).Error,
            "The restarted service continues the plan.");
        Check.Equal(
            TaskState.Completed,
            (await restarted.GetAsync(TaskId, Now.AddMinutes(4), CancellationToken.None)).Snapshot?.State,
            "The task completes after restart.");

        ToolGrant grant = new(
            GrantId,
            Owner,
            AgentId,
            "send",
            "mail",
            ToolClass.External,
            Now.AddMinutes(-1),
            Now.AddHours(1),
            RevokedAt: null,
            Version: 1);
        var scope = new ToolScope("send", "mail/outbox", ToolClass.External);
        Check.Equal(
            TaskError.InvalidState,
            (await restarted.RequestApprovalAsync(TaskId, scope, "Send.", Now.AddMinutes(5), null, CancellationToken.None)).Error,
            "Approvals require a running durable task.");

        Check.Equal(
            TaskError.NotFound,
            (await restarted.GetAsync(Guid.NewGuid(), Now, CancellationToken.None)).Error,
            "An unknown durable task is not found.");
        Check.Equal(
            TaskError.NotFound,
            (await restarted.DecideAsync(Guid.NewGuid(), ApprovalState.Approved, "owner", Now, CancellationToken.None)).Error,
            "An unknown durable approval is not found.");

        Guid approvalTaskId = Guid.Parse("b2f2f3c0-0d1b-4a6e-9a51-000000000022");
        Check.Equal(
            TaskError.None,
            (await restarted.CreateAsync(Plan(approvalTaskId, "durable approval"), Now, CancellationToken.None)).Error,
            "The durable approval task is created.");
        Check.Equal(
            TaskError.None,
            (await restarted.StartAsync(approvalTaskId, Now, CancellationToken.None)).Error,
            "The durable approval task starts.");
        TaskResult requested = await restarted.RequestApprovalAsync(
            approvalTaskId,
            scope,
            "Send the report.",
            Now.AddMinutes(1),
            null,
            CancellationToken.None);
        Check.Equal(ApprovalState.Pending, requested.Approval?.State, "The durable approval card is pending.");
        Check.Equal(
            TaskError.GrantDenied,
            (await restarted.DecideAsync(
                requested.Approval!.ApprovalId,
                ApprovalState.Approved,
                "other-owner",
                Now.AddMinutes(2),
                CancellationToken.None)).Error,
            "A non-owner actor cannot decide the durable card.");
        Check.Equal(
            TaskError.None,
            (await restarted.DecideAsync(
                requested.Approval.ApprovalId,
                ApprovalState.Approved,
                Owner,
                Now.AddMinutes(2),
                CancellationToken.None)).Error,
            "The owner can decide the durable card.");
        Check.Equal(
            TaskError.None,
            (await restarted.AuthorizeToolAsync(
                approvalTaskId,
                scope,
                grant,
                requested.Approval.ApprovalId,
                Now.AddMinutes(3),
                CancellationToken.None)).Error,
            "The approved durable card authorizes the exact scope.");
    }

    private static TaskPlan Plan(Guid id, string title) =>
        new(
            id,
            Owner,
            AgentId,
            title,
            [new TaskStep("step-1", "First"), new TaskStep("step-2", "Second")],
            Now.AddHours(1),
            4);
}
