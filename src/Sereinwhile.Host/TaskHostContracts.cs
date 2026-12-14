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
}
