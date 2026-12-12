using Sereinwhile.ControlPlane;

namespace SW0013.AgentControlChecks;

internal static class ConcurrencyChecks
{
    public static async Task RunAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness first = Harness.Create(connectionString, clock, ids);
        Harness second = Harness.Create(connectionString, clock, ids);

        AgentCommandResult created = await first.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentConcurrent,
                "cmd-concurrent-create",
                "Agent Concurrent"));
        Check.True(created.Succeeded, "The concurrency fixture Agent is created.");
        AgentCommandResult resumed = await first.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConcurrent,
                "cmd-concurrent-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, "The concurrency fixture Agent is available before the race.");
        Check.Equal(2L, resumed.Agent!.Version, "Resume establishes the raced version.");

        Task<AgentCommandResult> pause = first.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConcurrent,
                "cmd-concurrent-pause",
                2,
                AgentControlOperation.Pause));
        Task<AgentCommandResult> configure = second.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConcurrent,
                "cmd-concurrent-model",
                2,
                new AgentModelConfiguration(
                    Fixtures.Provider,
                    Fixtures.AlternativeModelId,
                    Fixtures.SecretKeyName)));
        AgentCommandResult[] results = await Task.WhenAll(pause, configure);

        int successes = results.Count(result => result.Succeeded);
        int conflicts = results.Count(result => result.Error == AgentControlError.VersionConflict);
        Check.Equal(1, successes, "Exactly one command wins the version race.");
        Check.Equal(1, conflicts, "Exactly one command observes a stale version.");

        AgentCommandResult winningPause = results[0];
        AgentCommandResult winningConfigure = results[1];
        Check.True(
            winningPause.Succeeded ^ winningConfigure.Succeeded,
            "The concurrent commands cannot both win.");

        AgentReadResult current = await first.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConcurrent);
        Check.True(current.Found, "The raced Agent is readable.");
        Check.Equal(3L, current.Agent!.Version, "Exactly one version step was committed.");

        if (winningPause.Succeeded)
        {
            Check.Equal(AgentStatus.Paused, current.Agent.Status, "The pause winner is reflected.");
            Check.Equal(Fixtures.ModelId, current.Agent.Model.Model, "A losing model change is discarded.");
        }
        else
        {
            Check.Equal(AgentStatus.Available, current.Agent.Status, "Configuration does not change lifecycle state.");
            Check.Equal(Fixtures.AlternativeModelId, current.Agent.Model.Model, "The configured model is reflected.");
        }

        AgentCommandResult stale = await second.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConcurrent,
                "cmd-concurrent-stale",
                2,
                AgentControlOperation.Resume));
        Check.Equal(AgentControlError.VersionConflict, stale.Error, "A stale expected version is rejected.");
        Check.True(stale.Agent is null, "A stale command returns no aggregate.");

        AgentReadResult afterStale = await first.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConcurrent);
        Check.Equal(3L, afterStale.Agent!.Version, "A stale command does not advance the version.");

        AgentAuditResult audit = await first.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConcurrent);
        Check.Equal(3, audit.Events.Count, "Only the create, resume and winning command were audited.");

        Console.WriteLine("PASS  optimistic concurrency — one writer wins, stale versions are rejected");
    }
}
