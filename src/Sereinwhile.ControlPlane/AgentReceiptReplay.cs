namespace Sereinwhile.ControlPlane;

/// <summary>
/// Durable idempotency replay for command receipts. Each lookup owns a short
/// transaction that is rolled back before any decision is returned.
/// </summary>
internal sealed class AgentReceiptReplay
{
    private readonly IAgentControlStore _store;

    public AgentReceiptReplay(IAgentControlStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public async Task<AgentCommandResult> ReplayAsync(
        string ownerUserId,
        Guid agentId,
        string commandId,
        string commandType,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
        CommandReceipt? receipt = await session.ReadReceiptAsync(
            ownerUserId,
            agentId,
            commandId,
            cancellationToken);
        if (receipt is null)
        {
            await session.RollbackAsync(CancellationToken.None);
            return AgentCommandResult.Failure(AgentControlError.StoreFailure);
        }

        if (!string.Equals(receipt.CommandType, commandType, StringComparison.Ordinal)
            || !string.Equals(receipt.PayloadHash, fingerprint, StringComparison.Ordinal))
        {
            await session.RollbackAsync(CancellationToken.None);
            return AgentCommandResult.Failure(AgentControlError.IdempotencyConflict);
        }

        AgentSnapshot? agent = await session.ReadAgentAsync(ownerUserId, agentId, cancellationToken);
        await session.RollbackAsync(CancellationToken.None);
        return agent is null
            ? AgentCommandResult.Failure(AgentControlError.AgentNotFound)
            : AgentCommandResult.Success(agent, true, null);
    }

    /// <summary>
    /// A conflicting insert may be a concurrent identical command or a different
    /// create for the same owner/agent key. The transaction has been rolled back,
    /// so the durable receipt decides which outcome is reported.
    /// </summary>
    public async Task<AgentCommandResult> ResolveInsertConflictAsync(
        string ownerUserId,
        Guid agentId,
        string commandId,
        string commandType,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
        CommandReceipt? receipt = await session.ReadReceiptAsync(
            ownerUserId,
            agentId,
            commandId,
            cancellationToken);
        await session.RollbackAsync(CancellationToken.None);
        if (receipt is not null)
        {
            return await ReplayAsync(
                ownerUserId,
                agentId,
                commandId,
                commandType,
                fingerprint,
                cancellationToken);
        }

        return AgentCommandResult.Failure(AgentControlError.AgentAlreadyExists);
    }
}
