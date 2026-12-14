namespace Sereinwhile.Tasks;

/// <summary>
/// Deterministic bounded-task and tool-approval engine. It records checkpoints
/// and approval decisions; it never executes a tool. External calls require an
/// explicit approved card whose exact tool/resource/class scope matches the call.
/// </summary>
public sealed class TaskRuntime
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, TaskEntry> _tasks = [];
    private readonly Dictionary<Guid, ToolApproval> _approvals = [];

    public TaskResult Create(TaskPlan plan, DateTimeOffset now)
    {
        if (!ValidatePlan(plan, now))
        {
            return Error(TaskError.InvalidRequest, "invalid task plan");
        }

        lock (_gate)
        {
            if (_tasks.ContainsKey(plan.TaskId))
            {
                return Error(TaskError.InvalidRequest, "task already exists");
            }

            var state = new TaskEntry(plan);
            state.UpdatedAt = now;
            _tasks.Add(plan.TaskId, state);
            return Snapshot(state, now);
        }
    }

    public TaskResult Start(Guid taskId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out TaskEntry? state))
            {
                return Error(TaskError.NotFound, "task not found");
            }

            if (now >= state.Plan.Deadline)
            {
                return Error(TaskError.Expired, "task deadline passed");
            }

            if (state.State != TaskState.Created)
            {
                return Error(TaskError.InvalidState, "task cannot start");
            }

            state.State = TaskState.Running;
            state.UpdatedAt = now;
            return Snapshot(state, now);
        }
    }

    public TaskResult Checkpoint(Guid taskId, string stepId, string output, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out TaskEntry? state))
            {
                return Error(TaskError.NotFound, "task not found");
            }

            if (state.State != TaskState.Running)
            {
                return Error(TaskError.InvalidState, "task is not running");
            }

            if (now >= state.Plan.Deadline)
            {
                return Error(TaskError.Expired, "task deadline passed");
            }

            if (string.IsNullOrWhiteSpace(output) || output.Length > 4_096)
            {
                return Error(TaskError.InvalidRequest, "checkpoint output is invalid");
            }

            while (state.NextStepIndex < state.Plan.Steps.Count
                && state.Checkpoints.Any(checkpoint => checkpoint.StepId == state.Plan.Steps[state.NextStepIndex].StepId)
                && state.Plan.Steps[state.NextStepIndex].StepId != stepId)
            {
                state.NextStepIndex++;
            }

            if (state.NextStepIndex >= state.Plan.Steps.Count)
            {
                return Error(TaskError.InvalidState, "task already has all checkpoints");
            }

            if (!string.Equals(state.Plan.Steps[state.NextStepIndex].StepId, stepId, StringComparison.Ordinal))
            {
                return Error(TaskError.StepMismatch, "checkpoint step is not the next step");
            }

            if (state.Checkpoints.Count >= state.Plan.MaxCheckpoints)
            {
                return Error(TaskError.CheckpointLimit, "checkpoint limit reached");
            }

            state.Checkpoints.Add(new TaskCheckpoint(stepId, output, now));
            state.NextStepIndex++;
            if (state.NextStepIndex >= state.Plan.Steps.Count)
            {
                state.State = TaskState.Completed;
            }

            state.UpdatedAt = now;
            return Snapshot(state, now);
        }
    }

    public TaskResult Cancel(Guid taskId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out TaskEntry? state))
            {
                return Error(TaskError.NotFound, "task not found");
            }

            if (state.State is TaskState.Completed or TaskState.Cancelled)
            {
                return state.State == TaskState.Cancelled
                    ? Snapshot(state, now)
                    : Error(TaskError.InvalidState, "completed task cannot be cancelled");
            }

            state.State = TaskState.Cancelled;
            state.UpdatedAt = now;
            return Snapshot(state, now);
        }
    }

    public TaskResult RequestApproval(
        Guid taskId,
        ToolScope scope,
        string reason,
        DateTimeOffset now,
        TimeSpan? lifetime = null)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out TaskEntry? state))
            {
                return Error(TaskError.NotFound, "task not found");
            }

            if (state.State != TaskState.Running)
            {
                return Error(TaskError.InvalidState, "task is not running");
            }

            if (now >= state.Plan.Deadline)
            {
                return Error(TaskError.Expired, "task deadline passed");
            }

            if (!ValidateScope(scope) || string.IsNullOrWhiteSpace(reason) || reason.Length > 512)
            {
                return Error(TaskError.InvalidRequest, "invalid approval request");
            }

            TimeSpan window = lifetime ?? TimeSpan.FromMinutes(10);
            if (window <= TimeSpan.Zero || window > TimeSpan.FromHours(1))
            {
                return Error(TaskError.InvalidRequest, "invalid approval lifetime");
            }

            ToolApproval? existing = _approvals.Values.FirstOrDefault(card =>
                card.TaskId == taskId
                && card.State == ApprovalState.Pending
                && card.Scope == scope);
            if (existing is not null)
            {
                return new TaskResult(TaskError.None, MakeSnapshot(state, now), existing, "existing pending approval");
            }

            var approval = new ToolApproval(
                Guid.NewGuid(),
                taskId,
                scope,
                reason,
                now,
                now + window,
                ApprovalState.Pending,
                DecidedBy: null,
                DecidedAt: null);
            _approvals.Add(approval.ApprovalId, approval);
            return new TaskResult(TaskError.None, MakeSnapshot(state, now), approval, "approval requested");
        }
    }

    public TaskResult Decide(
        Guid approvalId,
        ApprovalState decision,
        string actor,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_approvals.TryGetValue(approvalId, out ToolApproval? card))
            {
                return Error(TaskError.NotFound, "approval not found");
            }

            if (card.State != ApprovalState.Pending)
            {
                return Error(TaskError.ApprovalDecided, "approval already decided");
            }

            if (now >= card.ExpiresAt)
            {
                return Error(TaskError.ApprovalExpired, "approval expired");
            }

            if (decision is not (ApprovalState.Approved or ApprovalState.Rejected or ApprovalState.Revoked)
                || string.IsNullOrWhiteSpace(actor)
                || actor.Length > 128)
            {
                return Error(TaskError.InvalidRequest, "invalid approval decision");
            }

            ToolApproval decided = card with
            {
                State = decision,
                DecidedBy = actor,
                DecidedAt = now,
            };
            _approvals[approvalId] = decided;
            return new TaskResult(
                TaskError.None,
                _tasks.TryGetValue(card.TaskId, out TaskEntry? state) ? MakeSnapshot(state, now) : null,
                decided,
                "approval decided");
        }
    }

    public ToolDecision AuthorizeTool(
        Guid taskId,
        ToolScope scope,
        ToolGrant grant,
        Guid? approvalId,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out TaskEntry? state))
            {
                return new ToolDecision(TaskError.NotFound, "task not found");
            }

            if (state.State != TaskState.Running)
            {
                return new ToolDecision(TaskError.InvalidState, "task is not running");
            }

            if (now >= state.Plan.Deadline)
            {
                return new ToolDecision(TaskError.Expired, "task deadline passed");
            }

            if (!ValidateGrant(grant) || !ValidateScope(scope))
            {
                return new ToolDecision(TaskError.InvalidRequest, "invalid scope or grant");
            }

            if (!string.Equals(grant.OwnerUserId, state.Plan.OwnerUserId, StringComparison.Ordinal)
                || grant.AgentId != state.Plan.AgentId
                || !string.Equals(grant.ToolName, scope.ToolName, StringComparison.Ordinal)
                || grant.Class != scope.Class)
            {
                return new ToolDecision(TaskError.GrantDenied, "grant scope does not match the task");
            }

            if (grant.RevokedAt is not null)
            {
                return new ToolDecision(TaskError.GrantDenied, "grant revoked");
            }

            if (now >= grant.ExpiresAt)
            {
                return new ToolDecision(TaskError.GrantDenied, "grant expired");
            }

            if (!ResourceWithin(scope.Resource, grant.ResourcePrefix))
            {
                return new ToolDecision(TaskError.GrantDenied, "resource outside grant");
            }

            if (scope.Class != ToolClass.External)
            {
                return new ToolDecision(TaskError.None, "authorized");
            }

            if (approvalId is null)
            {
                return new ToolDecision(TaskError.ApprovalRequired, "external tool requires approval");
            }

            if (!_approvals.TryGetValue(approvalId.Value, out ToolApproval? card)
                || card.TaskId != taskId)
            {
                return new ToolDecision(TaskError.ApprovalRequired, "approval not found for task");
            }

            if (card.State != ApprovalState.Approved)
            {
                return new ToolDecision(TaskError.ApprovalRequired, "approval is not approved");
            }

            if (now >= card.ExpiresAt)
            {
                return new ToolDecision(TaskError.ApprovalExpired, "approval expired");
            }

            if (card.Scope != scope)
            {
                return new ToolDecision(TaskError.ScopeMismatch, "approval scope does not match the call");
            }

            return new ToolDecision(TaskError.None, "authorized");
        }
    }

    public static ToolGrant Revoke(ToolGrant grant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (now == default)
        {
            throw new ArgumentException("A revocation time is required.", nameof(now));
        }

        return grant.RevokedAt is not null
            ? grant
            : grant with { RevokedAt = now, Version = grant.Version + 1 };
    }

    public TaskResult Get(Guid taskId, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _tasks.TryGetValue(taskId, out TaskEntry? state)
                ? Snapshot(state, now)
                : Error(TaskError.NotFound, "task not found");
        }
    }

    /// <summary>
    /// Rebuilds a runtime from one durable aggregate. The caller is a store
    /// transaction that has already validated the record.
    /// </summary>
    public static TaskRuntime Restore(TaskStateRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!IsConsistent(record))
        {
            throw new InvalidOperationException("The stored task aggregate is inconsistent.");
        }

        var runtime = new TaskRuntime();
        var entry = new TaskEntry(record.Plan)
        {
            State = record.State,
            NextStepIndex = record.NextStepIndex,
            UpdatedAt = record.UpdatedAt,
        };
        entry.Checkpoints.AddRange(record.Checkpoints);
        runtime._tasks.Add(record.Plan.TaskId, entry);
        foreach (ToolApproval approval in record.Approvals)
        {
            runtime._approvals.Add(approval.ApprovalId, approval);
        }

        return runtime;
    }

    private static bool IsConsistent(TaskStateRecord record)
    {
        TaskPlan plan = record.Plan;
        if (plan is null
            || plan.TaskId == Guid.Empty
            || plan.Steps is null
            || plan.Steps.Count is 0 or > 16
            || record.NextStepIndex < 0
            || record.NextStepIndex > plan.Steps.Count
            || record.Checkpoints is null
            || record.NextStepIndex != record.Checkpoints.Count
            || record.Checkpoints.Count > plan.MaxCheckpoints
            || record.Version < 1
            || record.State == TaskState.Completed && record.NextStepIndex != plan.Steps.Count
            || record.State != TaskState.Completed && record.NextStepIndex == plan.Steps.Count)
        {
            return false;
        }

        for (int index = 0; index < record.Checkpoints.Count; index++)
        {
            TaskCheckpoint checkpoint = record.Checkpoints[index];
            if (index >= plan.Steps.Count
                || !string.Equals(checkpoint.StepId, plan.Steps[index].StepId, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return record.Approvals is not null
            && record.Approvals.All(approval => approval.TaskId == plan.TaskId);
    }

    /// <summary>
    /// Exports the single restored task aggregate for persistence. A runtime that
    /// holds more than one task cannot be exported.
    /// </summary>
    public TaskStateRecord Export(long version)
    {
        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(version), "A record version starts at 1.");
        }

        lock (_gate)
        {
            if (_tasks.Count != 1)
            {
                throw new InvalidOperationException("Only a single-task runtime can be exported.");
            }

            TaskEntry entry = _tasks.Values.Single();
            return new TaskStateRecord(
                entry.Plan,
                entry.State,
                entry.NextStepIndex,
                entry.Checkpoints.ToArray(),
                entry.UpdatedAt,
                _approvals.Values.Where(approval => approval.TaskId == entry.Plan.TaskId).ToArray(),
                version);
        }
    }

    private static TaskResult Snapshot(TaskEntry state, DateTimeOffset now) =>
        new(TaskError.None, MakeSnapshot(state, now));

    private static TaskSnapshot MakeSnapshot(TaskEntry state, DateTimeOffset now) =>
        new(
            state.Plan.TaskId,
            state.State,
            state.NextStepIndex,
            state.Checkpoints.ToArray(),
            state.UpdatedAt == default ? now : state.UpdatedAt);

    private static TaskResult Error(TaskError error, string detail) =>
        new(error, null, null, detail);

    private static bool ValidatePlan(TaskPlan plan, DateTimeOffset now) =>
        plan is not null
        && plan.TaskId != Guid.Empty
        && !string.IsNullOrWhiteSpace(plan.OwnerUserId)
        && plan.OwnerUserId.Length <= 128
        && plan.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(plan.Title)
        && plan.Title.Length <= 256
        && plan.Steps is not null
        && plan.Steps.Count is > 0 and <= 16
        && plan.Steps.All(step =>
            step is not null
            && !string.IsNullOrWhiteSpace(step.StepId)
            && step.StepId.Length <= 128
            && !string.IsNullOrWhiteSpace(step.Description)
            && step.Description.Length <= 512)
        && plan.Steps.Select(step => step.StepId).Distinct(StringComparer.Ordinal).Count() == plan.Steps.Count
        && plan.MaxCheckpoints >= plan.Steps.Count
        && plan.MaxCheckpoints <= 64
        && plan.Deadline > now;

    private static bool ValidateScope(ToolScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.ToolName)
        && scope.ToolName.Length <= 128
        && !string.IsNullOrWhiteSpace(scope.Resource)
        && scope.Resource.Length <= 512
        && IsSafeResource(scope.Resource)
        && Enum.IsDefined(scope.Class);

    private static bool ValidateGrant(ToolGrant grant) =>
        grant is not null
        && grant.GrantId != Guid.Empty
        && !string.IsNullOrWhiteSpace(grant.OwnerUserId)
        && grant.OwnerUserId.Length <= 128
        && grant.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(grant.ToolName)
        && grant.ToolName.Length <= 128
        && IsSafeResource(grant.ResourcePrefix)
        && Enum.IsDefined(grant.Class)
        && grant.IssuedAt != default
        && grant.ExpiresAt > grant.IssuedAt
        && grant.Version >= 1;

    private static bool ResourceWithin(string resource, string prefix)
    {
        if (prefix.Length == 0)
        {
            return true;
        }

        string normalizedResource = resource.Replace('\\', '/');
        string normalizedPrefix = prefix.Replace('\\', '/');
        return normalizedResource.Equals(normalizedPrefix, StringComparison.OrdinalIgnoreCase)
            || normalizedResource.StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeResource(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 512
            || value.StartsWith('/')
            || value.Contains(':', StringComparison.Ordinal)
            || value.Contains('\0'))
        {
            return false;
        }

        string[] segments = value.Replace('\\', '/').Split('/');
        return segments.All(segment =>
            segment.Length > 0
            && segment is not ("." or "..")
            && !segment.EndsWith(' ')
            && !segment.EndsWith('.'));
    }

    private sealed class TaskEntry(TaskPlan plan)
    {
        public TaskPlan Plan { get; } = plan;

        public TaskState State { get; set; } = TaskState.Created;

        public int NextStepIndex { get; set; }

        public List<TaskCheckpoint> Checkpoints { get; } = [];

        public DateTimeOffset UpdatedAt { get; set; }
    }
}
