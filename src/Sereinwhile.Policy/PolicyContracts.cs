namespace Sereinwhile.Policy;

/// <summary>
/// How an operation was approved when the grant was issued.
/// </summary>
public enum ApprovalMode
{
    None = 0,
    PerOperation = 1,
    PreApproved = 2,
}

/// <summary>
/// Independent hard budget partitions. A grant does not choose a partition; the
/// authorization request does, so user interaction, background, maintenance and
/// delegated task budgets never drain one another.
/// </summary>
public enum BudgetCategory
{
    UserInteraction = 0,
    Background = 1,
    Maintenance = 2,
    AuthorizedTask = 3,
}

/// <summary>
/// Explicit resource scope shape. A global scope cannot authorize a resource
/// operation and a prefix cannot authorize its parent scope.
/// </summary>
public enum ResourceScopeKind
{
    Global = 0,
    Scope = 1,
    Exact = 2,
    Prefix = 3,
}

/// <summary>
/// Reservation lifecycle. An expired in-flight reservation stays active because
/// the external operation may already have happened and cannot be recalled.
/// </summary>
public enum ReservationState
{
    Active = 0,
    Settled = 1,
    Released = 2,
    Expired = 3,
}

/// <summary>
/// Minimal audit actions. Audit payloads intentionally exclude purposes, approval
/// references, resource paths, idempotency keys and request bodies.
/// </summary>
public enum PolicyAction
{
    GrantRegistered = 0,
    GrantRevoked = 1,
    AuthorizationEvaluated = 2,
    BudgetReserved = 3,
    BudgetSettled = 4,
    BudgetReleased = 5,
    ExecutionStarted = 6,
    BudgetExpired = 7,
    BudgetConfigured = 8,
}

/// <summary>
/// Typed denial and failure reasons. <see cref="None"/> is the only success value.
/// </summary>
public enum PolicyErrorCode
{
    None = 0,
    InvalidRequest,
    Cancelled,
    GrantNotFound,
    GrantAlreadyExists,
    GrantMissing,
    GrantExpired,
    GrantRevoked,
    OwnerMismatch,
    AgentMismatch,
    CapabilityMismatch,
    ScopeMismatch,
    OperationMismatch,
    PurposeMismatch,
    ApprovalModeMismatch,
    ApprovalRequired,
    ApprovalNotVerified,
    PolicyVersionStale,
    AuthorizationNotFound,
    AuthorizationExpired,
    AuthorizationConsumed,
    BudgetPartitionNotFound,
    BudgetInsufficient,
    BudgetLimitBelowCommitted,
    BudgetVersionMismatch,
    AmountMustBePositive,
    AmountOverflow,
    ReservationNotFound,
    ReservationNotActive,
    ReservationExpired,
    ReservationInFlight,
    AlreadyStarted,
    ExecutionNotStarted,
    SettlementConflict,
    IdempotencyKeyRequired,
    IdempotencyConflict,
    IdentifierConflict,
    TimeOverflow,
}

/// <summary>
/// Nonnegative budget units. Amounts are integer minor units, never floating
/// point. The maximum is <see cref="long.MaxValue"/> and arithmetic is checked at
/// the policy boundary.
/// </summary>
public readonly record struct BudgetAmount
{
    private BudgetAmount(long units) => Units = units;

    public long Units { get; }

    public static BudgetAmount Zero => default;

    public static bool TryFromUnits(long units, out BudgetAmount amount)
    {
        if (units < 0)
        {
            amount = default;
            return false;
        }

        amount = new BudgetAmount(units);
        return true;
    }

    public static BudgetAmount FromUnits(long units) =>
        units >= 0
            ? new BudgetAmount(units)
            : throw new ArgumentOutOfRangeException(nameof(units), "Budget units cannot be negative.");
}

/// <summary>
/// Immutable resource scope. Factories reject malformed paths before the value can
/// be used for authorization. Matching is segment-aware and case-sensitive.
/// </summary>
public sealed record ResourceScope
{
    private ResourceScope(ResourceScopeKind kind, string? scopeId, string? path)
    {
        Kind = kind;
        ScopeId = scopeId;
        Path = path;
    }

    public ResourceScopeKind Kind { get; }

    public string? ScopeId { get; }

    public string? Path { get; }

    public static ResourceScope Global { get; } = new(ResourceScopeKind.Global, null, null);

    public static ResourceScope ForScope(string scopeId) =>
        TryForScope(scopeId, out ResourceScope? scope)
            ? scope!
            : throw new ArgumentException("A valid scope identifier is required.", nameof(scopeId));

    public static ResourceScope Exact(string scopeId, string path) =>
        TryExact(scopeId, path, out ResourceScope? scope)
            ? scope!
            : throw new ArgumentException("A valid scope identifier and resource path are required.", nameof(path));

    public static ResourceScope Prefix(string scopeId, string path) =>
        TryPrefix(scopeId, path, out ResourceScope? scope)
            ? scope!
            : throw new ArgumentException("A valid scope identifier and path prefix are required.", nameof(path));

    public static bool TryForScope(string? scopeId, out ResourceScope? scope)
    {
        if (!PolicyText.IsIdentifier(scopeId))
        {
            scope = null;
            return false;
        }

        scope = new ResourceScope(ResourceScopeKind.Scope, scopeId, null);
        return true;
    }

    public static bool TryExact(string? scopeId, string? path, out ResourceScope? scope)
    {
        if (!PolicyText.IsIdentifier(scopeId) || !PolicyText.IsPath(path))
        {
            scope = null;
            return false;
        }

        scope = new ResourceScope(ResourceScopeKind.Exact, scopeId, path);
        return true;
    }

