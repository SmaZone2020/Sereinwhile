namespace Sereinwhile.ControlPlane;

/// <summary>
/// Durable idempotency receipt for one owner/agent/command key. The payload hash
/// covers the command type and its non-secret payload, so an identical retry is
/// replayed and a changed payload under the same key is rejected.
/// </summary>
public sealed record CommandReceipt(
    string OwnerUserId,
    Guid AgentId,
    string CommandId,
    string CommandType,
    string PayloadHash,
    long ResultVersion,
    DateTimeOffset RecordedAt);

/// <summary>
/// Persistence boundary for the control plane. Implementations must scope every
/// read and write by owner and Agent, and must keep the aggregate row, its
/// command receipt and its audit row in one transaction.
/// </summary>
public interface IAgentControlStore
{
    Task<IAgentControlSession> OpenSessionAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// One open transaction. Callers must either commit or roll back before disposal.
/// </summary>
public interface IAgentControlSession : IAsyncDisposable
{
    Task<AgentSnapshot?> ReadAgentAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Owner-scoped roster read. It returns every Agent owned by the caller and
    /// never another owner's Agent. Ordering is deterministic by name and id.
    /// </summary>
    Task<IReadOnlyList<AgentSnapshot>> ReadAgentsAsync(
        string ownerUserId,
        CancellationToken cancellationToken = default);

    Task<CommandReceipt?> ReadReceiptAsync(
        string ownerUserId,
        Guid agentId,
        string commandId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the Agent, its grants and its budget allocations. Returns false when
    /// the owner/agent key already exists; the transaction remains usable.
    /// </summary>
    Task<bool> TryInsertAgentAsync(AgentSnapshot agent, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the mutable Agent columns only when the stored version still equals
    /// <paramref name="expectedVersion"/>. Returns false on a stale version.
    /// </summary>
    Task<bool> TryUpdateAgentAsync(
        AgentSnapshot updated,
        long expectedVersion,
        CancellationToken cancellationToken = default);

    Task MarkGrantsRevokedAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts a command receipt. Returns false when the key already exists; the
    /// transaction remains usable.
    /// </summary>
    Task<bool> TryInsertReceiptAsync(CommandReceipt receipt, CancellationToken cancellationToken = default);

    Task AppendAuditAsync(AuditRecord audit, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditRecord>> ReadAuditAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Typed persistence failure. The message never contains SQL, parameters or
/// credential material; the inner exception is preserved for local diagnostics.
/// </summary>
public sealed class AgentControlStoreException : Exception
{
    public AgentControlStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
