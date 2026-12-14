using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace SW0013.AgentControlChecks;

internal static class LifecycleChecks
{
    public static async Task RunLifecycleAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);
        AgentCommandResult created = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-create",
                "Agent Lifecycle",
                budgets: [Fixtures.Budget(500)]));
        Check.True(created.Succeeded, "The lifecycle fixture Agent is created.");
        Check.Equal(AgentStatus.Paused, created.Agent!.Status, "The lifecycle Agent starts paused.");
        string grantId = created.Agent.Grants[0].GrantId;

        int pausedTickets = ids.Count("auth");
        int pausedReservations = ids.Count("res");
        ModelEligibilityResult paused = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentLifecycle, "req-life-paused")));
        Check.True(!paused.Eligible, "A paused Agent cannot authorize model work.");
        Check.Equal(AgentControlError.AgentPaused, paused.Error, "Paused denial is typed.");
        Check.Equal(pausedTickets, ids.Count("auth"), "A paused denial emits no ticket.");
        Check.Equal(pausedReservations, ids.Count("res"), "A paused denial reserves no budget.");
        Check.True(paused.Audit is not null, "A paused denial is audited.");

        AgentCommandResult resumed = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, "A paused Agent can be resumed.");
        Check.Equal(AgentStatus.Available, resumed.Agent!.Status, "Resume sets the Agent available.");
        Check.Equal(2L, resumed.Agent.Version, "Resume advances the version.");

        int allowedTickets = ids.Count("auth");
        int allowedReservations = ids.Count("res");
        ModelEligibilityResult allowed = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentLifecycle, "req-life-allowed")));
        Check.True(allowed.Eligible, "An available Agent with matching persisted grants is eligible.");
        Check.Equal(allowedTickets, ids.Count("auth"), "An eligible request emits no ticket.");
        Check.Equal(allowedReservations, ids.Count("res"), "An eligible request creates no reservation.");
        Check.Equal(grantId, allowed.GrantId, "The persisted grant is the one selected.");
        Check.True(allowed.Budget is not null, "The persisted budget partition is loaded into the policy.");
        Check.Equal(500L, allowed.Budget!.LimitUnits, "The persisted hard budget limit is used.");
        Check.Equal(500L, allowed.Budget.AvailableUnits, "No reservation exists before model work.");
        Check.Equal(0L, allowed.Budget.ReservedUnits, "Eligibility reserves no budget.");
        Check.Equal(0L, allowed.Budget.SettledActualUnits, "Eligibility settles nothing.");

        AgentCommandResult pausedAgain = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-pause",
                2,
                AgentControlOperation.Pause));
        Check.True(pausedAgain.Succeeded, "An available Agent can be paused.");
        Check.Equal(3L, pausedAgain.Agent!.Version, "Pause advances the version.");

        ModelEligibilityResult pausedAgainResult = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentLifecycle, "req-life-paused-2")));
        Check.Equal(AgentControlError.AgentPaused, pausedAgainResult.Error, "Pause blocks the next request.");

        AgentCommandResult revoked = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-revoke",
                3,
                AgentControlOperation.Revoke));
        Check.True(revoked.Succeeded, "A paused Agent can be revoked.");
        Check.Equal(AgentStatus.Revoked, revoked.Agent!.Status, "Revoke sets the terminal status.");
        Check.Equal(4L, revoked.Agent.Version, "Revoke advances the version.");
        Check.True(revoked.Agent.Grants.All(grant => grant.Revoked), "Revoke marks the persisted grants revoked.");

        int revokedTickets = ids.Count("auth");
        int revokedReservations = ids.Count("res");
        ModelEligibilityResult revokedResult = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentLifecycle, "req-life-revoked")));
        Check.Equal(AgentControlError.AgentRevoked, revokedResult.Error, "Revoke blocks the next request.");
        Check.Equal(revokedTickets, ids.Count("auth"), "A revoked denial emits no ticket.");
        Check.Equal(revokedReservations, ids.Count("res"), "A revoked denial reserves no budget.");

        AgentCommandResult resumeAfterRevoke = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-resume-revoked",
                4,
                AgentControlOperation.Resume));
        Check.Equal(AgentControlError.AgentRevoked, resumeAfterRevoke.Error, "Revoke is terminal for resume.");

        AgentCommandResult configureAfterRevoke = await harness.Service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-configure-revoked",
                4,
                Fixtures.DefaultModel));
        Check.Equal(
            AgentControlError.AgentRevoked,
            configureAfterRevoke.Error,
            "Revoke blocks configuration changes.");

        AgentAuditResult beforeRepeat = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentLifecycle);
        AgentCommandResult revokedAgain = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentLifecycle,
                "cmd-life-revoke-2",
                4,
                AgentControlOperation.Revoke));
        Check.True(revokedAgain.Succeeded, "Revoking an already revoked Agent is a no-op success.");
        Check.True(!revokedAgain.WasIdempotent, "A new command key is not a receipt replay.");
        Check.Equal(4L, revokedAgain.Agent!.Version, "A no-op revoke does not advance the version.");
        Check.True(revokedAgain.Audit is null, "A no-op revoke writes no audit event.");
        AgentAuditResult afterRepeat = await harness.Service.GetAuditAsync(
            Fixtures.OwnerA,
            Fixtures.AgentLifecycle);
        Check.Equal(beforeRepeat.Events.Count, afterRepeat.Events.Count, "A no-op revoke adds no audit.");

        Console.WriteLine("PASS  pause, resume and revoke — paused and revoked Agents fail closed");
    }

    public static async Task RunPolicyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        Harness harness = Harness.Create(connectionString, clock, ids);
        AgentCommandResult created = await harness.Service.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                "cmd-policy-create",
                "Agent Policy",
                budgets: [Fixtures.Budget(750)]));
        Check.True(created.Succeeded, "The policy fixture Agent is created.");

        AgentCommandResult resumed = await harness.Service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                "cmd-policy-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, "The policy fixture Agent is available.");

        ModelEligibilityResult allowed = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                Fixtures.Request(Fixtures.OwnerA, Fixtures.AgentPolicy, "req-policy-allowed")));
        Check.True(allowed.Eligible, "Persisted grants make a matching request eligible.");
        Check.Equal(750L, allowed.Budget!.LimitUnits, "The persisted budget limit is loaded into the policy.");
        Check.Equal(750L, allowed.Budget.AvailableUnits, "The loaded partition starts fully available.");
        Check.Equal(0L, allowed.Budget.ReservedUnits, "Eligibility reserves no budget.");
        Check.Equal(0L, allowed.Budget.SettledActualUnits, "Eligibility settles nothing.");

        ModelEligibilityResult stale = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                Fixtures.Request(
                    Fixtures.OwnerA,
                    Fixtures.AgentPolicy,
                    "req-policy-stale",
                    policyVersion: 2)));
        Check.Equal(AgentControlError.PolicyDenied, stale.Error, "A stale policy version is denied.");
        Check.Equal(PolicyErrorCode.PolicyVersionStale, stale.PolicyError, "The stale version reason is typed.");

        ModelEligibilityResult wrongCapability = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                Fixtures.Request(
                    Fixtures.OwnerA,
                    Fixtures.AgentPolicy,
                    "req-policy-capability",
                    capability: "model.embedding")));
        Check.Equal(AgentControlError.PolicyDenied, wrongCapability.Error, "An ungranted capability is denied.");
        Check.Equal(
            PolicyErrorCode.CapabilityMismatch,
            wrongCapability.PolicyError,
            "The capability mismatch reason is typed.");

        AgentReadResult snapshot = await harness.Service.GetAgentAsync(Fixtures.OwnerA, Fixtures.AgentPolicy);
        Check.True(snapshot.Found, "The policy Agent is readable for a direct policy load.");
        CapabilityBudgetPolicy policy = AgentPolicyLoader.Load(snapshot.Agent!, clock, ids);
        AuthorizationResult foreignOwner = policy.Authorize(
            Fixtures.Request(Fixtures.OwnerB, Fixtures.AgentPolicy, "req-policy-owner"));
        Check.True(!foreignOwner.Allowed, "A direct policy load denies a different owner.");
        Check.Equal(PolicyErrorCode.OwnerMismatch, foreignOwner.ErrorCode, "Owner mismatch is typed.");

        ModelEligibilityResult missingPartition = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                Fixtures.Request(
                    Fixtures.OwnerA,
                    Fixtures.AgentPolicy,
                    "req-policy-budget",
                    category: BudgetCategory.Background)));
        Check.Equal(
            PolicyErrorCode.BudgetPartitionNotFound,
            missingPartition.PolicyError,
            "A category without a persisted allocation is denied.");

        ModelEligibilityResult approvalMismatch = await harness.Service.CheckModelWorkEligibilityAsync(
            new CheckModelWorkEligibilityCommand(
                Fixtures.OwnerA,
                Fixtures.AgentPolicy,
                Fixtures.Request(
                    Fixtures.OwnerA,
                    Fixtures.AgentPolicy,
                    "req-policy-approval",
                    approvalMode: ApprovalMode.None)));
        Check.Equal(
            PolicyErrorCode.ApprovalModeMismatch,
            approvalMismatch.PolicyError,
            "A different approval mode is denied.");

        Console.WriteLine("PASS  policy loading — persisted grants and budgets gate read-only model eligibility");
    }
}
