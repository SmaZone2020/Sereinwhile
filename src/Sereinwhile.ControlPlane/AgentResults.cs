using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Result of a create or lifecycle command. A replay of an identical command is a
/// success with <see cref="WasIdempotent"/> set and no new audit event.
/// </summary>
public sealed record AgentCommandResult(
    bool Succeeded,
    AgentControlError Error,
    PolicyErrorCode PolicyError,
    AgentSnapshot? Agent,
    bool WasIdempotent,
    AuditRecord? Audit)
{
    public static AgentCommandResult Success(AgentSnapshot agent, bool wasIdempotent, AuditRecord? audit) =>
        new(true, AgentControlError.None, PolicyErrorCode.None, agent, wasIdempotent, audit);

    public static AgentCommandResult Failure(AgentControlError error, PolicyErrorCode policyError = PolicyErrorCode.None) =>
        new(false, error, policyError, null, false, null);
}

/// <summary>
/// Owner-scoped Agent read. A cross-owner read is reported as
/// <see cref="AgentControlError.AgentNotFound"/> so existence is not disclosed.
/// </summary>
public sealed record AgentReadResult(bool Found, AgentControlError Error, AgentSnapshot? Agent)
{
    public static AgentReadResult Missing() => new(false, AgentControlError.AgentNotFound, null);

    public static AgentReadResult Success(AgentSnapshot agent) => new(true, AgentControlError.None, agent);

    public static AgentReadResult Failure(AgentControlError error) => new(false, error, null);
}

/// <summary>
/// Owner-scoped Agent roster. An invalid owner or store failure returns an empty
/// list with a typed error; a valid owner with no Agents is a successful empty
/// list.
/// </summary>
public sealed record AgentListResult(
    bool Succeeded,
    AgentControlError Error,
    IReadOnlyList<AgentSnapshot> Agents)
{
    public static AgentListResult Success(IReadOnlyList<AgentSnapshot> agents) =>
        new(true, AgentControlError.None, agents);

    public static AgentListResult Failure(AgentControlError error) =>
        new(false, error, []);
}

public sealed record AgentAuditResult(
    bool Found,
    AgentControlError Error,
    IReadOnlyList<AuditRecord> Events)
{
    public static AgentAuditResult Missing() => new(false, AgentControlError.AgentNotFound, []);

    public static AgentAuditResult Success(IReadOnlyList<AuditRecord> events) =>
        new(true, AgentControlError.None, events);

    public static AgentAuditResult Failure(AgentControlError error) => new(false, error, []);
}

public sealed record AgentExportResult(bool Found, AgentControlError Error, AgentExport? Export)
{
    public static AgentExportResult Missing() => new(false, AgentControlError.AgentNotFound, null);

    public static AgentExportResult Success(AgentExport export) => new(true, AgentControlError.None, export);

    public static AgentExportResult Failure(AgentControlError error) => new(false, error, null);
}

/// <summary>
/// Typed read-only model-work eligibility decision. It reports whether the
/// persisted grant and budget allocation would currently allow the request, and
/// carries no executable ticket or reservation.
///
/// This result is not permission to start provider work. The future execution
/// path (SW-0031) must create and retain one policy session through authorization,
/// budget reservation, <c>BeginExecution</c>, provider work and settlement. Only
/// that session can reserve the budget the provider call consumes. Paused and
/// revoked Agents fail closed before the policy is loaded.
/// </summary>
public sealed record ModelEligibilityResult(
    bool Eligible,
    AgentControlError Error,
    PolicyErrorCode PolicyError,
    string? GrantId,
    BudgetSnapshot? Budget,
    AuditRecord? Audit)
{
    public static ModelEligibilityResult Denied(
        AgentControlError error,
        PolicyErrorCode policyError = PolicyErrorCode.None) =>
        new(false, error, policyError, null, null, null);
}
