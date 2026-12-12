namespace Sereinwhile.ControlPlane;

/// <summary>
/// Safe configuration projection. It copies selectors, grants and budget limits
/// only; the host-side secret key reference is a name, never a credential value.
/// </summary>
internal static class AgentExportProjection
{
    public static AgentExport Map(AgentSnapshot agent) => new(
        1,
        agent.OwnerUserId,
        agent.AgentId,
        agent.Name,
        agent.Status,
        agent.Version,
        agent.PolicyVersion,
        agent.Model.Provider,
        agent.Model.Model,
        agent.Model.SecretKeyName,
        agent.CreatedAt,
        agent.UpdatedAt,
        agent.Grants
            .Select(grant => new AgentExportGrant(
                grant.GrantId,
                grant.Capability,
                grant.Operation,
                grant.Purpose,
                grant.Scope.ToString(),
                grant.ExpiresAt,
                grant.ApprovalMode,
                grant.Revoked))
            .ToArray(),
        agent.Budgets
            .Select(budget => new AgentExportBudget(budget.Category, budget.LimitUnits))
            .ToArray());
}
