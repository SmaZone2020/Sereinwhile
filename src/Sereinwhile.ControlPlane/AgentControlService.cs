using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Application boundary for the local Agent control plane. It owns lifecycle
/// commands, idempotent command receipts, owner scoping and the read-only bridge
/// to the SW-0009 policy. It performs no model call, network request, external
/// action or background work.
///
/// Ordering is deliberate: the lifecycle gate rejects a paused or revoked Agent
/// before any persisted policy is built, and an eligible result is still only a
/// read-only policy check, not an executed or authorized provider call.
/// </summary>
public sealed class AgentControlService
{
    private readonly IAgentControlStore _store;
    private readonly IPolicyClock _clock;
    private readonly IPolicyIdGenerator _idGenerator;
    private readonly AgentMutationCoordinator _mutations;
    private readonly AgentModelEligibilityEvaluator _eligibility;

    public AgentControlService(
        IAgentControlStore store,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator,
        IPolicyApprovalVerifier? approvalVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        _store = store;
        _clock = clock;
        _idGenerator = idGenerator;
        _mutations = new AgentMutationCoordinator(store, clock, idGenerator);
        _eligibility = new AgentModelEligibilityEvaluator(clock, idGenerator, approvalVerifier);
    }

    public Task<AgentCommandResult> CreateAgentAsync(
        CreateAgentCommand command,
        CancellationToken cancellationToken = default) =>
        _mutations.CreateAsync(command, cancellationToken);

    public async Task<AgentCommandResult> ConfigureModelAsync(
        ConfigureAgentModelCommand command,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentCommandResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsValidConfigureModel(command))
        {
            return AgentCommandResult.Failure(AgentControlError.InvalidRequest);
        }

