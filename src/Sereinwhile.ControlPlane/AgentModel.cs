using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Overall Agent lifecycle state. The MVP has no worker state projection, so one
/// status covers the single local Agent instance. <see cref="Revoked"/> is
/// terminal and cannot be reversed by this slice.
/// </summary>
public enum AgentStatus
{
    Paused = 0,
    Available = 1,
    Revoked = 2,
}

/// <summary>
/// Provider/model selection. <see cref="SecretKeyName"/> is the host-side key
/// name only; the credential value is never accepted by this module.
/// </summary>
public sealed record AgentModelConfiguration(string Provider, string Model, string SecretKeyName);

/// <summary>
/// Explicit grant definition owned by one Agent. The policy library receives the
/// same values as a <see cref="CapabilityGrant"/>. No additional permission is
/// implied by storing a grant.
/// </summary>
public sealed record GrantDefinition(
    string GrantId,
    string Capability,
    string Operation,
    string Purpose,
    ResourceScope Scope,
    DateTimeOffset ExpiresAt,
    ApprovalMode ApprovalMode,
    bool Revoked = false);

/// <summary>
/// One hard budget partition for an Agent. The policy library creates the
/// partition from the persisted limit before any request can be authorized.
/// </summary>
public sealed record BudgetAllocationDefinition(BudgetCategory Category, long LimitUnits);

/// <summary>
/// Immutable persisted Agent aggregate. The version is the optimistic guard for
/// every control mutation. Grants and budgets are created with the Agent and are
/// not mutated by the lifecycle commands in this slice.
/// </summary>
public sealed record AgentSnapshot(
    string OwnerUserId,
    Guid AgentId,
    string Name,
    AgentStatus Status,
    long Version,
    int PolicyVersion,
    AgentModelConfiguration Model,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<GrantDefinition> Grants,
    IReadOnlyList<BudgetAllocationDefinition> Budgets);

/// <summary>
/// Minimal, secret-free control audit actions.
/// </summary>
public enum AgentControlAction
{
    AgentCreated = 0,
    AgentModelConfigured = 1,
    AgentPaused = 2,
    AgentResumed = 3,
    AgentRevoked = 4,
    ModelEligibilityAllowed = 5,
    ModelEligibilityDenied = 6,
}

/// <summary>
/// Typed control-plane failure codes. <see cref="None"/> is the only success
/// value. Policy denials additionally carry a <see cref="PolicyErrorCode"/>.
/// </summary>
public enum AgentControlError
{
    None = 0,
    InvalidRequest,
    AgentNotFound,
    AgentAlreadyExists,
    VersionConflict,
    IdempotencyConflict,
    AgentPaused,
    AgentRevoked,
    PolicyDenied,
    ConfigurationInvalid,
    StoreFailure,
    Cancelled,
}

/// <summary>
/// Audit payload intentionally limited to identifiers, action, outcome, policy
/// version and integer amount. Secret key names, purposes, resource paths and
/// request bodies are excluded.
/// </summary>
public sealed record AuditRecord(
    string AuditId,
    string OwnerUserId,
    Guid AgentId,
    DateTimeOffset OccurredAt,
    AgentControlAction Action,
    AgentControlError Outcome,
    PolicyErrorCode PolicyError,
    long Version,
    string? Capability,
    string? Operation,
    string? GrantId,
    string? RequestId,
    long AmountUnits);
