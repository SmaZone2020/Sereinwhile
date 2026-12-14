namespace Sereinwhile.Policy;

/// <summary>
/// Durable snapshot of one budget partition and its reservations. It is the
/// restore input for a later policy session and the export output persisted by a
/// durable ledger adapter. It intentionally omits approval references, prompt
/// content, credentials and resource paths; only the identifiers and scope needed
/// to settle an already-authorized operation are retained.
/// </summary>
public sealed record BudgetLedgerState(
    string OwnerUserId,
    string AgentId,
    BudgetCategory Category,
    long LimitUnits,
    long SettledActualUnits,
    long ReservedUnits,
    long Version,
    IReadOnlyList<BudgetLedgerReservation> Reservations);

/// <summary>
/// Original integer price captured when the reservation was created. Recovery
/// settlement uses this snapshot, not a possibly changed current route price.
/// </summary>
public sealed record BudgetPriceSnapshot(
    long InputUnitsPerMillionTokens,
    long OutputUnitsPerMillionTokens);

/// <summary>
/// One persisted reservation. The embedded request is reconstructed without an
/// approval reference so a restored record cannot be replayed as new approval.
/// </summary>
public sealed record BudgetLedgerReservation(
    string ReservationId,
    string AuthorizationTicketId,
    string GrantId,
    AuthorizationRequest Request,
    long ReservedUnits,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string IdempotencyKey,
    ReservationState State,
    long? ActualUnits,
    DateTimeOffset? SettledAt,
    bool ExecutionStarted,
    DateTimeOffset? ExecutionStartedAt,
    string? PermitId,
    BudgetPriceSnapshot? Price = null);
