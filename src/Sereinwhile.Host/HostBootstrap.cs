using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

/// <summary>
/// Local/demo bootstrap. It creates a small, deterministic Agent roster through the
/// control plane so the browser has a real roster to select. It creates no
/// conversations, messages, citations or model activity. Only an explicit
/// SEREINWHILE_BOOTSTRAP_SCENARIO=demo enables it. Real setup remains a host-side
/// operation outside the browser boundary.
///
/// The bootstrap is idempotent: stable Agent IDs and command keys mean repeated
/// starts reuse the existing rows. A fixed, configurable demo grant expiry keeps
/// the original grant stable across restarts. The opt-in revoked seed exists only
/// to make the fail-closed revocation path visible and testable; it is not a real
/// control-plane workflow.
/// </summary>
public sealed class HostBootstrap
{
    private static readonly IReadOnlyList<SeedAgent> BaseAgents =
    [
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000001"),
            "Analyst",
            AgentStatus.Available),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000002"),
            "Empty workspace",
            AgentStatus.Available),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000003"),
            "Long context",
            AgentStatus.Available),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000004"),
            "Paused agent",
            AgentStatus.Paused),
    ];

    private static readonly SeedAgent RevokedAgent = new(
        Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000005"),
        "Revoked agent",
        AgentStatus.Revoked);

    private readonly AgentControlService _control;

    public HostBootstrap(AgentControlService control)
    {
        ArgumentNullException.ThrowIfNull(control);
        _control = control;
    }

    public async Task RunAsync(
        HostConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!string.Equals(configuration.BootstrapScenario, "demo", StringComparison.Ordinal))
        {
            return;
        }

        if (configuration.Route is null)
        {
            throw new InvalidOperationException("The demo bootstrap requires a trusted provider route.");
        }

        var model = new AgentModelConfiguration(
            configuration.Route.Provider,
            configuration.Route.ModelId,
            configuration.Route.SecretKeyName);
        IEnumerable<SeedAgent> seeds = configuration.IncludeRevokedDemoAgent
            ? BaseAgents.Append(RevokedAgent)
            : BaseAgents;
        foreach (SeedAgent seed in seeds)
        {
            var grant = new GrantDefinition(
                $"grant-{seed.AgentId:N}-chat",
                configuration.Capability,
                configuration.Operation,
                configuration.Purpose,
                ResourceScope.ForScope(configuration.ScopeId),
                configuration.DemoGrantExpiry,
                ApprovalMode.PreApproved);
            var budget = new BudgetAllocationDefinition(BudgetCategory.UserInteraction, 100_000);
            var command = new CreateAgentCommand(
                configuration.OwnerUserId,
                seed.AgentId,
                $"bootstrap-{seed.AgentId:N}-create",
                seed.Name,
                model,
                [grant],
                [budget]);
            AgentCommandResult created = await _control
                .CreateAgentAsync(command, cancellationToken)
                .ConfigureAwait(false);
            AgentSnapshot? agent = created.Agent;
            if (!created.Succeeded)
            {
                // A host route/model change alters the create fingerprint while the
                // stable demo command id and Agent row already exist. Treat that as
                // an existing seed and leave explicit model reconfiguration to Admin.
                if (created.Error is not (AgentControlError.AgentAlreadyExists
                    or AgentControlError.IdempotencyConflict))
                {
                    throw new InvalidOperationException(
                        $"The demo Agent '{seed.Name}' could not be created ({created.Error}).");
                }

                AgentReadResult read = await _control
                    .GetAgentAsync(configuration.OwnerUserId, seed.AgentId, cancellationToken)
                    .ConfigureAwait(false);
                if (!read.Found || read.Agent is null)
                {
                    throw new InvalidOperationException(
                        $"The demo Agent '{seed.Name}' could not be read ({read.Error}).");
                }

                agent = read.Agent;
            }

            if (agent is null)
            {
                throw new InvalidOperationException($"The demo Agent '{seed.Name}' is unavailable.");
            }

            // Apply the demo seed status while the Agent is still at version 1.
            // A create can commit and the process stop before the status write;
            // the next boot then sees an existing paused row. Version 1 proves
            // no operator command has run yet, so repairing the seed status is
            // safe. Any later pause/resume/revoke bumps the version and survives
            // a demo restart. An unrelated command before the repair also bumps
            // the version; that operator action wins and the seed is not reset.
            if (agent.Version == 1)
            {
                await ApplyStatusAsync(
                    configuration.OwnerUserId,
                    agent,
                    seed.DesiredStatus,
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ApplyStatusAsync(
        string ownerUserId,
        AgentSnapshot agent,
        AgentStatus desiredStatus,
        CancellationToken cancellationToken)
    {
        if (agent.Status == desiredStatus)
        {
            return;
        }

        AgentControlOperation? operation = desiredStatus switch
        {
            AgentStatus.Paused when agent.Status == AgentStatus.Available =>
                AgentControlOperation.Pause,
            AgentStatus.Available when agent.Status == AgentStatus.Paused =>
                AgentControlOperation.Resume,
            AgentStatus.Revoked when agent.Status != AgentStatus.Revoked =>
                AgentControlOperation.Revoke,
            _ => null,
        };
        if (operation is null)
        {
            return;
        }

        AgentCommandResult changed = await _control
            .ChangeStatusAsync(
                new ChangeAgentStatusCommand(
                    ownerUserId,
                    agent.AgentId,
                    $"bootstrap-{agent.AgentId:N}-{operation.Value.ToString().ToLowerInvariant()}-{agent.Version}",
                    agent.Version,
                    operation.Value),
                cancellationToken)
            .ConfigureAwait(false);
        if (!changed.Succeeded
            && changed.Error is not (AgentControlError.AgentPaused or AgentControlError.AgentRevoked))
        {
            throw new InvalidOperationException(
                $"The demo Agent '{agent.Name}' status could not be applied ({changed.Error}).");
        }
    }

    private sealed record SeedAgent(Guid AgentId, string Name, AgentStatus DesiredStatus);
}
