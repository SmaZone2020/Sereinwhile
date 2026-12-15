using System.Text.Json.Serialization;
using Sereinwhile.Tasks;

namespace Sereinwhile.Host;

public sealed record TaskStepDto(string StepId, string Description);

public sealed record TaskCheckpointDto(string StepId, string Output, DateTimeOffset At);

public sealed record TaskDto(
    Guid TaskId,
    string State,
    int NextStepIndex,
    IReadOnlyList<TaskCheckpointDto> Checkpoints,
    DateTimeOffset UpdatedAt);

public sealed record ToolScopeDto(string ToolName, string Resource, string Class);

public sealed record ToolApprovalDto(
    Guid ApprovalId,
    Guid TaskId,
    ToolScopeDto Scope,
    string Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string State,
    string? DecidedBy,
    DateTimeOffset? DecidedAt);

public sealed record TaskResponseDto(TaskDto? Task, ToolApprovalDto? Approval);

public sealed record TaskDetailDto(
    Guid TaskId,
    string Title,
    string State,
    IReadOnlyList<TaskStepDto> Steps,
    int NextStepIndex,
    IReadOnlyList<TaskCheckpointDto> Checkpoints,
    DateTimeOffset Deadline,
    int MaxCheckpoints,
    IReadOnlyList<ToolApprovalDto> Approvals,
    long Version,
    DateTimeOffset UpdatedAt,
    bool Expired);

public sealed record TaskDetailResponseDto(TaskDetailDto? Task, ToolApprovalDto? Approval);

public sealed record TaskListDto(IReadOnlyList<TaskDetailDto> Tasks);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateTaskRequest(
    Guid? TaskId,
    string Title,
    IReadOnlyList<TaskStepDto> Steps,
    DateTimeOffset Deadline,
    int? MaxCheckpoints);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CheckpointTaskRequest(string StepId, string Output);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RequestToolApprovalRequest(
    string ToolName,
    string Resource,
    string Class,
    string Reason,
    int? LifetimeSeconds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DecideToolApprovalRequest(string Decision);

internal static class TaskDtoMapper
{
    public static TaskResponseDto FromResult(TaskResult result) =>
        new(
            result.Snapshot is null ? null : FromSnapshot(result.Snapshot),
            result.Approval is null ? null : FromApproval(result.Approval));

    public static TaskDto FromSnapshot(TaskSnapshot snapshot) =>
        new(
            snapshot.TaskId,
            snapshot.State.ToString(),
            snapshot.NextStepIndex,
            snapshot.Checkpoints
                .Select(checkpoint => new TaskCheckpointDto(checkpoint.StepId, checkpoint.Output, checkpoint.At))
                .ToArray(),
            snapshot.UpdatedAt);

    public static ToolApprovalDto FromApproval(ToolApproval approval) =>
        new(
            approval.ApprovalId,
            approval.TaskId,
            new ToolScopeDto(approval.Scope.ToolName, approval.Scope.Resource, approval.Scope.Class.ToString()),
            approval.Reason,
            approval.CreatedAt,
            approval.ExpiresAt,
            approval.State.ToString(),
            approval.DecidedBy,
            approval.DecidedAt);

    public static TaskDetailDto FromRecord(TaskStateRecord record, DateTimeOffset now) =>
        new(
            record.Plan.TaskId,
            record.Plan.Title,
            record.State.ToString(),
            record.Plan.Steps
                .Select(step => new TaskStepDto(step.StepId, step.Description))
                .ToArray(),
            record.NextStepIndex,
            record.Checkpoints
                .Select(checkpoint => new TaskCheckpointDto(checkpoint.StepId, checkpoint.Output, checkpoint.At))
                .ToArray(),
            record.Plan.Deadline,
            record.Plan.MaxCheckpoints,
            record.Approvals
                .OrderBy(approval => approval.CreatedAt)
                .ThenBy(approval => approval.ApprovalId)
                .Select(FromApproval)
                .ToArray(),
            record.Version,
            record.UpdatedAt,
            record.State is TaskState.Created or TaskState.Running && now >= record.Plan.Deadline);
}
