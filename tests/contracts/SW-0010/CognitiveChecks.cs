using Sereinwhile.Cognition;

namespace SW0010.CognitiveChecks;

internal static class CognitiveChecks
{
    private const string Owner = "owner-cognition";
    private static readonly Guid AgentId = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000010");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T02:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task WakeAndCommitAsync()
    {
        var clock = new FixedTimeProvider(Now);
        var consciousness = new CountingConsciousnessWorker(new RuleBasedConsciousnessWorker());
        (InMemoryCognitiveStore store, CognitiveKernel kernel) = Create(clock, consciousness);

        CognitiveEvent userEvent = Event("evt-1", CognitiveEventKind.UserMessage, "Hello");
        EventProcessingResult first = await kernel.SubmitEventAsync(userEvent).ConfigureAwait(false);
        Check.True(!first.Duplicate, "The first event is not a duplicate.");
        Check.Equal(WakeDecisionKind.Wake, first.Wake.Kind, "A user event wakes the Agent.");
        Check.True(first.Cycle is not null, "A waking event runs one cycle.");
        Check.Equal(CognitiveErrorCode.None, first.Cycle!.Error, "The first cycle succeeds.");
        Check.Equal(CognitiveAction.Continue, first.Cycle.Decision, "Continue wins the bounded selection.");
        Check.True(first.Cycle.Commit is not null, "A non-Rest action is committed.");
        Check.Equal(CognitiveAction.Continue, first.Cycle.Commit!.Action, "The committed action is Continue.");
        Check.Equal(1L, first.Cycle.Commit.Version, "The first commit advances the blackboard to version 1.");
        Check.True(
            first.Cycle.Rejected.Any(proposal => proposal.Action == CognitiveAction.Rest),
            "The committed cycle records the rejected Rest candidate.");
        Check.Equal(1, consciousness.Calls, "Consciousness is called once for one waking event.");

        BlackboardState state = await store.ReadAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1L, state.Version, "The persisted blackboard version is 1.");
        Check.Equal("conversation", state.Focus, "Continue records the conversation focus.");
        Check.Equal(0, state.PendingReflections, "No reflection work was fabricated.");

        ProposalCommit? committed = await store.ReadCommittedAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.True(committed is not null, "The committed action is readable.");
        Check.Equal("evt-1-continue", committed!.ProposalId, "The committed proposal id is stable.");

