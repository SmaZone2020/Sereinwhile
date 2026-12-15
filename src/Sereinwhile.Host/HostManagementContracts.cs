using System.Text.Json.Serialization;

namespace Sereinwhile.Host;

public sealed record ManagementGrantDto(
    string GrantId,
    string Capability,
    string Operation,
    string Purpose,
    string Scope,
    string ApprovalMode,
    DateTimeOffset ExpiresAt,
    bool Revoked);

public sealed record ManagementBudgetDto(string Category, long LimitUnits);

public sealed record ManagementAgentDto(
    Guid AgentId,
    string Name,
    string Status,
    long Version,
    int PolicyVersion,
    string Provider,
    string Model,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ManagementGrantDto> Grants,
    IReadOnlyList<ManagementBudgetDto> Budgets,
    BudgetDto? Budget,
    bool? WasIdempotent = null);

public sealed record ManagementAgentListDto(IReadOnlyList<ManagementAgentDto> Agents);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateManagementAgentRequest(
    Guid? AgentId,
    string? CommandId,
    string? Name,
    long? BudgetLimitUnits,
    string? Provider,
    string? Model,
    string? SecretKeyName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConfigureManagementAgentModelRequest(
    string? CommandId,
    long? ExpectedVersion,
    string? Provider,
    string? Model,
    string? SecretKeyName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeManagementAgentStatusRequest(
    string? CommandId,
    long? ExpectedVersion);

public sealed record ManagementAuditEventDto(
    string AuditId,
    Guid? AgentId,
    DateTimeOffset OccurredAt,
    string Category,
    string Action,
    string? TargetKind,
    string? TargetId,
    string? ResourcePrefix,
    string? ToolClass,
    string Outcome,
    string? ErrorCode);

public sealed record ManagementAuditListDto(
    IReadOnlyList<ManagementAuditEventDto> Events,
    string? NextCursor);
