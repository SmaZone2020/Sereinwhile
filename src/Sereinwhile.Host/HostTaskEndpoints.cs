using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Tasks;

namespace Sereinwhile.Host;

internal static class HostTaskEndpoints
{
    private const int MaximumListedTasks = 50;

    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/tasks",
            async (
                Guid agentId,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    TaskRecordListResult result = await tasks.ListAsync(
                        configuration.OwnerUserId,
                        agentId,
                        MaximumListedTasks,
                        cancellationToken);
                    if (result.Error != TaskError.None)
                    {
                        return Invalid("The task list request is invalid.");
                    }

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    return Results.Ok(new TaskListDto(
                        result.Records
                            .Select(record => TaskDtoMapper.FromRecord(record, now))
                            .ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks",
            async (
                Guid agentId,
                CreateTaskRequest request,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null
                    || request.Title is null
                    || request.Steps is null
                    || request.Steps.Count is 0 or > 16
                    || request.Steps.Any(step => step is null || step.StepId is null || step.Description is null))
                {
                    return Invalid("The task plan is invalid.");
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                var plan = new TaskPlan(
                    request.TaskId ?? Guid.NewGuid(),
                    configuration.OwnerUserId,
                    agentId,
                    request.Title,
                    request.Steps.Select(step => new TaskStep(step.StepId, step.Description)).ToArray(),
                    request.Deadline,
                    request.MaxCheckpoints ?? request.Steps.Count);
                try
                {
                    TaskResult result = await tasks.CreateAsync(plan, now, cancellationToken);
                    return result.Error == TaskError.None
                        ? Results.Ok(TaskDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}",
            async (
                Guid agentId,
                Guid taskId,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    TaskRecordResult result = await tasks.GetRecordAsync(
                        taskId,
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken);
                    if (result.Error != TaskError.None || result.Record is null)
                    {
                        return ErrorResult(result.Error == TaskError.None
                            ? TaskError.NotFound
                            : result.Error);
                    }

                    return Results.Ok(new TaskDetailResponseDto(
                        TaskDtoMapper.FromRecord(result.Record, DateTimeOffset.UtcNow),
                        null));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/start",
            async (
                Guid agentId,
                Guid taskId,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    TaskResult result = await tasks.StartAsync(
                        taskId,
                        configuration.OwnerUserId,
                        agentId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == TaskError.None
                        ? Results.Ok(TaskDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/checkpoint",
            async (
                Guid agentId,
                Guid taskId,
                CheckpointTaskRequest request,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null || request.StepId is null || request.Output is null)
                {
                    return Invalid("The checkpoint is invalid.");
                }

                try
                {
                    TaskResult result = await tasks.CheckpointAsync(
                        taskId,
                        configuration.OwnerUserId,
                        agentId,
                        request.StepId,
                        request.Output,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == TaskError.None
                        ? Results.Ok(TaskDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/cancel",
            async (
                Guid agentId,
                Guid taskId,
                AgentControlService control,
                DurableTaskService tasks,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    TaskResult result = await tasks.CancelAsync(
                        taskId,
                        configuration.OwnerUserId,
                        agentId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error == TaskError.None
                        ? Results.Ok(TaskDtoMapper.FromResult(result))
                        : ErrorResult(result.Error);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/approvals",
            async (
                Guid agentId,
                Guid taskId,
                RequestToolApprovalRequest request,
                AgentControlService control,
                DurableTaskService tasks,
                HostEventPublisher publisher,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null
                    || request.ToolName is null
                    || request.Resource is null
                    || request.Reason is null
                    || !TryParseToolClass(request.Class, out ToolClass toolClass))
                {
                    return Invalid("The approval request is invalid.");
                }

                TimeSpan? lifetime = null;
                if (request.LifetimeSeconds is not null)
                {
                    if (request.LifetimeSeconds is < 1 or > 3600)
                    {
                        return Invalid("The approval lifetime is invalid.");
                    }

                    lifetime = TimeSpan.FromSeconds(request.LifetimeSeconds.Value);
                }

                try
                {
                    TaskResult result = await tasks.RequestApprovalAsync(
                        taskId,
                        configuration.OwnerUserId,
                        agentId,
                        new ToolScope(request.ToolName, request.Resource, toolClass),
                        request.Reason,
                        DateTimeOffset.UtcNow,
                        lifetime,
                        cancellationToken);
                    if (result.Error != TaskError.None)
                    {
                        return ErrorResult(result.Error);
                    }

                    if (result.Approval is { State: ApprovalState.Pending } approval)
                    {
                        await publisher.PublishAsync(
                            approval.ApprovalId,
                            "task.approval.requested",
                            agentId,
                            "Approval",
                            "Tool approval requested",
                            $"Task {taskId:D} requests approval for {approval.Scope.ToolName} on {approval.Scope.Resource}.",
                            [$"task:{taskId:D}", $"approval:{approval.ApprovalId:D}"],
                            "tasks",
                            cancellationToken).ConfigureAwait(false);
                    }

                    return Results.Ok(TaskDtoMapper.FromResult(result));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/tasks/{taskId:guid}/approvals/{approvalId:guid}/decision",
            async (
                Guid agentId,
                Guid taskId,
                Guid approvalId,
                DecideToolApprovalRequest request,
                AgentControlService control,
                DurableTaskService tasks,
                HostEventPublisher publisher,
                CancellationToken cancellationToken) =>
            {
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                if (request is null || !TryParseDecision(request.Decision, out ApprovalState decision))
                {
                    return Invalid("The approval decision is invalid.");
                }

                try
                {
                    TaskResult result = await tasks.DecideAsync(
                        taskId,
                        approvalId,
                        configuration.OwnerUserId,
                        agentId,
                        decision,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    if (result.Error != TaskError.None)
                    {
                        return ErrorResult(result.Error);
                    }

                    if (result.Approval is { } approval)
                    {
                        await publisher.PublishAsync(
                            Guid.NewGuid(),
                            "task.approval.decided",
                            agentId,
                            "Progress",
                            "Tool approval decided",
                            $"Approval {approvalId:D} for task {taskId:D} is {approval.State}.",
                            [$"task:{taskId:D}", $"approval:{approvalId:D}"],
                            "tasks",
                            cancellationToken).ConfigureAwait(false);
                    }

                    return Results.Ok(TaskDtoMapper.FromResult(result));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });
    }

    private static bool TryParseToolClass(string? value, out ToolClass toolClass)
    {
        toolClass = default;
        return value is not null
            && value.Length > 0
            && value.All(char.IsLetter)
            && Enum.TryParse(value, ignoreCase: false, out toolClass)
            && Enum.IsDefined(toolClass);
    }

    private static bool TryParseDecision(string? value, out ApprovalState state)
    {
        state = default;
        if (value is null)
        {
            return false;
        }

        if (string.Equals(value, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            state = ApprovalState.Approved;
            return true;
        }

        if (string.Equals(value, "Rejected", StringComparison.OrdinalIgnoreCase))
        {
            state = ApprovalState.Rejected;
            return true;
        }

        if (string.Equals(value, "Revoked", StringComparison.OrdinalIgnoreCase))
        {
            state = ApprovalState.Revoked;
            return true;
        }

        return false;
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult ErrorResult(TaskError error) => error switch
    {
        TaskError.NotFound => Results.NotFound(
            new ApiError("NotFound", "The task was not found.")),
        TaskError.InvalidState or TaskError.CheckpointLimit or TaskError.DuplicateCheckpoint
            or TaskError.ApprovalDecided => Results.Conflict(
                new ApiError(error.ToString(), "The task operation conflicts with its current state.")),
        TaskError.Expired or TaskError.ApprovalExpired => Results.Conflict(
            new ApiError(error.ToString(), "The task or approval has expired.")),
        TaskError.GrantDenied or TaskError.ApprovalRequired => Results.Json(
            new ApiError(error.ToString(), "The task action is not authorized."),
            statusCode: StatusCodes.Status403Forbidden),
        _ => Results.BadRequest(new ApiError("InvalidRequest", "The task request is invalid.")),
    };

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The task store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
