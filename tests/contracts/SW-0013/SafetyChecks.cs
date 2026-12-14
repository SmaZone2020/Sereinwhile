using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace SW0013.AgentControlChecks;

internal static class SafetyChecks
{
    public static async Task RunSecretSafetyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);
        AgentCommandResult rejected = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentRejectedSecret,
                "cmd-secret-rejected",
                "Agent Rejected Secret",
                model: new AgentModelConfiguration(
                    Fixtures.Provider,
                    Fixtures.ModelId,
                    Fixtures.CredentialSentinel)));
        Check.Equal(
            AgentControlError.InvalidRequest,
            rejected.Error,
            "A credential-shaped value is rejected as a secret key name.");
        AgentReadResult rejectedRead = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentRejectedSecret);
        Check.Equal(AgentControlError.AgentNotFound, rejectedRead.Error, "A rejected create stores nothing.");

        AgentCommandResult rejectedModel = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentRejectedModel,
                "cmd-model-rejected",
                "Agent Rejected Model",
                model: new AgentModelConfiguration(
                    Fixtures.Provider,
                    Fixtures.CredentialSentinel,
                    Fixtures.SecretKeyName)));
        Check.Equal(
            AgentControlError.InvalidRequest,
            rejectedModel.Error,
            "A credential-shaped value is rejected as a model identifier.");
        AgentReadResult rejectedModelRead = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentRejectedModel);
        Check.Equal(AgentControlError.AgentNotFound, rejectedModelRead.Error, "A rejected model create stores nothing.");
        Check.Equal(
            0L,
            await DbScan.CountTextAsync(connectionString, "agent_command_receipt", "cmd-model-rejected"),
            "A rejected model create writes no command receipt.");

        AgentCommandResult created = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentSecret,
                "cmd-secret-create",
                "Agent Secret"));
        Check.True(created.Succeeded, "A host-side key name is accepted.");

        AgentCommandResult configureTarget = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentConfigureModel,
                "cmd-model-configure-create",
                "Agent Configure Model"));
        Check.True(configureTarget.Succeeded, "The configure regression Agent is created.");

        AgentCommandResult configured = await harness.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConfigureModel,
                "cmd-model-configure-valid",
                1,
                new AgentModelConfiguration(
                    Fixtures.Provider,
                    Fixtures.AlternativeModelId,
                    Fixtures.SecretKeyName)));
        Check.True(configured.Succeeded, "An ordinary model identifier is accepted.");
        Check.Equal(2L, configured.Agent!.Version, "A valid model configuration advances the version.");

        AgentAuditResult auditBeforeRejectedConfigure = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConfigureModel);
        AgentCommandResult rejectedConfigure = await harness.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerA,
                Fixtures.AgentConfigureModel,
                "cmd-model-configure-rejected",
                2,
                new AgentModelConfiguration(
                    Fixtures.Provider,
                    Fixtures.CredentialSentinel,
                    Fixtures.SecretKeyName)));
        Check.Equal(
            AgentControlError.InvalidRequest,
            rejectedConfigure.Error,
            "A credential-shaped value is rejected as a configured model identifier.");
        AgentReadResult afterRejectedConfigure = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConfigureModel);
        Check.Equal(2L, afterRejectedConfigure.Agent!.Version, "A rejected configure does not advance the version.");
        Check.Equal(
            Fixtures.AlternativeModelId,
            afterRejectedConfigure.Agent.Model.Model,
            "A rejected configure keeps the previous model identifier.");
        AgentAuditResult auditAfterRejectedConfigure = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentConfigureModel);
        Check.Equal(
            auditBeforeRejectedConfigure.Events.Count,
            auditAfterRejectedConfigure.Events.Count,
            "A rejected configure writes no audit event.");
        Check.Equal(
            0L,
            await DbScan.CountTextAsync(connectionString, "agent_command_receipt", "cmd-model-configure-rejected"),
            "A rejected configure writes no command receipt.");

        AgentExportResult export = await harness.Service.ExportAgentAsync(Fixtures.OwnerA, Fixtures.AgentSecret);
        Check.True(export.Found && export.Export is not null, "The secret fixture Agent exports.");
        Check.Equal(Fixtures.SecretKeyName, export.Export!.SecretKeyName, "Export contains only the key name.");

        string exportJson = AgentExportSerializer.Serialize(export.Export);
        Check.True(!exportJson.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal), "Export has no credential value.");
        Check.True(exportJson.Contains(Fixtures.SecretKeyName, StringComparison.Ordinal), "Export names the host key.");

        AgentAuditResult audit = await harness.Service.GetAuditAsync(Fixtures.OwnerA, Fixtures.AgentSecret);
        Check.True(audit.Found, "The secret fixture audit is readable.");
        string auditText = string.Join("\n", audit.Events.Select(DbScan.AuditText));
        Check.True(!auditText.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal), "Audit has no credential value.");
        Check.True(!auditText.Contains(Fixtures.SecretKeyName, StringComparison.Ordinal), "Audit omits the host key name.");

        long sentinelRows = await DbScan.CountEverywhereAsync(connectionString, Fixtures.CredentialSentinel);
        Check.Equal(0L, sentinelRows, "No table contains the rejected credential value.");
        long keyNameRows = await DbScan.CountTextAsync(connectionString, "agent_audit_event", Fixtures.SecretKeyName);
        Check.Equal(0L, keyNameRows, "The audit table does not contain the host key name.");

        string? storedKeyName = await DbScan.ScalarAsync(
            connectionString,
            "SELECT secret_key_name FROM sereinwhile.agent_instance WHERE owner_user_id = @owner AND agent_id = @agent",
            Fixtures.OwnerA,
            Fixtures.AgentSecret);
        Check.Equal(Fixtures.SecretKeyName, storedKeyName, "Only the key reference is stored.");

        Console.WriteLine("PASS  secret safety — credential-shaped input rejected, export and audit are secret-free");
    }

    public static async Task RunInvalidAndCancellationAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);

        var invalidCommands = new (string Name, CreateAgentCommand Command)[]
        {
            (
                "empty name",
                Fixtures.Create(Fixtures.OwnerA, Fixtures.AgentInvalid, "cmd-invalid-name", string.Empty)),
            (
                "no grants",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-grants",
                    "Agent Invalid",
                    grants: Array.Empty<GrantDefinition>())),
            (
                "no budgets",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-budgets",
                    "Agent Invalid",
                    budgets: Array.Empty<BudgetAllocationDefinition>())),
            (
                "duplicate grant",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-duplicate-grant",
                    "Agent Invalid",
                    grants: [Fixtures.Grant("grant-duplicate"), Fixtures.Grant("grant-duplicate")])),
            (
                "duplicate budget",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-duplicate-budget",
                    "Agent Invalid",
                    budgets: [Fixtures.Budget(), Fixtures.Budget()])),
            (
                "expired grant",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-expired",
                    "Agent Invalid",
                    grants: [Fixtures.Grant("grant-expired", expiresAt: Fixtures.Start.AddMinutes(-1))])),
            (
                "uppercase provider",
                Fixtures.Create(
                    Fixtures.OwnerA,
                    Fixtures.AgentInvalid,
                    "cmd-invalid-provider",
                    "Agent Invalid",
                    model: new AgentModelConfiguration("OpenAI", Fixtures.ModelId, Fixtures.SecretKeyName))),
        };

        foreach ((string name, CreateAgentCommand command) in invalidCommands)
        {
            AgentCommandResult result = await harness.Service.CreateAgentAsync(command);
            Check.Equal(AgentControlError.InvalidRequest, result.Error, $"The {name} create is invalid.");
        }

        AgentReadResult invalidRead = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentInvalid);
        Check.Equal(AgentControlError.AgentNotFound, invalidRead.Error, "Invalid creates store no Agent.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        AgentCommandResult cancelledCreate = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentCancelled,
                "cmd-cancelled-create",
                "Agent Cancelled"),
            cancelled.Token);
        Check.Equal(AgentControlError.Cancelled, cancelledCreate.Error, "A cancelled create is typed.");
        AgentReadResult cancelledRead = await harness.Service.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentCancelled);
        Check.Equal(AgentControlError.AgentNotFound, cancelledRead.Error, "A cancelled create stores nothing.");

        AgentAuditResult auditBefore = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentSecret);
        AgentCommandResult cancelledPause = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentSecret,
                "cmd-cancelled-pause",
                1,
                AgentControlOperation.Pause),
            cancelled.Token);
        Check.Equal(AgentControlError.Cancelled, cancelledPause.Error, "A cancelled pause is typed.");

        AgentCommandResult cancelledConfigure = await harness.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerA,
                Fixtures.AgentSecret,
                "cmd-cancelled-configure",
                1,
                Fixtures.DefaultModel),
            cancelled.Token);
        Check.Equal(AgentControlError.Cancelled, cancelledConfigure.Error, "A cancelled configure is typed.");

        ModelEligibilityResult cancelledEligibility = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentSecret,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentSecret, "req-cancelled")),
            cancelled.Token);
        Check.Equal(AgentControlError.Cancelled, cancelledEligibility.Error, "A cancelled eligibility check is typed.");
        Check.True(
            typeof(ModelEligibilityResult).GetProperty("Ticket") is null,
            "The eligibility result type carries no executable ticket.");
        Check.True(
            typeof(ModelEligibilityResult).GetProperty("Reservation") is null,
            "The eligibility result type carries no reservation.");

        AgentReadResult unchanged = await harness.Service.GetAgentAsync(Fixtures.OwnerA, Fixtures.AgentSecret);
        Check.Equal(1L, unchanged.Agent!.Version, "Cancelled commands do not advance the version.");
        AgentAuditResult auditAfter = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentSecret);
        Check.Equal(auditBefore.Events.Count, auditAfter.Events.Count, "Cancelled commands add no audit.");

        var unavailable = new AgentControlService(
            new AgentControlStore(
                "Host=127.0.0.1;Port=1;Database=sw0013_missing;Username=none;Timeout=1;Pooling=false"),
            clock,
            ids);
        AgentCommandResult storeFailure = await unavailable.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentStoreFailure,
                "cmd-store-failure",
                "Agent Store Failure"));
        Check.Equal(AgentControlError.StoreFailure, storeFailure.Error, "An unavailable store is a typed failure.");
        AgentReadResult storeFailureRead = await unavailable.GetAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentStoreFailure);
        Check.Equal(AgentControlError.StoreFailure, storeFailureRead.Error, "Reads fail closed on store failure.");
        Check.True(
            !AgentControlStore.IsStoreUnavailable(new InvalidOperationException("programming error")),
            "A plain programming InvalidOperationException is not a store outage.");
        Check.True(
            AgentControlStore.IsStoreUnavailable(
                new InvalidOperationException("transient", new NpgsqlException("connection failed"))),
            "A provider-wrapped database failure is a store outage.");
        Check.True(
            AgentControlStore.IsStoreUnavailable(new NpgsqlException("connection failed")),
            "A direct database exception is a store outage.");

        Console.WriteLine("PASS  invalid and cancelled commands — no partial writes, store failure is typed");
    }

    public static async Task RunAuditAndExportAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);

        AgentAuditResult audit = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentLifecycle);
        Check.True(audit.Found, "The lifecycle audit is readable.");
        var expected = new[]
        {
            AgentControlAction.AgentCreated,
            AgentControlAction.ModelEligibilityDenied,
            AgentControlAction.AgentResumed,
            AgentControlAction.ModelEligibilityAllowed,
            AgentControlAction.AgentPaused,
            AgentControlAction.ModelEligibilityDenied,
            AgentControlAction.AgentRevoked,
            AgentControlAction.ModelEligibilityDenied,
        };
        Check.Equal(expected.Length, audit.Events.Count, "The lifecycle audit has one event per effect.");
        for (int index = 0; index < expected.Length; index++)
        {
            Check.Equal(expected[index], audit.Events[index].Action, $"Audit event {index} keeps its order.");
            Check.Equal(Fixtures.OwnerA, audit.Events[index].OwnerUserId, "Audit stays owner scoped.");
            Check.Equal(Fixtures.AgentLifecycle, audit.Events[index].AgentId, "Audit stays Agent scoped.");
        }

        Check.True(
            !string.Join("\n", audit.Events.Select(DbScan.AuditText))
                .Contains(Fixtures.SecretKeyName, StringComparison.Ordinal),
            "The lifecycle audit contains no host key name.");

        AgentExportResult export = await harness.Service.ExportAgentAsync(
            Fixtures.OwnerA,
            Fixtures.AgentPolicy);
        Check.True(export.Found && export.Export is not null, "The policy Agent exports.");
        AgentExport exported = export.Export!;
        Check.Equal(AgentStatus.Available, exported.Status, "Export reflects the persisted status.");
        Check.Equal(2L, exported.Version, "Export reflects the persisted version.");
        Check.Equal(1, exported.Grants.Count, "Export contains the persisted grant.");
        Check.Equal(1, exported.Budgets.Count, "Export contains the persisted budget.");
        Check.Equal(750L, exported.Budgets[0].LimitUnits, "Export contains the hard budget limit.");
        Check.Equal(Fixtures.Provider, exported.Provider, "Export contains the provider selector.");
        Check.Equal(Fixtures.ModelId, exported.Model, "Export contains the model selector.");
        Check.Equal(Fixtures.SecretKeyName, exported.SecretKeyName, "Export contains the key reference only.");

        string json = AgentExportSerializer.Serialize(exported);
        Check.True(!json.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal), "Export contains no credential value.");
        Check.True(json.Contains("\"schemaVersion\":1", StringComparison.Ordinal), "Export is versioned.");

        Console.WriteLine("PASS  audit and export — ordered minimal audit and secret-free configuration export");
    }
}
