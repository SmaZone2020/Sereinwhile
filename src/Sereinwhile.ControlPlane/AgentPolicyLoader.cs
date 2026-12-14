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

        RegisterGrants(policy, agent, policyAgentId);
        return policy;
    }

    /// <summary>
    /// Builds one policy session for a single budget category from a durable ledger
    /// snapshot. The allocation limit and the restored partition must agree, and
    /// every persisted grant is loaded before authorization. This is the restore
    /// path used by a provider execution session after a process restart or before
    /// settling an in-flight reservation.
    /// </summary>
    public static CapabilityBudgetPolicy Load(
        AgentSnapshot agent,
        BudgetLedgerState ledger,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator,
        IPolicyApprovalVerifier? approvalVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);

        string policyAgentId = agent.AgentId.ToString("D");
        if (!string.Equals(ledger.OwnerUserId, agent.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(ledger.AgentId, policyAgentId, StringComparison.Ordinal))
        {
            throw new AgentConfigurationException("The restored budget ledger belongs to another Agent.");
        }

        BudgetAllocationDefinition? allocation = agent.Budgets
            .FirstOrDefault(budget => budget.Category == ledger.Category);
        if (allocation is null || allocation.LimitUnits != ledger.LimitUnits)
        {
            throw new AgentConfigurationException(
                "The restored budget ledger does not match the persisted allocation.");
        }

        if (!BudgetAmount.TryFromUnits(ledger.LimitUnits, out BudgetAmount amount))
        {
            throw new AgentConfigurationException("Persisted budget allocations are invalid.");
        }

        CapabilityBudgetPolicy policy;
        try
        {
            policy = new CapabilityBudgetPolicy(
                agent.PolicyVersion,
                [new BudgetAllocation(agent.OwnerUserId, policyAgentId, ledger.Category, amount)],
                clock,
                idGenerator,
                approvalVerifier: approvalVerifier,
                restoredLedger: [ledger]);
        }
        catch (ArgumentException exception)
        {
            throw new AgentConfigurationException("The restored budget ledger is invalid.", exception);
        }

        RegisterGrants(policy, agent, policyAgentId);
        return policy;
    }

    private static void RegisterGrants(
        CapabilityBudgetPolicy policy,
        AgentSnapshot agent,
        string policyAgentId)
    {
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
