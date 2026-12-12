using Sereinwhile.Policy;

namespace Sereinwhile.ControlPlane;

/// <summary>
/// Builds a fresh SW-0009 policy for exactly one persisted Agent. Every grant and
/// every hard budget allocation stored for the Agent is loaded before the policy
/// can authorize anything. A malformed or duplicate persisted row fails closed
/// with <see cref="AgentConfigurationException"/>.
/// </summary>
public static class AgentPolicyLoader
{
    public static CapabilityBudgetPolicy Load(
        AgentSnapshot agent,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator,
        IPolicyApprovalVerifier? approvalVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);

        string policyAgentId = agent.AgentId.ToString("D");
        var allocations = new List<BudgetAllocation>(agent.Budgets.Count);
        foreach (BudgetAllocationDefinition budget in agent.Budgets)
        {
            if (!BudgetAmount.TryFromUnits(budget.LimitUnits, out BudgetAmount amount))
            {
                throw new AgentConfigurationException("Persisted budget allocations are invalid.");
            }

            allocations.Add(new BudgetAllocation(
                agent.OwnerUserId,
                policyAgentId,
                budget.Category,
                amount));
        }

        CapabilityBudgetPolicy policy;
        try
        {
            policy = new CapabilityBudgetPolicy(
                agent.PolicyVersion,
                allocations,
                clock,
                idGenerator,
                approvalVerifier: approvalVerifier);
        }
        catch (ArgumentException exception)
        {
            throw new AgentConfigurationException("Persisted budget allocations are invalid.", exception);
        }

        foreach (GrantDefinition grant in agent.Grants)
        {
            var policyGrant = new CapabilityGrant(
                grant.GrantId,
                agent.OwnerUserId,
                policyAgentId,
                grant.Capability,
                grant.Operation,
                grant.Purpose,
                grant.Scope,
                grant.ExpiresAt,
                grant.ApprovalMode,
                agent.PolicyVersion,
                grant.Revoked);
            GrantRegistrationResult registration = policy.RegisterGrant(policyGrant);
            if (!registration.Succeeded)
            {
                throw new AgentConfigurationException(
                    $"Persisted grant could not be loaded ({registration.ErrorCode}).");
            }
        }

        return policy;
    }
}

/// <summary>
/// Typed configuration failure. The message contains no persisted value and no
/// credential material.
/// </summary>
public sealed class AgentConfigurationException : Exception
{
    public AgentConfigurationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
