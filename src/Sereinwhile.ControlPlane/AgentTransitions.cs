namespace Sereinwhile.ControlPlane;

/// <summary>
/// Planned lifecycle transition. <see cref="Updated"/> null means the transition
/// failed before any write; an unchanged snapshot means an idempotent no-op that
/// still records the command receipt.
/// </summary>
internal sealed record AgentTransition(
    AgentControlError Error,
    AgentSnapshot? Updated,
    bool RevokesGrants,
    AgentControlAction Action)
{
    public static AgentTransition Failure(AgentControlError error) =>
        new(error, null, false, default);

    public static AgentTransition Changed(AgentSnapshot updated, AgentControlAction action) =>
        new(AgentControlError.None, updated, false, action);

    public static AgentTransition Unchanged(AgentSnapshot agent) =>
        new(AgentControlError.None, agent, false, default);
}

/// <summary>
/// Pure lifecycle transition rules and the version guard they share. A transition
/// never writes; the caller applies it inside one optimistic transaction.
/// </summary>
internal static class AgentTransitions
{
    public static long NextVersion(long version) =>
        version == long.MaxValue
            ? throw new InvalidOperationException("The aggregate version cannot advance further.")
            : version + 1;

    public static Func<AgentSnapshot, AgentTransition> Pause(DateTimeOffset now) => agent =>
        agent.Status switch
        {
            AgentStatus.Revoked => AgentTransition.Failure(AgentControlError.AgentRevoked),
            AgentStatus.Paused => AgentTransition.Unchanged(agent),
            _ => AgentTransition.Changed(
                agent with
                {
                    Status = AgentStatus.Paused,
                    Version = NextVersion(agent.Version),
                    UpdatedAt = now,
                },
                AgentControlAction.AgentPaused),
        };

    public static Func<AgentSnapshot, AgentTransition> Resume(DateTimeOffset now) => agent =>
        agent.Status switch
        {
            AgentStatus.Revoked => AgentTransition.Failure(AgentControlError.AgentRevoked),
            AgentStatus.Available => AgentTransition.Unchanged(agent),
            _ => AgentTransition.Changed(
                agent with
                {
                    Status = AgentStatus.Available,
                    Version = NextVersion(agent.Version),
                    UpdatedAt = now,
                },
                AgentControlAction.AgentResumed),
        };

    public static Func<AgentSnapshot, AgentTransition> Revoke(DateTimeOffset now) => agent =>
        agent.Status == AgentStatus.Revoked
            ? AgentTransition.Unchanged(agent)
            : new AgentTransition(
                AgentControlError.None,
                agent with
                {
                    Status = AgentStatus.Revoked,
                    Version = NextVersion(agent.Version),
                    UpdatedAt = now,
                    Grants = agent.Grants
                        .Select(grant => grant with { Revoked = true })
                        .ToArray(),
                },
                true,
                AgentControlAction.AgentRevoked);
}
