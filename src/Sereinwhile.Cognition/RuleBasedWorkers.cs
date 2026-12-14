namespace Sereinwhile.Cognition;

/// <summary>
/// Deterministic subconscious rules. A heartbeat with no pending reflection
/// sleeps; user, external and reflection events wake exactly one bounded cycle.
/// </summary>
public sealed class RuleBasedSubconsciousWorker : ISubconsciousWorker
{
    public ValueTask<WakeDecision> ObserveAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(cognitiveEvent);

        WakeDecision decision = cognitiveEvent.Kind switch
        {
            CognitiveEventKind.Heartbeat when state.PendingReflections > 0 =>
                WakeDecision.Wake(
                    "A pending reflection is due.",
                    [$"reflection-{state.Version}"]),
            CognitiveEventKind.Heartbeat =>
                WakeDecision.Sleep("No activity requires a cycle."),
            CognitiveEventKind.ReflectionDue =>
                WakeDecision.Wake("An offline reflection was requested.", [cognitiveEvent.EventId]),
            _ => WakeDecision.Wake(
                "The event requires one bounded cycle.",
                [cognitiveEvent.EventId]),
        };
        return ValueTask.FromResult(decision);
    }
}

/// <summary>
/// Deterministic consciousness stub for the kernel slice. It is deliberately
/// rule-based, not an LLM: it produces a small bounded candidate set and always
/// includes Rest. SW-0011 replaces the selection score with the motivation model.
/// </summary>
public sealed class RuleBasedConsciousnessWorker : IConsciousnessWorker
{
    public ValueTask<IReadOnlyList<CognitiveProposal>> ProposeAsync(
        BlackboardState state,
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(cognitiveEvent);

        var proposals = new List<CognitiveProposal>(capacity: 4);
        if (cognitiveEvent.Kind == CognitiveEventKind.UserMessage)
        {
            Add(
                proposals,
                cognitiveEvent,
                state.Version,
                CognitiveAction.Continue,
                "conversation",
                "Continue the current conversation.",
                estimatedCost: 1,
                evidence: cognitiveEvent.EventId);
        }
        else if (state.Focus is not null)
        {
            Add(
                proposals,
                cognitiveEvent,
                state.Version,
                CognitiveAction.Continue,
                state.Focus,
                "Continue the current focus.",
                estimatedCost: 1,
                evidence: cognitiveEvent.EventId);
        }

        if (cognitiveEvent.Kind is CognitiveEventKind.UserMessage
            or CognitiveEventKind.ExternalSignal)
        {
            Add(
                proposals,
                cognitiveEvent,
                state.Version,
                CognitiveAction.Explore,
                "unknowns",
                "Inspect unresolved context.",
                estimatedCost: 2,
                evidence: cognitiveEvent.EventId);
        }

        if (cognitiveEvent.Kind is CognitiveEventKind.ExternalSignal
            or CognitiveEventKind.ReflectionDue)
        {
            Add(
                proposals,
                cognitiveEvent,
                state.Version,
                CognitiveAction.Observe,
                "environment",
                "Observe the external signal.",
                estimatedCost: 0.5m,
                evidence: cognitiveEvent.EventId);
        }

        if (cognitiveEvent.Kind == CognitiveEventKind.ReflectionDue)
        {
            Add(
                proposals,
                cognitiveEvent,
                state.Version,
                CognitiveAction.Learn,
                "memory",
                "Consolidate verified learning.",
                estimatedCost: 1,
                evidence: cognitiveEvent.EventId);
        }

        // Rest is always eligible and never produces external activity.
        proposals.Add(new CognitiveProposal(
            $"{cognitiveEvent.EventId}-rest",
            CognitiveWorkerRole.Consciousness,
            CognitiveAction.Rest,
            "rest",
            "No action.",
            Array.Empty<string>(),
            EstimatedCost: 0,
            ResidualRisk: 0,
            ExpectedVersion: state.Version));
        return ValueTask.FromResult<IReadOnlyList<CognitiveProposal>>(proposals);
    }

