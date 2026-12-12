using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

/// <summary>
/// Local/demo bootstrap. It creates a small, deterministic Agent roster through the
/// control plane so the browser has a real roster to select. It creates no
/// conversations, messages, citations or model activity. Only an explicit
/// SEREINWHILE_BOOTSTRAP_SCENARIO=demo enables it. Real setup remains a host-side
/// operation outside the browser boundary.
/// </summary>
public sealed class HostBootstrap
{
    private static readonly IReadOnlyList<SeedAgent> Agents =
    [
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000001"),
            "Analyst",
            false),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000002"),
            "Empty workspace",
            false),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000003"),
            "Long context",
            false),
        new(
            Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000004"),
            "Paused agent",
            true),
    ];

    private static readonly DateTimeOffset GrantExpiry =
        new(2030, 12, 31, 23, 59, 59, TimeSpan.Zero);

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
        foreach (SeedAgent seed in Agents)
        {
            var grant = new GrantDefinition(
                $"grant-{seed.AgentId:N}-chat",
                configuration.Capability,
                configuration.Operation,
                configuration.Purpose,
                ResourceScope.ForScope(configuration.ScopeId),
                GrantExpiry,
                ApprovalMode.PreApproved);
            var budget = new BudgetAllocationDefinition(BudgetCategory.UserInteraction, 10_000);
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
                if (created.Error != AgentControlError.AgentAlreadyExists)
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

            await ApplyStatusAsync(
                configuration.OwnerUserId,
                agent,
                seed.Paused,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyStatusAsync(
        string ownerUserId,
        AgentSnapshot agent,
        bool paused,
        CancellationToken cancellationToken)
    {
        if (agent.Status == AgentStatus.Revoked)
        {
            return;
        }

        AgentControlOperation? operation = paused
            ? agent.Status == AgentStatus.Available ? AgentControlOperation.Pause : null
            : agent.Status == AgentStatus.Paused ? AgentControlOperation.Resume : null;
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

    private sealed record SeedAgent(Guid AgentId, string Name, bool Paused);
}