        EventProcessingResult replay = await kernel.SubmitEventAsync(userEvent).ConfigureAwait(false);
        Check.True(replay.Duplicate, "The repeated event is an idempotent duplicate.");
        Check.Equal(WakeDecisionKind.Sleep, replay.Wake.Kind, "A duplicate event does not wake the Agent.");
        Check.True(replay.Cycle is null, "A duplicate event runs no cycle.");
        Check.Equal(1L, replay.Version, "A duplicate event does not advance the version.");
        Check.Equal(1, consciousness.Calls, "A duplicate event does not call consciousness again.");
    }

    public static async Task SleepRestAndNoActivityAsync()
    {
        var clock = new FixedTimeProvider(Now);
        var consciousness = new CountingConsciousnessWorker(new RuleBasedConsciousnessWorker());
        (_, CognitiveKernel kernel) = Create(clock, consciousness);

        await kernel.SubmitEventAsync(Event("evt-2", CognitiveEventKind.UserMessage, "Hello"))
            .ConfigureAwait(false);
        Check.Equal(1, consciousness.Calls, "The seeding event runs one cycle.");

        EventProcessingResult heartbeat = await kernel
            .SubmitEventAsync(Event("evt-hb", CognitiveEventKind.Heartbeat, "No activity"))
            .ConfigureAwait(false);
        Check.True(!heartbeat.Duplicate, "A heartbeat is recorded once.");
        Check.Equal(WakeDecisionKind.Sleep, heartbeat.Wake.Kind, "A quiet heartbeat sleeps.");
        Check.True(heartbeat.Cycle is null, "A sleeping event runs no cycle.");
        Check.Equal(1L, heartbeat.Version, "Sleep leaves the version unchanged.");
        Check.Equal(1, consciousness.Calls, "Sleep does not call consciousness.");

        CycleResult rest = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Rest(1)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, rest.Error, "Rest is a valid outcome.");
        Check.Equal(CognitiveAction.Rest, rest.Decision, "Rest is selected.");
        Check.True(rest.Commit is null, "Rest does not commit a proposal.");
        Check.Equal(1L, rest.Version, "Rest leaves the version unchanged.");

        CycleResult empty = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                Array.Empty<CognitiveProposal>(),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, empty.Error, "An empty candidate list is not an error.");
        Check.Equal(CognitiveAction.Rest, empty.Decision, "An empty candidate list rests.");
        Check.Equal(1L, empty.Version, "An empty candidate list leaves the version unchanged.");

        CycleResult dream = await kernel.RunDreamCycleAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, dream.Error, "No pending reflection is a valid dream outcome.");
        Check.Equal(CognitiveAction.Rest, dream.Decision, "No pending reflection rests.");
        Check.Equal(1L, dream.Version, "A resting dream does not advance the version.");
    }

    public static async Task VersionConflictAndRereadAsync()
    {
        var clock = new FixedTimeProvider(Now);
        (_, CognitiveKernel kernel) = Create(clock);

        await kernel.SubmitEventAsync(Event("evt-3", CognitiveEventKind.UserMessage, "Hello"))
            .ConfigureAwait(false);
        CycleResult first = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-1", CognitiveAction.Continue, 1, evidence: ["evt-3"]), Rest(1, "p-1-rest")],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, first.Error, "A current proposal commits.");
        Check.Equal(2L, first.Version, "The current proposal advances to version 2.");
        Check.True(first.Commit is not null, "The first proposal has a commit record.");
        Check.Equal("p-1", first.Commit!.ProposalId, "The first committed proposal id is stable.");

        CycleResult stale = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-stale", CognitiveAction.Continue, 1, evidence: ["evt-3"]), Rest(1, "p-stale-rest")],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.VersionConflict, stale.Error, "A stale proposal is a typed conflict.");
        Check.True(stale.Commit is null, "A stale proposal commits nothing.");
        Check.Equal(2L, stale.Version, "A stale proposal leaves the version unchanged.");

        CycleResult fresh = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-2", CognitiveAction.Continue, 2, evidence: ["evt-3"]), Rest(2, "p-2-rest")],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, fresh.Error, "A reread and reproposed action commits.");
        Check.Equal(3L, fresh.Version, "The reproposed action advances to version 3.");
        Check.Equal("p-2", fresh.Commit?.ProposalId, "The reread proposal is the committed action.");

        CycleResult rest = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Rest(3)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, rest.Error, "Rest remains a valid terminal outcome.");
        Check.Equal(CognitiveAction.Rest, rest.Decision, "Rest is selected.");
        Check.True(rest.Commit is null, "Rest does not create a committed action.");
        Check.Equal(3L, rest.Version, "Rest leaves the version unchanged.");
    }

    public static async Task WorkerBoundariesAsync()
    {
        var clock = new FixedTimeProvider(Now);
        (InMemoryCognitiveStore store, CognitiveKernel kernel) = Create(clock);

        CycleResult subconscious = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Subconscious,
                [Proposal("p-sub", CognitiveAction.Observe, 0, source: CognitiveWorkerRole.Subconscious)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.WorkerNotAllowed, subconscious.Error, "The subconscious cannot commit.");
        Check.Equal(0L, subconscious.Version, "The subconscious commit leaves version 0.");

        CycleResult execution = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Execution,
                [Proposal("p-exec", CognitiveAction.ExecuteAuthorized, 0, source: CognitiveWorkerRole.Execution)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.WorkerNotAllowed, execution.Error, "The execution worker cannot commit.");

        CycleResult dreamingAction = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Dreaming,
                [Proposal("p-dream", CognitiveAction.Continue, 0, source: CognitiveWorkerRole.Dreaming)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(
            CognitiveErrorCode.ProposalRejected,
            dreamingAction.Error,
            "Dreaming cannot propose an external action.");

        CycleResult spoofed = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-spoof", CognitiveAction.Continue, 0, source: CognitiveWorkerRole.Dreaming), Rest(0)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, spoofed.Error, "A spoofed proposal is filtered, not committed.");
        Check.Equal(CognitiveAction.Rest, spoofed.Decision, "A spoofed proposal cannot win against Rest.");
        Check.True(
            spoofed.Rejected.Any(proposal => proposal.ProposalId == "p-spoof"),
            "The spoofed proposal is reported as rejected.");

        CycleResult withoutRest = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-no-rest", CognitiveAction.Continue, 0)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(
            CognitiveErrorCode.ProposalRejected,
            withoutRest.Error,
            "Consciousness must include Rest in its candidate set.");

        CycleResult invalidRisk = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-risk", CognitiveAction.Continue, 0, risk: 2), Rest(0)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveAction.Rest, invalidRisk.Decision, "An invalid risky proposal is filtered out.");
        Check.True(
            invalidRisk.Rejected.Any(proposal => proposal.ProposalId == "p-risk"),
            "The invalid proposal is reported as rejected.");

        CycleResult invalidEvidence = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-evidence", CognitiveAction.Continue, 0, evidence: []), Rest(0)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveAction.Rest, invalidEvidence.Decision, "A non-Rest proposal needs evidence.");
        Check.True(
            invalidEvidence.Rejected.Any(proposal => proposal.ProposalId == "p-evidence"),
            "The evidence-free proposal is rejected.");

        var dreamState = new BlackboardState(Owner, AgentId, 0, null, 1, Now);
        IReadOnlyList<CognitiveProposal> dreamProposals = await new RuleBasedDreamingWorker()
            .ReflectAsync(dreamState, CancellationToken.None)
            .ConfigureAwait(false);
        Check.True(dreamProposals.Count > 0, "Dreaming proposes when reflections are pending.");
        Check.True(
            dreamProposals.All(proposal => proposal.Action is CognitiveAction.Reflect or CognitiveAction.Propose),
            "Dreaming only proposes reflection or proposal actions.");

        var seeded = new InMemoryCognitiveStore(clock, [dreamState]);
        var seededKernel = new CognitiveKernel(
            seeded,
            new RuleBasedSubconsciousWorker(),
            new RuleBasedConsciousnessWorker(),
            new RuleBasedDreamingWorker(),
            new GrantedExecutionWorker(),
            clock);
        CycleResult dream = await seededKernel.RunDreamCycleAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, dream.Error, "A dreaming commit succeeds.");
        Check.Equal(CognitiveAction.Reflect, dream.Decision, "Dreaming commits a reflection.");
        Check.Equal(1L, dream.Version, "The dreaming commit advances the version.");
        BlackboardState afterDream = await seeded.ReadAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1, afterDream.PendingReflections, "The deterministic slice does not fabricate consolidation.");
    }

    public static async Task ExecutionBoundaryAsync()
    {
        var clock = new FixedTimeProvider(Now);
        var store = new InMemoryCognitiveStore(clock);
        var kernel = new CognitiveKernel(
            store,
            new RuleBasedSubconsciousWorker(),
            new RuleBasedConsciousnessWorker(),
            new RuleBasedDreamingWorker(),
            new GrantedExecutionWorker(),
            clock);

        var executionProposal = Proposal(
            "exec-1",
            CognitiveAction.ExecuteAuthorized,
            0,
            scope: "workspace/file.txt",
            outcome: "Write one reviewed file.",
            evidence: ["evt-exec"]);
        CycleResult cycle = await kernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [executionProposal, Rest(0)],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, cycle.Error, "The authorized action commits.");
        Check.Equal(CognitiveAction.ExecuteAuthorized, cycle.Decision, "ExecuteAuthorized is selected.");
        ProposalCommit commit = cycle.Commit
            ?? throw new CheckFailedException("The execution proposal did not commit.");

        ExecutionResult missing = await kernel
            .ExecuteAsync(Owner, AgentId, commit, null, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.GrantMissing, missing.Error, "Execution requires a grant.");

        ExecutionResult expired = await kernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-expired", CognitiveAction.ExecuteAuthorized, commit.Scope, Now.AddSeconds(-1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.GrantExpired, expired.Error, "An expired grant is refused.");

        ExecutionResult invalidGrant = await kernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant(string.Empty, CognitiveAction.ExecuteAuthorized, commit.Scope, Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.InvalidRequest, invalidGrant.Error, "An empty grant id is refused.");

        ExecutionResult wrongScope = await kernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-scope", CognitiveAction.ExecuteAuthorized, "other/file.txt", Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.GrantScopeMismatch, wrongScope.Error, "A scope mismatch is refused.");

        ExecutionResult wrongAction = await kernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-action", CognitiveAction.Continue, commit.Scope, Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.GrantScopeMismatch, wrongAction.Error, "An action mismatch is refused.");

        ExecutionResult unavailable = await kernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-available", CognitiveAction.ExecuteAuthorized, commit.Scope, Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.ExecutionUnavailable, unavailable.Error, "No handler means no claimed effect.");
        BlackboardState unchanged = await store.ReadAsync(Owner, AgentId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1L, unchanged.Version, "Execution does not mutate the blackboard.");

        var calls = 0;
        var handledKernel = new CognitiveKernel(
            store,
            new RuleBasedSubconsciousWorker(),
            new RuleBasedConsciousnessWorker(),
            new RuleBasedDreamingWorker(),
            new GrantedExecutionWorker((request, _) =>
            {
                calls++;
                Check.Equal(commit.ProposalId, request.Commit.ProposalId, "The handler sees the committed action.");
                return ValueTask.FromResult(new ExecutionResult(
                    CognitiveErrorCode.None,
                    "receipt-1",
                    "The authorized handler observed one request."));
            }),
            clock);
        ExecutionResult handled = await handledKernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-ok", CognitiveAction.ExecuteAuthorized, commit.Scope, Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, handled.Error, "The authorized handler succeeds.");
        Check.Equal("receipt-1", handled.ReceiptId, "The handler receipt is returned.");
        Check.Equal(1, calls, "The handler is invoked exactly once.");

        CycleResult newer = await handledKernel.CommitProposalsAsync(
                Owner,
                AgentId,
                CognitiveWorkerRole.Consciousness,
                [Proposal("p-newer", CognitiveAction.Continue, 1, evidence: ["evt-exec"]), Rest(1, "p-newer-rest")],
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.None, newer.Error, "A newer action commits.");
        ExecutionResult stale = await handledKernel.ExecuteAsync(
                Owner,
                AgentId,
                commit,
                new ExecutionGrant("grant-ok", CognitiveAction.ExecuteAuthorized, commit.Scope, Now.AddMinutes(1)),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(CognitiveErrorCode.ProposalRejected, stale.Error, "Only the latest committed action is executable.");
        Check.Equal(1, calls, "A stale execution does not invoke the handler.");
    }

    public static void EventValidation()
    {
        var clock = new FixedTimeProvider(Now);
        (_, CognitiveKernel kernel) = Create(clock);

        Check.Throws<ArgumentException>(
            () => kernel.SubmitEventAsync(new CognitiveEvent(
                string.Empty,
                Owner,
                AgentId,
                CognitiveEventKind.UserMessage,
                "bad",
                Now)).AsTask().GetAwaiter().GetResult(),
            "An event id is required.");
        Check.Throws<ArgumentException>(
            () => kernel.SubmitEventAsync(new CognitiveEvent(
                "evt-bad-owner",
                " ",
                AgentId,
                CognitiveEventKind.UserMessage,
                "bad",
                Now)).AsTask().GetAwaiter().GetResult(),
            "A bounded owner id is required.");
        Check.Throws<ArgumentException>(
            () => kernel.SubmitEventAsync(new CognitiveEvent(
                "evt-bad-agent",
                Owner,
                Guid.Empty,
                CognitiveEventKind.UserMessage,
                "bad",
                Now)).AsTask().GetAwaiter().GetResult(),
            "An Agent id is required.");
    }

    private static (InMemoryCognitiveStore Store, CognitiveKernel Kernel) Create(
        FixedTimeProvider clock,
        IConsciousnessWorker? consciousness = null,
        IReadOnlyList<BlackboardState>? initialStates = null,
        Func<ExecutionRequest, CancellationToken, ValueTask<ExecutionResult>>? handler = null)
    {
        var store = new InMemoryCognitiveStore(clock, initialStates);
        var kernel = new CognitiveKernel(
            store,
            new RuleBasedSubconsciousWorker(),
            consciousness ?? new RuleBasedConsciousnessWorker(),
            new RuleBasedDreamingWorker(),
            new GrantedExecutionWorker(handler),
            clock);
        return (store, kernel);
    }

    private static CognitiveEvent Event(
        string id,
        CognitiveEventKind kind,
        string summary) =>
        new(id, Owner, AgentId, kind, summary, Now);

    private static CognitiveProposal Proposal(
        string id,
        CognitiveAction action,
        long version,
        CognitiveWorkerRole source = CognitiveWorkerRole.Consciousness,
        string scope = "scope",
        string outcome = "Expected outcome.",
        decimal cost = 1,
        decimal risk = 0,
        string[]? evidence = null) =>
        new(
            id,
            source,
            action,
            scope,
            outcome,
            evidence ?? [id],
            cost,
            risk,
            version);

    private static CognitiveProposal Rest(long version, string id = "rest") =>
        new(
            id,
            CognitiveWorkerRole.Consciousness,
            CognitiveAction.Rest,
            "rest",
            "No action.",
            Array.Empty<string>(),
            EstimatedCost: 0,
            ResidualRisk: 0,
            ExpectedVersion: version);
}