    public static bool TryPrefix(string? scopeId, string? path, out ResourceScope? scope)
    {
        if (!PolicyText.IsIdentifier(scopeId) || !PolicyText.IsPath(path))
        {
            scope = null;
            return false;
        }

        scope = new ResourceScope(ResourceScopeKind.Prefix, scopeId, path);
        return true;
    }

    /// <summary>
    /// Returns true only when this grant scope covers the requested scope. Global
    /// covers global, scope covers the whole matching scope, exact covers one exact
    /// path and prefix covers that path or a descendant. No wildcard matching is
    /// implied.
    /// </summary>
    public bool Covers(ResourceScope requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        if (Kind == ResourceScopeKind.Global || requested.Kind == ResourceScopeKind.Global)
        {
            return Kind == requested.Kind;
        }

        if (!string.Equals(ScopeId, requested.ScopeId, StringComparison.Ordinal))
        {
            return false;
        }

        return Kind switch
        {
            ResourceScopeKind.Scope => true,
            ResourceScopeKind.Exact => requested.Kind == ResourceScopeKind.Exact
                && string.Equals(Path, requested.Path, StringComparison.Ordinal),
            ResourceScopeKind.Prefix => requested.Kind is ResourceScopeKind.Exact or ResourceScopeKind.Prefix
                && IsWithin(Path!, requested.Path!),
            _ => false,
        };
    }

    public override string ToString() => Kind switch
    {
        ResourceScopeKind.Global => "global",
        ResourceScopeKind.Scope => $"scope:{ScopeId}",
        ResourceScopeKind.Exact => $"exact:{ScopeId}/{Path}",
        ResourceScopeKind.Prefix => $"prefix:{ScopeId}/{Path}",
        _ => "invalid",
    };

    private static bool IsWithin(string prefix, string path) =>
        string.Equals(path, prefix, StringComparison.Ordinal)
        || path.StartsWith(prefix + "/", StringComparison.Ordinal);
}

/// <summary>
/// A grant is valid only for the exact owner, agent, capability, scope, operation,
/// purpose, approval mode and policy version it names, and only before its expiry.
/// Registration does not authorize anything by itself.
/// </summary>
public sealed record CapabilityGrant(
    string GrantId,
    string OwnerUserId,
    string AgentId,
    string Capability,
    string Operation,
    string Purpose,
    ResourceScope Scope,
    DateTimeOffset ExpiresAt,
    ApprovalMode ApprovalMode,
    int PolicyVersion,
    bool Revoked = false);

/// <summary>
/// A request is an authorization attempt, not a permission. It never carries a
/// private body; only identifiers, a scope reference and an optional approval
/// reference are supplied.
/// </summary>
public sealed record AuthorizationRequest(
    string RequestId,
    string OwnerUserId,
    string AgentId,
    string Capability,
    string Operation,
    string Purpose,
    ResourceScope Scope,
    ApprovalMode ApprovalMode,
    int PolicyVersion,
    BudgetCategory BudgetCategory,
    string? ApprovalReference = null,
    string? GrantId = null);

/// <summary>
/// Short-lived, one-use authorization-to-reserve ticket bound to the exact request
/// and selected grant.
/// </summary>
public sealed record AuthorizationTicket(
    string TicketId,
    string GrantId,
    AuthorizationRequest Request,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Public reservation snapshot. A reservation is created only after current grant
/// revalidation and under the same gate as revocation.
/// </summary>
public sealed record BudgetReservation(
    string ReservationId,
    string AuthorizationTicketId,
    string GrantId,
    string RequestId,
    string OwnerUserId,
    string AgentId,
    BudgetCategory Category,
    long ReservedUnits,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    ReservationState State,
    long? ActualUnits,
    bool ExecutionStarted,
    DateTimeOffset? ExecutionStartedAt,
    string IdempotencyKey);

/// <summary>
/// Settlement result. <paramref name="ReleasedUnits"/> is the unused part of the
/// reservation; <paramref name="AdditionalUnits"/> is a bounded overage charged
/// from remaining partition capacity.
/// </summary>
public sealed record BudgetSettlement(
    string ReservationId,
    long ReservedUnits,
    long ActualUnits,
    long ReleasedUnits,
    long AdditionalUnits,
    bool WasIdempotent,
    DateTimeOffset SettledAt);

/// <summary>
/// One-time permit. Once this is returned, the external operation is considered in
/// flight and revocation cannot recall or release it.
/// </summary>
public sealed record ExecutionPermit(
    string PermitId,
    string ReservationId,
    string GrantId,
    DateTimeOffset StartedAt);

/// <summary>
/// Initial hard limit for one owner/agent/category partition.
/// </summary>
public sealed record BudgetAllocation(
    string OwnerUserId,
    string AgentId,
    BudgetCategory Category,
    BudgetAmount Limit);

/// <summary>
/// Minimal immutable audit record. It must not contain secrets, private body
/// content, resource paths, purposes or approval references.
/// </summary>
public sealed record PolicyAuditEvent(
    string AuditId,
    DateTimeOffset OccurredAt,
    PolicyAction Action,
    PolicyErrorCode Outcome,
    int PolicyVersion,
    string? OwnerUserId,
    string? AgentId,
    string? Capability,
    string? Operation,
    string? RequestId,
    string? GrantId,
    string? ReservationId,
    long AmountUnits);

internal static class PolicyText
{
    public static bool IsIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return false;
            }

            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or ':' or '/' or '@'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsPath(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 512)
        {
            return false;
        }

        if (value[0] == '/' || value[^1] == '/' || value.Contains('\\') || value.Contains(':'))
        {
            return false;
        }

        if (value.Any(char.IsControl))
        {
            return false;
        }

        foreach (string segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }
        }

        return true;
    }
}
