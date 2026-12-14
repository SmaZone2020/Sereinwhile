using Sereinwhile.ControlPlane;

namespace SW0013.AgentControlChecks;

internal static class IsolationChecks
{
    public static async Task RunIsolationAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);
        AgentCommandResult alpha = await harness.Service.CreateAgentAsync(
            Fixtures.Create(Fixtures.OwnerA, Fixtures.AgentAlpha, "cmd-create-alpha", "Agent Alpha"));
        Check.True(alpha.Succeeded, "Owner A can create the first Agent.");
        Check.Equal(AgentStatus.Paused, alpha.Agent!.Status, "A new Agent starts paused.");
        Check.Equal(1L, alpha.Agent.Version, "A new Agent starts at version 1.");
        Check.Equal(1, alpha.Agent.PolicyVersion, "A new Agent starts at policy version 1.");
        Check.True(alpha.Audit is not null, "Creation returns a minimal audit event.");

        AgentCommandResult beta = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerB,
                Fixtures.AgentBeta,
                "cmd-create-beta",
                "Agent Beta",
                budgets: [Fixtures.Budget(200)]));
        Check.True(beta.Succeeded, "Owner B can create an independent Agent.");
        Check.Equal("Agent Beta", beta.Agent!.Name, "The second Agent keeps its own name.");
        Check.Equal(200L, beta.Agent.Budgets[0].LimitUnits, "The second Agent keeps its own budget.");

        AgentReadResult ownRead = await harness.Service.GetAgentAsync(Fixtures.OwnerA, Fixtures.AgentAlpha);
        Check.True(ownRead.Found, "The owner can read its Agent.");
        Check.Equal("Agent Alpha", ownRead.Agent!.Name, "Read returns the persisted Agent.");

        AgentReadResult crossRead = await harness.Service.GetAgentAsync(Fixtures.OwnerB, Fixtures.AgentAlpha);
        Check.Equal(AgentControlError.AgentNotFound, crossRead.Error, "Cross-owner read is denied as not found.");

        AgentCommandResult crossPause = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerB,
                Fixtures.AgentAlpha,
                "cmd-cross-pause",
                1,
                AgentControlOperation.Pause));
        Check.Equal(AgentControlError.AgentNotFound, crossPause.Error, "Cross-owner pause is denied.");

        AgentCommandResult crossConfigure = await harness.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerB,
                Fixtures.AgentAlpha,
                "cmd-cross-configure",
                1,
                Fixtures.DefaultModel));
        Check.Equal(AgentControlError.AgentNotFound, crossConfigure.Error, "Cross-owner configuration is denied.");

        AgentExportResult crossExport = await harness.Service.ExportAgentAsync(Fixtures.OwnerB, Fixtures.AgentAlpha);
        Check.Equal(AgentControlError.AgentNotFound, crossExport.Error, "Cross-owner export is denied.");

        AgentAuditResult crossAudit = await harness.Service.GetAuditAsync(Fixtures.OwnerB, Fixtures.AgentAlpha);
        Check.Equal(AgentControlError.AgentNotFound, crossAudit.Error, "Cross-owner audit is denied.");

        AgentReadResult unknown = await harness.Service.GetAgentAsync(Fixtures.OwnerA, Guid.NewGuid());
        Check.Equal(AgentControlError.AgentNotFound, unknown.Error, "An unknown Agent is not found.");

        Console.WriteLine("PASS  create and owner isolation — two Agents, cross-owner reads and commands denied");
    }

    public static async Task RunIdempotencyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);
        CreateAgentCommand create = Fixtures.Create(
            Fixtures.OwnerA,
            Fixtures.AgentIdempotent,
            "cmd-idem-create",
            "Agent Idem");
        AgentCommandResult first = await harness.Service.CreateAgentAsync(create);
        Check.True(first.Succeeded, "The initial create succeeds.");
        Check.True(!first.WasIdempotent, "The first create is not a replay.");

        AgentAuditResult auditAfterCreate = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentIdempotent);
        Check.Equal(1, auditAfterCreate.Events.Count, "Create writes exactly one audit event.");

        AgentCommandResult replay = await harness.Service.CreateAgentAsync(create);
        Check.True(replay.Succeeded, "An identical create retry succeeds.");
        Check.True(replay.WasIdempotent, "An identical create retry is a replay.");
        Check.Equal(1L, replay.Agent!.Version, "A replay does not advance the version.");

        AgentAuditResult auditAfterReplay = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentIdempotent);
        Check.Equal(1, auditAfterReplay.Events.Count, "A replay does not duplicate audit.");

        AgentCommandResult changed = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentIdempotent,
                "cmd-idem-create",
                "Agent Idem Changed"));
        Check.Equal(
            AgentControlError.IdempotencyConflict,
            changed.Error,
            "A changed payload under an existing key is a conflict.");

        AgentCommandResult freshKey = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentIdempotent,
                "cmd-idem-create-2",
                "Agent Idem"));
        Check.Equal(
            AgentControlError.AgentAlreadyExists,
            freshKey.Error,
            "A second create for the same owner/agent is rejected.");

        AgentCommandResult pause = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentIdempotent,
                "cmd-idem-pause",
                1,
                AgentControlOperation.Pause));
        Check.True(pause.Succeeded, "Pausing a paused Agent is a successful no-op.");
        Check.Equal(1L, pause.Agent!.Version, "A no-op pause does not advance the version.");

        AgentCommandResult pauseReplay = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentIdempotent,
                "cmd-idem-pause",
                1,
                AgentControlOperation.Pause));
        Check.True(pauseReplay.Succeeded && pauseReplay.WasIdempotent, "A repeated no-op pause is a replay.");

        AgentCommandResult pauseChanged = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentIdempotent,
                "cmd-idem-pause",
                2,
                AgentControlOperation.Pause));
        Check.Equal(
            AgentControlError.IdempotencyConflict,
            pauseChanged.Error,
            "A changed expected version under the same key is a conflict.");

        Console.WriteLine("PASS  idempotent commands — replay, changed payload and fresh-key create");
    }
}
