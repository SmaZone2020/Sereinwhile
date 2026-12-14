using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Create one isolated Agent for the authenticated owner. The command carries
/// the whole initial configuration so an Agent never exists without an explicit
/// model reference, at least one grant and at least one budget partition. The
/// owner identifier is supplied by the trusted host boundary; this slice does not
/// implement an identity provider.
/// </summary>
public sealed record CreateAgentCommand(
    string OwnerUserId,
    Guid AgentId,
    string CommandId,
    string Name,
    AgentModelConfiguration Model,
    IReadOnlyList<GrantDefinition> Grants,
    IReadOnlyList<BudgetAllocationDefinition> Budgets);

/// <summary>
/// Replace the provider/model/secret-key reference. The credential value is never
/// part of this command.
/// </summary>
public sealed record ConfigureAgentModelCommand(
    string OwnerUserId,
    Guid AgentId,
    string CommandId,
    long ExpectedVersion,
    AgentModelConfiguration Model);

public enum AgentControlOperation
{
    Pause = 0,
    Resume = 1,
    Revoke = 2,
}

/// <summary>
/// Pause, resume or revoke one Agent. Every command carries an idempotency key
/// and the expected aggregate version.
/// </summary>
public sealed record ChangeAgentStatusCommand(
    string OwnerUserId,
    Guid AgentId,
    string CommandId,
    long ExpectedVersion,
    AgentControlOperation Operation);

/// <summary>
/// Ask whether one policy-bound request is currently eligible to perform model
/// work. This is a read-only check: it does not issue a ticket, reserve budget,
/// call a provider or start an external operation.
/// </summary>
public sealed record CheckModelWorkEligibilityCommand(
    string OwnerUserId,
    Guid AgentId,
    AuthorizationRequest Request);

/// <summary>
/// Safe configuration export. <see cref="SecretKeyName"/> is a host-side
/// reference, not a credential.
/// </summary>
public sealed record AgentExport(
    int SchemaVersion,
    string OwnerUserId,
    Guid AgentId,
    string Name,
    AgentStatus Status,
    long Version,
    int PolicyVersion,
    string Provider,
    string Model,
    string SecretKeyName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<AgentExportGrant> Grants,
    IReadOnlyList<AgentExportBudget> Budgets);

public sealed record AgentExportGrant(
    string GrantId,
    string Capability,
    string Operation,
    string Purpose,
    string Scope,
    DateTimeOffset ExpiresAt,
    ApprovalMode ApprovalMode,
    bool Revoked);

public sealed record AgentExportBudget(BudgetCategory Category, long LimitUnits);
