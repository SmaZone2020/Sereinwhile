using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Transactional command execution for the Agent aggregate. The Agent row update
/// is conditioned on the expected version, and the command receipt and audit row
/// commit in the same transaction. A duplicate key rolls the whole transaction
/// back before the durable receipt is replayed.
/// </summary>
internal sealed class AgentMutationCoordinator
{
    private const int InitialPolicyVersion = 1;

    private readonly IAgentControlStore _store;
    private readonly IPolicyClock _clock;
    private readonly IPolicyIdGenerator _idGenerator;
    private readonly AgentReceiptReplay _receipts;

    public AgentMutationCoordinator(
        IAgentControlStore store,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        _store = store;
        _clock = clock;
        _idGenerator = idGenerator;
        _receipts = new AgentReceiptReplay(store);
    }

    public async Task<AgentCommandResult> CreateAsync(
        CreateAgentCommand command,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentCommandResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsValidCreate(command, _clock.UtcNow))
        {
            return AgentCommandResult.Failure(AgentControlError.InvalidRequest);
        }

        string fingerprint = CommandFingerprint.ForCreate(command);
        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            CommandReceipt? receipt = await session.ReadReceiptAsync(
                command.OwnerUserId,
                command.AgentId,
                command.CommandId,
                cancellationToken);
            if (receipt is not null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return await _receipts.ReplayAsync(
                    command.OwnerUserId,
                    command.AgentId,
                    command.CommandId,
                    CommandFingerprint.CreateAgent,
                    fingerprint,
                    cancellationToken);
            }

            AgentSnapshot? existing = await session.ReadAgentAsync(
                command.OwnerUserId,
                command.AgentId,
                cancellationToken);
            if (existing is not null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return AgentCommandResult.Failure(AgentControlError.AgentAlreadyExists);
            }

            DateTimeOffset now = _clock.UtcNow;
            var snapshot = new AgentSnapshot(
                command.OwnerUserId,
                command.AgentId,
                command.Name,
                AgentStatus.Paused,
                1,
                InitialPolicyVersion,
                command.Model,
                now,
                now,
                command.Grants,
                command.Budgets);
            string auditId = _idGenerator.NextId("audit");
            if (!await session.TryInsertAgentAsync(snapshot, cancellationToken))
            {
                await session.RollbackAsync(CancellationToken.None);
                return await _receipts.ResolveInsertConflictAsync(
                    command.OwnerUserId,
                    command.AgentId,
                    command.CommandId,
                    CommandFingerprint.CreateAgent,
                    fingerprint,
                    cancellationToken);
            }

            var audit = new AuditRecord(
                auditId,
                command.OwnerUserId,
                command.AgentId,
                now,
                AgentControlAction.AgentCreated,
                AgentControlError.None,
                PolicyErrorCode.None,
                1,
                null,
                null,
                null,
                null,
                0);
            if (!await session.TryInsertReceiptAsync(
                    new CommandReceipt(
                        command.OwnerUserId,
                        command.AgentId,
                        command.CommandId,
                        CommandFingerprint.CreateAgent,
                        fingerprint,
                        1,
                        now),
                    cancellationToken))
            {
                await session.RollbackAsync(CancellationToken.None);
                return await _receipts.ResolveInsertConflictAsync(
                    command.OwnerUserId,
                    command.AgentId,
                    command.CommandId,
                    CommandFingerprint.CreateAgent,
                    fingerprint,
                    cancellationToken);
            }

            await session.AppendAuditAsync(audit, cancellationToken);
            await session.CommitAsync(cancellationToken);
            return AgentCommandResult.Success(snapshot, false, audit);
        }
        catch (AgentControlStoreException)
        {
            return AgentCommandResult.Failure(AgentControlError.StoreFailure);
        }
    }

    public async Task<AgentCommandResult> ExecuteTransitionAsync(
        string commandType,
        string fingerprint,
        string ownerUserId,
        Guid agentId,
        string commandId,
        long expectedVersion,
        Func<AgentSnapshot, AgentTransition> transitionFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            CommandReceipt? receipt = await session.ReadReceiptAsync(
                ownerUserId,
                agentId,
                commandId,
                cancellationToken);
            if (receipt is not null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return await _receipts.ReplayAsync(
                    ownerUserId,
                    agentId,
                    commandId,
                    commandType,
                    fingerprint,
                    cancellationToken);
            }

            AgentSnapshot? agent = await session.ReadAgentAsync(ownerUserId, agentId, cancellationToken);
            if (agent is null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return AgentCommandResult.Failure(AgentControlError.AgentNotFound);
            }

            if (agent.Version != expectedVersion)
            {
                await session.RollbackAsync(CancellationToken.None);
                return AgentCommandResult.Failure(AgentControlError.VersionConflict);
            }

            AgentTransition transition = transitionFactory(agent);
            if (transition.Error != AgentControlError.None || transition.Updated is null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return AgentCommandResult.Failure(transition.Error);
            }

            AgentSnapshot updated = transition.Updated;
            bool changed = updated.Version != agent.Version;
            AuditRecord? audit = null;
            if (changed)
            {
                DateTimeOffset now = _clock.UtcNow;
                audit = new AuditRecord(
                    _idGenerator.NextId("audit"),
                    ownerUserId,
                    agentId,
                    now,
                    transition.Action,
                    AgentControlError.None,
                    PolicyErrorCode.None,
                    updated.Version,
                    null,
                    null,
                    null,
                    null,
                    0);
                if (transition.RevokesGrants)
                {
                    await session.MarkGrantsRevokedAsync(ownerUserId, agentId, cancellationToken);
                }

                if (!await session.TryUpdateAgentAsync(updated, expectedVersion, cancellationToken))
                {
                    await session.RollbackAsync(CancellationToken.None);
                    return AgentCommandResult.Failure(AgentControlError.VersionConflict);
                }
            }

            if (!await session.TryInsertReceiptAsync(
                    new CommandReceipt(
                        ownerUserId,
                        agentId,
                        commandId,
                        commandType,
                        fingerprint,
                        updated.Version,
                        _clock.UtcNow),
                    cancellationToken))
            {
                await session.RollbackAsync(CancellationToken.None);
                return await _receipts.ReplayAsync(
                    ownerUserId,
                    agentId,
                    commandId,
                    commandType,
                    fingerprint,
                    cancellationToken);
            }

            if (audit is not null)
            {
                await session.AppendAuditAsync(audit, cancellationToken);
            }

            await session.CommitAsync(cancellationToken);
            return AgentCommandResult.Success(updated, false, audit);
        }
        catch (AgentControlStoreException)
        {
            return AgentCommandResult.Failure(AgentControlError.StoreFailure);
        }
    }
}