    private static void Add(
        List<CognitiveProposal> proposals,
        CognitiveEvent cognitiveEvent,
        long version,
        CognitiveAction action,
        string scope,
        string expectedOutcome,
        decimal estimatedCost,
        string evidence)
    {
        proposals.Add(new CognitiveProposal(
            $"{cognitiveEvent.EventId}-{action.ToString().ToLowerInvariant()}",
            CognitiveWorkerRole.Consciousness,
            action,
            scope,
            expectedOutcome,
            [evidence],
            estimatedCost,
            ResidualRisk: 0,
            ExpectedVersion: version));
    }
}

/// <summary>
/// Deterministic dreaming stub. It proposes one reflection when work is pending
/// and never proposes an external action.
/// </summary>
public sealed class RuleBasedDreamingWorker : IDreamingWorker
{
    public ValueTask<IReadOnlyList<CognitiveProposal>> ReflectAsync(
        BlackboardState state,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);

        if (state.PendingReflections <= 0)
        {
            return ValueTask.FromResult<IReadOnlyList<CognitiveProposal>>(
                Array.Empty<CognitiveProposal>());
        }

        var proposal = new CognitiveProposal(
            $"dream-{state.Version}-reflect",
            CognitiveWorkerRole.Dreaming,
            CognitiveAction.Reflect,
            "memory",
            "Consolidate pending reflections.",
            [$"reflection-{state.Version}"],
            EstimatedCost: 1,
            ResidualRisk: 0,
            ExpectedVersion: state.Version);
        return ValueTask.FromResult<IReadOnlyList<CognitiveProposal>>([proposal]);
    }
}

/// <summary>
/// Execution boundary for explicitly granted actions. With no handler the result
/// is <see cref="CognitiveErrorCode.ExecutionUnavailable"/>; it never fabricates
/// an external effect. The handler receives no cognitive store.
/// </summary>
public sealed class GrantedExecutionWorker : IExecutionWorker
{
    private readonly Func<ExecutionRequest, CancellationToken, ValueTask<ExecutionResult>>? _handler;

    public GrantedExecutionWorker(
        Func<ExecutionRequest, CancellationToken, ValueTask<ExecutionResult>>? handler = null)
    {
        _handler = handler;
    }

    public async ValueTask<ExecutionResult> ExecuteAsync(
        ExecutionRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);

        if (request.Commit.Action != CognitiveAction.ExecuteAuthorized)
        {
            return new ExecutionResult(
                CognitiveErrorCode.ActionNotExecutable,
                string.Empty,
                "Only an authorized execution proposal can enter the execution boundary.");
        }

        if (request.Grant is null)
        {
            return new ExecutionResult(
                CognitiveErrorCode.GrantMissing,
                string.Empty,
                "An explicit execution grant is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Grant.GrantId)
            || request.Grant.GrantId.Length > 128)
        {
            return new ExecutionResult(
                CognitiveErrorCode.InvalidRequest,
                string.Empty,
                "The execution grant id is invalid.");
        }

        if (request.Grant.Action != request.Commit.Action
            || !string.Equals(request.Grant.Scope, request.Commit.Scope, StringComparison.Ordinal))
        {
            return new ExecutionResult(
                CognitiveErrorCode.GrantScopeMismatch,
                string.Empty,
                "The grant does not match the committed action and scope.");
        }

        if (request.Grant.ExpiresAt <= request.Now)
        {
            return new ExecutionResult(
                CognitiveErrorCode.GrantExpired,
                string.Empty,
                "The execution grant has expired.");
        }

        if (_handler is null)
        {
            return new ExecutionResult(
                CognitiveErrorCode.ExecutionUnavailable,
                string.Empty,
                "No authorized execution handler is configured.");
        }

        ExecutionResult? result = await _handler(request, cancellationToken).ConfigureAwait(false);
        return result ?? new ExecutionResult(
            CognitiveErrorCode.ExecutionUnavailable,
            string.Empty,
            "The authorized handler returned no result.");
    }
}
