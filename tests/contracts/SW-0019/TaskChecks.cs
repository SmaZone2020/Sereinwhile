using Sereinwhile.Tasks;

namespace SW0019.TaskChecks;

internal static class TaskChecks
{
    private const string Owner = "owner-tasks";
    private const string OtherOwner = "owner-other";
    private static readonly Guid AgentId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000019");
    private static readonly Guid OtherAgentId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000020");
    private static readonly Guid TaskId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid OtherTaskId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid GrantId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void CheckpointsAndLifecycle()
    {
        var runtime = new TaskRuntime();
        TaskPlan plan = Plan(steps: 2);
        Check.Equal(TaskError.None, runtime.Create(plan, Now).Error, "A bounded plan is created.");
        Check.Equal(TaskState.Created, runtime.Get(TaskId, Now).Snapshot?.State, "The task starts created.");
        Check.Equal(TaskError.None, runtime.Start(TaskId, Now).Error, "The task starts.");

        TaskResult first = runtime.Checkpoint(TaskId, "step-1", "first output", Now.AddMinutes(1));
        Check.Equal(TaskError.None, first.Error, "The first checkpoint is accepted.");
        Check.Equal(TaskState.Running, first.Snapshot?.State, "The task remains running.");
        Check.Equal(1, first.Snapshot?.Checkpoints.Count, "One checkpoint is recorded.");

        TaskResult second = runtime.Checkpoint(TaskId, "step-2", "second output", Now.AddMinutes(2));
        Check.Equal(TaskError.None, second.Error, "The second checkpoint is accepted.");
        Check.Equal(TaskState.Completed, second.Snapshot?.State, "The last checkpoint completes the task.");
        Check.Equal(2, second.Snapshot?.Checkpoints.Count, "Both checkpoints are recorded.");
        Check.Equal(
            TaskError.InvalidState,
            runtime.Checkpoint(TaskId, "step-2", "again", Now.AddMinutes(3)).Error,
            "A completed task rejects further checkpoints.");

        Check.Equal(TaskError.None, runtime.Create(Plan(OtherTaskId, steps: 2), Now).Error, "A second task is created.");
        Check.Equal(TaskError.None, runtime.Start(OtherTaskId, Now).Error, "The second task starts.");
        Check.Equal(
            TaskError.StepMismatch,
            runtime.Checkpoint(OtherTaskId, "step-2", "out of order", Now.AddMinutes(1)).Error,
            "Steps must be checkpointed in order.");
        Check.Equal(
            TaskError.InvalidRequest,
            runtime.Checkpoint(OtherTaskId, "step-1", "", Now.AddMinutes(1)).Error,
            "Empty output is rejected.");
        Check.Equal(
            TaskError.InvalidRequest,
            runtime.Checkpoint(OtherTaskId, "step-1", new string('x', 4_097), Now.AddMinutes(1)).Error,
            "Oversized output is rejected.");

        Check.Equal(
            TaskError.InvalidRequest,
            runtime.Create(Plan(Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000024"), steps: 0), Now).Error,
            "A plan with no steps is rejected.");
        Check.Equal(
            TaskError.InvalidRequest,
            runtime.Create(Plan(Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000025"), steps: 2) with { MaxCheckpoints = 1 }, Now).Error,
            "A plan with fewer checkpoints than steps is rejected.");
        Check.Equal(
            TaskError.InvalidRequest,
            runtime.Create(Plan(Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000026"), steps: 2) with { Deadline = Now.AddSeconds(-1) }, Now).Error,
            "A plan with a past deadline is rejected.");
        Check.Equal(TaskError.InvalidRequest, runtime.Create(plan, Now).Error, "A duplicate task id is rejected.");

        Guid expiryId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000027");
        Check.Equal(TaskError.None, runtime.Create(Plan(expiryId, steps: 2), Now).Error, "The expiry task is created.");
        Check.Equal(TaskError.None, runtime.Start(expiryId, Now).Error, "The expiry task starts.");
        Check.Equal(
            TaskError.Expired,
            runtime.Checkpoint(expiryId, "step-1", "late", Now.AddHours(2)).Error,
            "A late checkpoint is rejected.");

        Guid cancelId = Guid.Parse("a1f1f3c0-0d1b-4a6e-9a51-000000000028");
        Check.Equal(TaskError.None, runtime.Create(Plan(cancelId, steps: 2), Now).Error, "A cancellable task is created.");
        Check.Equal(TaskError.None, runtime.Start(cancelId, Now).Error, "The cancellable task starts.");
        Check.Equal(TaskError.None, runtime.Cancel(cancelId, Now.AddMinutes(1)).Error, "A running task can be cancelled.");
        Check.Equal(
            TaskState.Cancelled,
            runtime.Get(cancelId, Now.AddMinutes(1)).Snapshot?.State,
            "The task is cancelled.");
        Check.Equal(TaskError.None, runtime.Cancel(cancelId, Now.AddMinutes(2)).Error, "Cancellation is idempotent.");
    }

    public static void ToolGrants()
    {
        var runtime = new TaskRuntime();
        Check.Equal(TaskError.None, runtime.Create(Plan(steps: 2), Now).Error, "The task is created.");
        Check.Equal(TaskError.None, runtime.Start(TaskId, Now).Error, "The task starts.");

        ToolGrant readGrant = Grant(ToolClass.ReadOnly, "search", "public", Now.AddHours(1));
        var readScope = new ToolScope("search", "public/doc", ToolClass.ReadOnly);
        Check.Equal(
            TaskError.None,
            runtime.AuthorizeTool(TaskId, readScope, readGrant, null, Now).Error,
            "A read-only call inside the grant is authorized.");

        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, new ToolScope("write", "public/doc", ToolClass.ReadOnly), readGrant, null, Now).Error,
            "A different tool is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, new ToolScope("search", "private/doc", ToolClass.ReadOnly), readGrant, null, Now).Error,
            "A different resource is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, new ToolScope("search", "public/doc", ToolClass.Mutating), readGrant, null, Now).Error,
            "A class outside the grant is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, readScope, readGrant with { ExpiresAt = Now.AddSeconds(-1) }, null, Now).Error,
            "An expired grant is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, readScope, TaskRuntime.Revoke(readGrant, Now.AddMinutes(1)), null, Now.AddMinutes(2)).Error,
            "A revoked grant is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, readScope, readGrant with { OwnerUserId = OtherOwner }, null, Now).Error,
            "A grant for another owner is denied.");
        Check.Equal(
            TaskError.GrantDenied,
            runtime.AuthorizeTool(TaskId, readScope, readGrant with { AgentId = OtherAgentId }, null, Now).Error,
            "A grant for another Agent is denied.");
    }

    public static void ExternalApprovalFlow()
    {
        var runtime = new TaskRuntime();
        Check.Equal(TaskError.None, runtime.Create(Plan(steps: 2), Now).Error, "The task is created.");
        Check.Equal(TaskError.None, runtime.Start(TaskId, Now).Error, "The task starts.");
        ToolGrant grant = Grant(ToolClass.External, "send", "mail", Now.AddHours(1));
        var scope = new ToolScope("send", "mail/outbox", ToolClass.External);

        Check.Equal(
            TaskError.ApprovalRequired,
            runtime.AuthorizeTool(TaskId, scope, grant, null, Now).Error,
            "An external call without approval is denied.");

        TaskResult requested = runtime.RequestApproval(TaskId, scope, "Send the report.", Now);
        Check.Equal(TaskError.None, requested.Error, "An external approval card is created.");
        Check.Equal(ApprovalState.Pending, requested.Approval?.State, "The card starts pending.");
        Check.Equal(scope, requested.Approval?.Scope, "The card shows the exact proposed scope.");
        Check.Equal(TaskId, requested.Approval?.TaskId, "The card is bound to the task.");

        TaskResult repeat = runtime.RequestApproval(TaskId, scope, "Send the report.", Now.AddMinutes(1));
        Check.Equal(requested.Approval?.ApprovalId, repeat.Approval?.ApprovalId, "A repeated request returns the pending card.");

        Guid approvalId = requested.Approval!.ApprovalId;
        TaskResult approved = runtime.Decide(approvalId, ApprovalState.Approved, "owner", Now.AddMinutes(2));
        Check.Equal(TaskError.None, approved.Error, "The card is approved.");
        Check.Equal(ApprovalState.Approved, approved.Approval?.State, "The approval state is approved.");
        Check.Equal(
            TaskError.None,
            runtime.AuthorizeTool(TaskId, scope, grant, approvalId, Now.AddMinutes(3)).Error,
            "The approved external scope is authorized.");
        Check.Equal(
            TaskError.ScopeMismatch,
            runtime.AuthorizeTool(
                TaskId,
                new ToolScope("send", "mail/other", ToolClass.External),
                grant,
                approvalId,
                Now.AddMinutes(3)).Error,
            "A different scope does not reuse the approval.");
        Check.Equal(
            TaskError.ApprovalDecided,
            runtime.Decide(approvalId, ApprovalState.Rejected, "owner", Now.AddMinutes(4)).Error,
            "A decided card cannot be changed.");

        TaskResult second = runtime.RequestApproval(
            TaskId,
            new ToolScope("send", "mail/secret", ToolClass.External),
            "A second external action.",
            Now.AddMinutes(5));
        TaskResult rejected = runtime.Decide(second.Approval!.ApprovalId, ApprovalState.Rejected, "owner", Now.AddMinutes(6));
        Check.Equal(TaskError.None, rejected.Error, "A card can be rejected.");
        Check.Equal(ApprovalState.Rejected, rejected.Approval?.State, "The card is rejected.");
        Check.Equal(
            TaskError.ApprovalRequired,
            runtime.AuthorizeTool(
                TaskId,
                new ToolScope("send", "mail/secret", ToolClass.External),
                grant,
                second.Approval.ApprovalId,
                Now.AddMinutes(7)).Error,
            "A rejected card cannot authorize execution.");

        TaskResult expiring = runtime.RequestApproval(
            TaskId,
            new ToolScope("send", "mail/expired", ToolClass.External),
            "A card that expires.",
            Now.AddMinutes(8),
            TimeSpan.FromSeconds(30));
        Check.Equal(
            TaskError.ApprovalExpired,
            runtime.Decide(expiring.Approval!.ApprovalId, ApprovalState.Approved, "owner", Now.AddMinutes(9)).Error,
            "An expired card is not approved.");
    }

    public static void RevocationAndValidation()
    {
        var runtime = new TaskRuntime();
        Check.Equal(TaskError.None, runtime.Create(Plan(steps: 2), Now).Error, "The task is created.");
        Check.Equal(
            TaskError.InvalidState,
            runtime.RequestApproval(
                TaskId,
                new ToolScope("send", "mail", ToolClass.External),
                "not running",
                Now).Error,
            "Approval requires a running task.");
        Check.Equal(TaskError.None, runtime.Start(TaskId, Now).Error, "The task starts.");

        Check.Equal(
            TaskError.NotFound,
            runtime.Start(Guid.NewGuid(), Now).Error,
            "An unknown task is not found.");
        Check.Equal(
            TaskError.None,
            runtime.Checkpoint(TaskId, "step-1", "ok", Now).Error,
            "The first step can be checkpointed.");

        ToolGrant grant = Grant(ToolClass.External, "send", "mail", Now.AddHours(1));
        var scope = new ToolScope("send", "mail/outbox", ToolClass.External);
        TaskResult requested = runtime.RequestApproval(TaskId, scope, "Send.", Now.AddMinutes(1));
        Check.Equal(TaskError.None, requested.Error, "The approval is requested.");

        TaskResult cancelled = runtime.Cancel(TaskId, Now.AddMinutes(2));
        Check.Equal(TaskError.None, cancelled.Error, "The task can be cancelled while approval is pending.");
        Check.Equal(TaskState.Cancelled, cancelled.Snapshot?.State, "The state is cancelled.");
        Check.Equal(
            TaskError.InvalidState,
            runtime.AuthorizeTool(TaskId, scope, grant, requested.Approval!.ApprovalId, Now.AddMinutes(3)).Error,
            "A cancelled task denies tool authorization.");

        Check.Equal(TaskError.InvalidRequest, runtime.Create(Plan(steps: 2) with { Title = " " }, Now).Error, "An empty title is invalid.");
        Check.Equal(TaskError.InvalidRequest, runtime.Create(Plan(steps: 65), Now).Error, "An oversized task is invalid.");
        Check.Equal(TaskError.NotFound, runtime.Get(Guid.NewGuid(), Now).Error, "An unknown task is not found.");
    }

    private static TaskPlan Plan(int steps) => Plan(TaskId, steps);

    private static TaskPlan Plan(Guid id, int steps) =>
        new(
            id,
            Owner,
            AgentId,
            "A bounded task",
            Enumerable.Range(1, steps).Select(index => new TaskStep($"step-{index}", $"Step {index}")).ToArray(),
            Now.AddHours(1),
            Math.Max(steps, 4));

    private static ToolGrant Grant(ToolClass toolClass, string toolName, string prefix, DateTimeOffset expiresAt) =>
        new(
            GrantId,
            Owner,
            AgentId,
            toolName,
            prefix,
            toolClass,
            Now.AddMinutes(-1),
            expiresAt,
            RevokedAt: null,
            Version: 1);
}
