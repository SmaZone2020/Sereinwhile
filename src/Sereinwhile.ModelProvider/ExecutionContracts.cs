using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace Sereinwhile.ModelProvider;

/// <summary>
/// Typed execution failure. <see cref="None"/> is the only success value.
/// </summary>
public enum ModelExecutionErrorCode
{
    None = 0,
    InvalidRequest,
    InvalidConfiguration,
    AgentNotFound,
    AgentPaused,
    AgentRevoked,
    ConfigurationInvalid,
    PricingUnavailable,
    CredentialUnavailable,
    CredentialInPrompt,
    PolicyDenied,
    BudgetDenied,
    StoreFailure,
    ProviderFailure,
    UsageMissing,
    UsageInvalid,
    UsageExceedsReservation,
    UsageReceiptMissing,
    SettlementFailed,
    DeadlineExceeded,
    Cancelled,
    Unexpected,
}

/// <summary>
/// One bounded execution request. The provider endpoint, price and credential are
/// resolved from trusted host configuration and the persisted Agent; this command
/// carries no credential and no endpoint.
/// </summary>
public sealed record ModelExecutionCommand(
    string OwnerUserId,
    Guid AgentId,
    AuthorizationRequest Request,
    ModelChatRequest Chat,
    string IdempotencyKey,
    TimeSpan Deadline);

/// <summary>
/// Streaming execution events. A successful run yields started, text deltas, then
/// completed. A failure yields a single terminal failed event.
/// </summary>
public abstract record ModelExecutionEvent;

public sealed record ModelExecutionStarted(
    string ReservationId,
    string GrantId,
    long ReservedUnits,
    IReadOnlyList<PolicyAuditEvent> PolicyAudit) : ModelExecutionEvent;

public sealed record ModelExecutionDelta(string Text) : ModelExecutionEvent;

/// <summary>
/// One provider-reported source reference. The reference is emitted only when the
/// provider supplied it; execution never invents citations.
/// </summary>
public sealed record ModelExecutionSource(ModelSourceReference Source) : ModelExecutionEvent;

public sealed record ModelExecutionCompleted(
    ModelUsage Usage,
    long ActualUnits,
    BudgetSettlement Settlement,
    IReadOnlyList<PolicyAuditEvent> PolicyAudit) : ModelExecutionEvent;

public sealed record ModelExecutionFailed(ModelExecutionFailure Failure) : ModelExecutionEvent;

/// <summary>
/// Terminal failure payload. It never contains a credential, prompt body, raw
/// provider response or endpoint secret. <see cref="ReservationRetained"/> reports
/// whether budget is still held because the operation may have reached the
/// provider without validated usage.
/// </summary>
public sealed record ModelExecutionFailure(
    ModelExecutionErrorCode Code,
    string Message,
    PolicyErrorCode PolicyError = PolicyErrorCode.None,
    AgentControlError AgentError = AgentControlError.None,
    ModelProviderErrorCode ProviderError = ModelProviderErrorCode.None,
    string? ReservationId = null,
    bool ReservationRetained = false,
    IReadOnlyList<PolicyAuditEvent>? PolicyAudit = null);

/// <summary>
/// Result of settling a reservation recovered after a restart. Settlement reads
/// only the durable provider-validated usage receipt written by a completed
/// execution; the caller supplies no usage. A reservation without a receipt is
/// left in flight and reported as <see cref="ModelExecutionErrorCode.UsageReceiptMissing"/>.
/// </summary>
public sealed record ModelExecutionRecoveryResult(
    bool Succeeded,
    ModelExecutionErrorCode Error,
    PolicyErrorCode PolicyError,
    string Message,
    BudgetSettlement? Settlement,
    IReadOnlyList<PolicyAuditEvent> PolicyAudit,
    bool ReservationRetained = false);

/// <summary>
/// Agent gate read under the ledger transaction's row lock. The budget limit is
/// the persisted allocation for the requested category, or null when the Agent
/// has no partition for that category.
/// </summary>
public sealed record LedgerAgentGate(
    bool Found,
    AgentStatus Status,
    long? LimitUnits,
    AgentModelConfiguration? Model);

public sealed record LedgerReservationOutcome(
    bool Succeeded,
    PolicyErrorCode Error,
    bool WasIdempotent);

public sealed record LedgerSettlementOutcome(
    bool Succeeded,
    PolicyErrorCode Error,
    BudgetSettlement? Settlement,
    bool WasIdempotent);

/// <summary>
/// Durable provider-validated usage receipt. It is written only after a complete
/// provider stream has ended with a validated usage payload and a cost that does
/// not exceed the reservation. Recovery settlement recomputes the cost from the
/// reservation's original price snapshot and rejects a receipt that does not
/// reproduce its stored actual units.
/// </summary>
public sealed record LedgerUsageReceipt(
    string ReservationId,
    int InputTokens,
    int OutputTokens,
    long ActualUnits,
    DateTimeOffset RecordedAt);

public sealed record LedgerUsageReceiptOutcome(
    bool Succeeded,
    PolicyErrorCode Error,
    bool WasIdempotent);

/// <summary>
/// Durable budget ledger boundary. Every transaction owns one PostgreSQL
/// transaction; reservation and settlement lock the partition row so concurrent
/// requests cannot over-reserve. The adapter must never persist a credential,
/// prompt body or approval reference.
/// </summary>
public interface IExecutionLedgerStore
{
    Task<IExecutionLedgerTransaction> BeginAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default);

    Task<BudgetLedgerState?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default);
}

public interface IExecutionLedgerTransaction : IAsyncDisposable
{
    /// <summary>
    /// Locks the Agent row and reads its current status and the category limit. A
    /// concurrent pause or revoke observes or is observed by this lock.
    /// </summary>
    Task<LedgerAgentGate> LockAgentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the partition from the persisted allocation when absent and locks
    /// it, then returns the durable state including every reservation.
    /// </summary>
    Task<BudgetLedgerState> LoadOrCreatePartitionAsync(
        long allocationLimitUnits,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the reservation and checkpointed partition counters. The partition
    /// row remains locked until commit.
    /// </summary>
    Task<LedgerReservationOutcome> SaveReservationAsync(
        BudgetLedgerState state,
        BudgetLedgerReservation reservation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks the partition and one reservation and returns the durable state. Used
    /// by a recovery session to restore the policy before settlement.
    /// </summary>
    Task<BudgetLedgerState?> LockReservationAsync(
        string reservationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the provider-validated usage receipt for one reservation, scoped to
    /// this transaction's owner, Agent and category. Returns null when no receipt
    /// exists.
    /// </summary>
    Task<LedgerUsageReceipt?> ReadUsageReceiptAsync(
        string reservationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists the provider-validated usage receipt for one execution-started
    /// reservation. Only the execution service may call this after a complete
    /// validated provider stream. Repeating the same receipt is idempotent; a
    /// different receipt for the same reservation is a typed conflict.
    /// </summary>
    Task<LedgerUsageReceiptOutcome> SaveUsageReceiptAsync(
        LedgerUsageReceipt receipt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies an idempotent settlement atomically. The caller must not pass usage
    /// that has not been validated.
    /// </summary>
    Task<LedgerSettlementOutcome> SettleAsync(
        string reservationId,
        long actualUnits,
        CancellationToken cancellationToken = default);

    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Typed ledger failure. The message never contains SQL, parameters or credential
/// material; the inner exception is preserved for local diagnostics.
/// </summary>
public sealed class ExecutionLedgerStoreException : Exception
{
    public ExecutionLedgerStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
