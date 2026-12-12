namespace Sereinwhile.Policy;

/// <summary>
/// Injected time source. The policy never calls the system clock directly.
/// </summary>
public interface IPolicyClock
{
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// System clock adapter for composition roots. Tests should inject a deterministic
/// clock instead.
/// </summary>
public sealed class SystemPolicyClock : IPolicyClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>
/// Injected identifier source. Tickets, reservations, permits and audit records
/// are addressed by opaque identifiers.
/// </summary>
public interface IPolicyIdGenerator
{
    string NextId(string prefix);
}

/// <summary>
/// Default non-deterministic identifier source for a normal runtime host.
/// </summary>
public sealed class GuidPolicyIdGenerator : IPolicyIdGenerator
{
    public string NextId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}

/// <summary>
/// Exact binding presented to a trusted per-operation approval verifier. The
/// approval must match every field, including the current policy time, before the
/// policy treats the operation as approved.
/// </summary>
public sealed record ApprovalVerificationContext(
    string ApprovalReference,
    string RequestId,
    string GrantId,
    string OwnerUserId,
    string AgentId,
    string Capability,
    string Operation,
    string Purpose,
    ResourceScope Scope,
    ApprovalMode ApprovalMode,
    BudgetCategory BudgetCategory,
    int PolicyVersion,
    DateTimeOffset Now);

public enum ApprovalVerificationOutcome
{
    Rejected = 0,
    Verified = 1,
}

/// <summary>
/// Typed approval verification result. Only <see cref="ApprovalVerificationOutcome.Verified"/>
/// permits a per-operation authorization.
/// </summary>
public readonly record struct ApprovalVerification(ApprovalVerificationOutcome Outcome)
{
    public static ApprovalVerification Verified => new(ApprovalVerificationOutcome.Verified);

    public static ApprovalVerification Rejected => new(ApprovalVerificationOutcome.Rejected);

    public bool IsVerified => Outcome == ApprovalVerificationOutcome.Verified;
}

/// <summary>
/// Trusted, injectable approval verifier. Implementations must be synchronous,
/// in-process and side-effect free: the policy calls this while holding its single
/// mutation gate and never performs I/O itself. A missing verifier, a non-verified
/// result or an exception denies the request as a typed approval failure; an
/// approval reference string alone is never treated as proof of user approval.
/// </summary>
public interface IPolicyApprovalVerifier
{
    ApprovalVerification Verify(ApprovalVerificationContext context);
}

public sealed record GrantRegistrationResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    string? GrantId,
    PolicyAuditEvent Audit);

public sealed record RevocationResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    int ReleasedReservations,
    int InFlightReservations,
    long ReleasedUnits,
    PolicyAuditEvent Audit);

public sealed record AuthorizationResult(
    bool Allowed,
    PolicyErrorCode ErrorCode,
    AuthorizationTicket? Ticket,
    string? GrantId,
    PolicyAuditEvent Audit);

/// <summary>
/// Read-only grant eligibility. Unlike <see cref="AuthorizationResult"/>, this
/// carries no ticket and creates no reservation. It is not permission to start
/// provider work: an execution path must still call
/// <see cref="CapabilityBudgetPolicy.Authorize"/>, reserve budget and call
/// <see cref="CapabilityBudgetPolicy.BeginExecution"/> on one retained policy
/// session before any external operation.
/// </summary>
public sealed record PolicyEligibility(
    bool Eligible,
    PolicyErrorCode ErrorCode,
    string? GrantId);

public sealed record ReservationResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    BudgetReservation? Reservation,
    bool WasIdempotent,
    PolicyAuditEvent Audit);

public sealed record SettlementResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    BudgetSettlement? Settlement,
    PolicyAuditEvent Audit);

public sealed record ReleaseResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    BudgetReservation? Reservation,
    bool WasIdempotent,
    long ReleasedUnits,
    PolicyAuditEvent Audit);

public sealed record ExecutionPermitResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    ExecutionPermit? Permit,
    BudgetReservation? Reservation,
    PolicyAuditEvent Audit);

public sealed record ExpirationRecoveryResult(
    int RecoveredReservations,
    int RetainedInFlightReservations,
    long ReleasedUnits,
    PolicyAuditEvent Audit)
{
    public PolicyErrorCode ErrorCode => Audit.Outcome;

    public bool Succeeded => Audit.Outcome == PolicyErrorCode.None;
}

public sealed record BudgetSnapshot(
    string OwnerUserId,
    string AgentId,
    BudgetCategory Category,
    long LimitUnits,
    long SettledActualUnits,
    long ReservedUnits,
    long AvailableUnits,
    long Version);

public sealed record BudgetConfigurationResult(
    bool Succeeded,
    PolicyErrorCode ErrorCode,
    BudgetSnapshot? Snapshot,
    PolicyAuditEvent Audit);
