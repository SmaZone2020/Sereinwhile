using Sereinwhile.ControlPlane;

namespace SW0013.AgentControlChecks;

internal static class RestartChecks
{
    public static async Task SeedAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);

        AgentCommandResult created = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentRestart,
                "cmd-restart-create",
                "Agent Restart",
                budgets: [Fixtures.Budget(900)]));
        Check.True(created.Succeeded, "The restart fixture Agent is created.");
        AgentCommandResult resumed = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentRestart,
                "cmd-restart-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, "The restart fixture Agent is available before the restart.");

        AgentCommandResult revokedCreate = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentRestartRevoked,
                "cmd-restart-revoked-create",
                "Agent Restart Revoked"));
        Check.True(revokedCreate.Succeeded, "The revoked restart fixture Agent is created.");
        AgentCommandResult revoked = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentRestartRevoked,
                "cmd-restart-revoke",
                1,
                AgentControlOperation.Revoke));
        Check.True(revoked.Succeeded, "The revoked restart fixture Agent is revoked before the restart.");

        Console.WriteLine("PASS  restart fixtures — available and revoked Agents persisted before restart");
    }

    public static async Task VerifyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);

        AgentReadResult available = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentRestart);
        Check.True(available.Found, "The available Agent survives the restart.");
        Check.Equal(AgentStatus.Available, available.Agent!.Status, "The available status survives the restart.");
        Check.Equal(2L, available.Agent.Version, "The persisted version survives the restart.");
        Check.Equal(900L, available.Agent.Budgets[0].LimitUnits, "The persisted budget survives the restart.");

        ModelEligibilityResult allowed = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentRestart,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentRestart, "req-restart-allowed")));
        Check.True(allowed.Eligible, "Persisted grants are eligible after the restart.");
        Check.Equal(900L, allowed.Budget!.LimitUnits, "Reloaded budget limits survive the restart.");
        Check.Equal(900L, allowed.Budget.AvailableUnits, "The reloaded budget is fully available.");
        Check.Equal(0L, allowed.Budget.ReservedUnits, "Eligibility creates no reservation after restart.");
        Check.Equal(0L, allowed.Budget.SettledActualUnits, "Eligibility settles nothing after restart.");

        AgentReadResult revoked = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentRestartRevoked);
        Check.True(revoked.Found, "The revoked Agent survives the restart.");
        Check.Equal(AgentStatus.Revoked, revoked.Agent!.Status, "The revoked status survives the restart.");
        Check.True(revoked.Agent.Grants.All(grant => grant.Revoked), "Revoked grants survive the restart.");

        ModelEligibilityResult revokedResult = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentRestartRevoked,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentRestartRevoked, "req-restart-revoked")));
        Check.Equal(AgentControlError.AgentRevoked, revokedResult.Error, "A revoked Agent still fails closed after restart.");

        AgentAuditResult audit = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentRestart);
        Check.Equal(3, audit.Events.Count, "The audit history survives the restart.");
        Check.Equal(
            AgentControlAction.ModelEligibilityAllowed,
            audit.Events[^1].Action,
            "The post-restart authorization is appended to the existing audit.");

        AgentReadResult crossOwner = await harness.Service.GetAgentAsync(
            Fixtures.OwnerB,
            Fixtures.AgentRestart);
        Check.Equal(AgentControlError.AgentNotFound, crossOwner.Error, "Owner isolation survives the restart.");

        long sentinelRows = await DbScan.CountEverywhereAsync(connectionString, Fixtures.CredentialSentinel);
        Check.Equal(0L, sentinelRows, "No credential value appears after the restart.");
        long keyNameRows = await DbScan.CountTextAsync(connectionString, "agent_audit_event", Fixtures.SecretKeyName);
        Check.Equal(0L, keyNameRows, "The audit table stays free of the host key name after the restart.");

        Console.WriteLine("PASS  restart recovery — persisted status, grants, budgets, audit and fail-closed state");
    }
}
