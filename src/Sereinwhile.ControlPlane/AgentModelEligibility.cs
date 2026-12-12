using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Read-only bridge between a persisted Agent and the SW-0009 policy. It loads
/// every persisted grant and budget allocation, evaluates grant eligibility
/// without issuing a ticket, and returns the read-only budget snapshot. It never
/// reserves or settles budget, calls a provider or performs network work.
/// </summary>
internal sealed class AgentModelEligibilityEvaluator
{
    private readonly IPolicyClock _clock;
    private readonly IPolicyIdGenerator _idGenerator;
    private readonly IPolicyApprovalVerifier? _approvalVerifier;

    public AgentModelEligibilityEvaluator(
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator,
        IPolicyApprovalVerifier? approvalVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        _clock = clock;
        _idGenerator = idGenerator;
        _approvalVerifier = approvalVerifier;
    }

    /// <summary>
    /// Returns a typed eligibility decision and the loaded budget snapshot. The
    /// result carries no executable ticket and is not permission to start provider
    /// work; reservation and execution belong to the later SW-0031 session.
    /// </summary>
    public ModelEligibilityResult Evaluate(AgentSnapshot agent, AuthorizationRequest request)
    {
        CapabilityBudgetPolicy policy;
        try
        {
            policy = AgentPolicyLoader.Load(agent, _clock, _idGenerator, _approvalVerifier);
        }
        catch (AgentConfigurationException)
        {
            return ModelEligibilityResult.Denied(AgentControlError.ConfigurationInvalid);
        }

        PolicyEligibility eligibility = policy.EvaluateEligibility(request);
        if (!eligibility.Eligible || eligibility.GrantId is null)
        {
            return ModelEligibilityResult.Denied(
                AgentControlError.PolicyDenied,
                eligibility.ErrorCode);
        }

        if (!policy.TryGetBudgetSnapshot(
                request.OwnerUserId,
                request.AgentId,
                request.BudgetCategory,
                out BudgetSnapshot? budget)
            || budget is null)
        {
            return ModelEligibilityResult.Denied(
                AgentControlError.PolicyDenied,
                PolicyErrorCode.BudgetPartitionNotFound);
        }

        return new ModelEligibilityResult(
            true,
            AgentControlError.None,
            PolicyErrorCode.None,
            eligibility.GrantId,
            budget,
            null);
    }
}