        DateTimeOffset now = _clock.UtcNow;
        return await _mutations.ExecuteTransitionAsync(
            CommandFingerprint.ConfigureModel,
            CommandFingerprint.ForConfigureModel(command),
            command.OwnerUserId,
            command.AgentId,
            command.CommandId,
            command.ExpectedVersion,
            agent => agent.Status == AgentStatus.Revoked
                ? AgentTransition.Failure(AgentControlError.AgentRevoked)
                : AgentTransition.Changed(
                    agent with
                    {
                        Model = command.Model,
                        Version = AgentTransitions.NextVersion(agent.Version),
                        UpdatedAt = now,
                    },
                    AgentControlAction.AgentModelConfigured),
            cancellationToken);
    }

    public async Task<AgentCommandResult> ChangeStatusAsync(
        ChangeAgentStatusCommand command,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentCommandResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsValidStatusChange(command))
        {
            return AgentCommandResult.Failure(AgentControlError.InvalidRequest);
        }

        DateTimeOffset now = _clock.UtcNow;
        return command.Operation switch
        {
            AgentControlOperation.Pause => await ExecuteStatusChangeAsync(
                command,
                AgentTransitions.Pause(now),
                cancellationToken),
            AgentControlOperation.Resume => await ExecuteStatusChangeAsync(
                command,
                AgentTransitions.Resume(now),
                cancellationToken),
            AgentControlOperation.Revoke => await ExecuteStatusChangeAsync(
                command,
                AgentTransitions.Revoke(now),
                cancellationToken),
            _ => AgentCommandResult.Failure(AgentControlError.InvalidRequest),
        };
    }

    /// <summary>
    /// Evaluates read-only policy eligibility for one model-work request. The
    /// persisted grants and budget allocation are loaded, the lifecycle gate is
    /// applied first, and an audit event is recorded. It issues no policy ticket,
    /// creates no reservation, spends no budget and makes no provider or network
    /// call.
    ///
    /// This result is not permission to start provider work. The future execution
    /// path (SW-0031) must create and retain one policy session through
    /// authorization, budget reservation, BeginExecution, provider work and
    /// settlement so the consumed usage is charged against the same ledger.
    /// </summary>
    public async Task<ModelEligibilityResult> CheckModelWorkEligibilityAsync(
        CheckModelWorkEligibilityCommand command,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ModelEligibilityResult.Denied(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsValidEligibilityCheck(command))
        {
            return ModelEligibilityResult.Denied(AgentControlError.InvalidRequest);
        }

        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            AgentSnapshot? agent = await session.ReadAgentAsync(
                command.OwnerUserId,
                command.AgentId,
                cancellationToken);
            if (agent is null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return ModelEligibilityResult.Denied(AgentControlError.AgentNotFound);
            }

            ModelEligibilityResult result = agent.Status switch
            {
                AgentStatus.Revoked => ModelEligibilityResult.Denied(AgentControlError.AgentRevoked),
                AgentStatus.Paused => ModelEligibilityResult.Denied(AgentControlError.AgentPaused),
                _ => _eligibility.Evaluate(agent, command.Request),
            };

            DateTimeOffset now = _clock.UtcNow;
            var audit = new AuditRecord(
                _idGenerator.NextId("audit"),
                agent.OwnerUserId,
                agent.AgentId,
                now,
                result.Eligible
                    ? AgentControlAction.ModelEligibilityAllowed
                    : AgentControlAction.ModelEligibilityDenied,
                result.Error,
                result.PolicyError,
                agent.Version,
                command.Request.Capability,
                command.Request.Operation,
                result.GrantId,
                command.Request.RequestId,
                0);
            await session.AppendAuditAsync(audit, cancellationToken);
            await session.CommitAsync(cancellationToken);
            return result with { Audit = audit };
        }
        catch (AgentControlStoreException)
        {
            return ModelEligibilityResult.Denied(AgentControlError.StoreFailure);
        }
    }

    public async Task<AgentListResult> ListAgentsAsync(
        string ownerUserId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentListResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsIdentifier(ownerUserId))
        {
            return AgentListResult.Failure(AgentControlError.InvalidRequest);
        }

        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            IReadOnlyList<AgentSnapshot> agents = await session.ReadAgentsAsync(
                ownerUserId,
                cancellationToken);
            await session.RollbackAsync(CancellationToken.None);
            return AgentListResult.Success(agents);
        }
        catch (AgentControlStoreException)
        {
            return AgentListResult.Failure(AgentControlError.StoreFailure);
        }
    }

    public async Task<AgentReadResult> GetAgentAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentReadResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return AgentReadResult.Failure(AgentControlError.InvalidRequest);
        }

        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            AgentSnapshot? agent = await session.ReadAgentAsync(ownerUserId, agentId, cancellationToken);
            await session.RollbackAsync(CancellationToken.None);
            return agent is null ? AgentReadResult.Missing() : AgentReadResult.Success(agent);
        }
        catch (AgentControlStoreException)
        {
            return AgentReadResult.Failure(AgentControlError.StoreFailure);
        }
    }

    public async Task<AgentAuditResult> GetAuditAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentAuditResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return AgentAuditResult.Failure(AgentControlError.InvalidRequest);
        }

        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            AgentSnapshot? agent = await session.ReadAgentAsync(ownerUserId, agentId, cancellationToken);
            if (agent is null)
            {
                await session.RollbackAsync(CancellationToken.None);
                return AgentAuditResult.Missing();
            }

            IReadOnlyList<AuditRecord> events = await session.ReadAuditAsync(
                ownerUserId,
                agentId,
                cancellationToken);
            await session.RollbackAsync(CancellationToken.None);
            return AgentAuditResult.Success(events);
        }
        catch (AgentControlStoreException)
        {
            return AgentAuditResult.Failure(AgentControlError.StoreFailure);
        }
    }

    public async Task<AgentExportResult> ExportAgentAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AgentExportResult.Failure(AgentControlError.Cancelled);
        }

        if (!AgentRules.IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return AgentExportResult.Failure(AgentControlError.InvalidRequest);
        }

        try
        {
            await using IAgentControlSession session = await _store.OpenSessionAsync(cancellationToken);
            AgentSnapshot? agent = await session.ReadAgentAsync(ownerUserId, agentId, cancellationToken);
            await session.RollbackAsync(CancellationToken.None);
            return agent is null
                ? AgentExportResult.Missing()
                : AgentExportResult.Success(AgentExportProjection.Map(agent));
        }
        catch (AgentControlStoreException)
        {
            return AgentExportResult.Failure(AgentControlError.StoreFailure);
        }
    }

    private async Task<AgentCommandResult> ExecuteStatusChangeAsync(
        ChangeAgentStatusCommand command,
        Func<AgentSnapshot, AgentTransition> transition,
        CancellationToken cancellationToken) =>
        await _mutations.ExecuteTransitionAsync(
            CommandFingerprint.ChangeStatus,
            CommandFingerprint.ForChangeStatus(command),
            command.OwnerUserId,
            command.AgentId,
            command.CommandId,
            command.ExpectedVersion,
            transition,
            cancellationToken);
}
