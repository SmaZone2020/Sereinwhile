using System.Net;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace SW0031.ModelProviderChecks;

internal static class ExecutionChecks
{
    public static async Task RunAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        var failures = new List<string>();

        await SettlementAndIdempotencyAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await MissingUsageAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await MalformedUsageAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await ProviderErrorAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await TimeoutAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await CallerCancellationAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await ConcurrencyAsync(connectionString, clock, ids, failures).ConfigureAwait(false);
        await RouteMissingAsync(connectionString, clock, ids).ConfigureAwait(false);
        await CredentialInPromptAsync(connectionString, clock, ids).ConfigureAwait(false);

        long sentinelRows = await DbScan.CountEverywhereAsync(connectionString, Fixtures.CredentialSentinel)
            .ConfigureAwait(false);
        Check.Equal(0L, sentinelRows, "No ledger, Agent or audit row contains the credential value.");
        Check.True(
            failures.All(message => !message.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal)),
            "No typed failure message contains the credential value.");

        Console.WriteLine("PASS  execution settlement — one policy session, validated usage and bounded concurrency");
    }

    private static async Task SettlementAndIdempotencyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        var harness = Harness.Create(connectionString, new SuccessModelProvider(), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentSettlement, "Agent Settlement", 1_000).ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentSettlement,
                    "req-settlement",
                    "idem-settlement"))).ConfigureAwait(false);

        Check.True(outcome.Completed is not null, $"The successful stream completes ({outcome.Failure?.Code}).");
        Check.Equal("ok", string.Concat(outcome.Deltas), "The streamed text is delivered.");
        Check.Equal(100, outcome.Completed!.Usage.InputTokens, "Validated input usage is retained.");
        Check.Equal(50, outcome.Completed.Usage.OutputTokens, "Validated output usage is retained.");
        Check.Equal(200L, outcome.Completed.ActualUnits, "The actual cost is derived from validated usage.");
        Check.Equal(Fixtures.DefaultReservationUnits, outcome.Started!.ReservedUnits, "The reservation is the request upper bound.");
        Check.Equal(Fixtures.DefaultReservationUnits, outcome.Completed.Settlement.ReservedUnits, "Settlement reports the reservation.");
        Check.Equal(200L, outcome.Completed.Settlement.ActualUnits, "Settlement reports the actual cost.");
        Check.Equal(
            Fixtures.DefaultReservationUnits - 200L,
            outcome.Completed.Settlement.ReleasedUnits,
            "The unused reservation is released.");
        Check.Equal(0L, outcome.Completed.Settlement.AdditionalUnits, "No overage is charged.");

        Check.Sequence(
            [
                PolicyAction.AuthorizationEvaluated,
                PolicyAction.BudgetReserved,
                PolicyAction.ExecutionStarted,
                PolicyAction.BudgetSettled,
            ],
            outcome.Completed.PolicyAudit,
            "One policy session records authorization, reservation, execution and settlement.");

        string reservationId = outcome.Completed.Settlement.ReservationId;
        Check.True(
            outcome.Started.ReservationId == reservationId
            && outcome.Completed.PolicyAudit
                .Where(item => item.ReservationId is not null)
                .All(item => string.Equals(item.ReservationId, reservationId, StringComparison.Ordinal)),
            "Every budget audit entry belongs to the one retained policy session.");
        Check.True(
            outcome.Completed.PolicyAudit
                .Where(item => item.RequestId is not null)
                .All(item => string.Equals(item.RequestId, "req-settlement", StringComparison.Ordinal)),
            "Every policy audit entry is bound to the one request.");

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentSettlement, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.True(budget is not null, "The durable partition is readable.");
        Check.Equal(1_000L, budget!.LimitUnits, "The hard limit is persisted.");
        Check.Equal(200L, budget.SettledActualUnits, "The validated actual cost is settled.");
        Check.Equal(0L, budget.ReservedUnits, "The settled reservation no longer occupies budget.");
        Check.Equal(800L, budget.LimitUnits - budget.SettledActualUnits - budget.ReservedUnits, "The remainder is available.");

        ModelExecutionRecoveryResult repeated = await harness.Execution.SettleRecoveredAsync(
            Fixtures.Owner,
            Fixtures.AgentSettlement,
            BudgetCategory.UserInteraction,
            reservationId).ConfigureAwait(false);
        Check.True(repeated.Succeeded, "Re-settling the same reservation is idempotent.");
        Check.True(repeated.Settlement!.WasIdempotent, "The repeated settlement is reported as idempotent.");
        Check.Equal(200L, repeated.Settlement.ActualUnits, "The repeated settlement keeps the same actual cost.");

        await using (IExecutionLedgerTransaction receiptTransaction = await harness.Ledger
            .BeginAsync(Fixtures.Owner, Fixtures.AgentSettlement, BudgetCategory.UserInteraction)
            .ConfigureAwait(false))
        {
            LedgerUsageReceiptOutcome sameReceipt = await receiptTransaction
                .SaveUsageReceiptAsync(new LedgerUsageReceipt(reservationId, 100, 50, 200, Fixtures.Start))
                .ConfigureAwait(false);
            Check.True(sameReceipt.Succeeded, "The same provider-validated receipt is idempotent.");
            Check.True(sameReceipt.WasIdempotent, "The repeated receipt is reported as idempotent.");

            LedgerUsageReceiptOutcome conflictingReceipt = await receiptTransaction
                .SaveUsageReceiptAsync(new LedgerUsageReceipt(reservationId, 101, 50, 202, Fixtures.Start))
                .ConfigureAwait(false);
            Check.True(!conflictingReceipt.Succeeded, "A different receipt for the same reservation is rejected.");
            Check.Equal(
                PolicyErrorCode.SettlementConflict,
                conflictingReceipt.Error,
                "The different receipt is a typed settlement conflict.");
            await receiptTransaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        ModelExecutionRecoveryResult missingReservation = await harness.Execution.SettleRecoveredAsync(
            Fixtures.Owner,
            Fixtures.AgentSettlement,
            BudgetCategory.UserInteraction,
            "res-missing").ConfigureAwait(false);
        Check.True(!missingReservation.Succeeded, "Recovery cannot invent a missing reservation.");
        Check.Equal(
            ModelExecutionErrorCode.SettlementFailed,
            missingReservation.Error,
            "A missing reservation is a typed recovery failure.");

        budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentSettlement, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(200L, budget!.SettledActualUnits, "Idempotent and conflicting receipts do not double-charge.");
        Check.Equal(0L, budget.ReservedUnits, "The settled reservation stays released.");

        AgentExportResult export = await harness.Control
            .ExportAgentAsync(Fixtures.Owner, Fixtures.AgentSettlement)
            .ConfigureAwait(false);
        Check.True(export.Found, "The Agent configuration export is available.");
        string exportJson = AgentExportSerializer.Serialize(export.Export!);
        Check.True(
            !exportJson.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal),
            "The configuration export contains no credential value.");
        Check.True(
            exportJson.Contains(Fixtures.SecretKeyName, StringComparison.Ordinal),
            "The configuration export retains only the host-side key name reference.");
    }

    private static async Task MissingUsageAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        var harness = Harness.Create(connectionString, new MissingUsageModelProvider(), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentMissingUsage, "Agent Missing Usage", 1_000).ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentMissingUsage,
                    "req-missing-usage",
                    "idem-missing-usage"))).ConfigureAwait(false);

        Check.True(outcome.Failure is not null, "A stream without usage fails.");
        Check.Equal(ModelExecutionErrorCode.UsageMissing, outcome.Failure!.Code, "Missing usage is typed.");
        Check.True(outcome.Failure.ReservationRetained, "The reservation stays in flight without validated usage.");
        failures.Add(outcome.Failure.Message);

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentMissingUsage, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(Fixtures.DefaultReservationUnits, budget!.ReservedUnits, "The reservation remains held.");
        Check.Equal(0L, budget.SettledActualUnits, "No actual cost is settled without usage.");
    }

    private static async Task MalformedUsageAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(
            Sse.Response(HttpStatusCode.OK, Sse.Text("partial") + Sse.InvalidUsage() + Sse.Done)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var harness = Harness.Create(connectionString, new OpenAiCompatibleModelProvider(client), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentMalformedUsage, "Agent Malformed Usage", 1_000)
            .ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentMalformedUsage,
                    "req-malformed-usage",
                    "idem-malformed-usage"))).ConfigureAwait(false);

        Check.Equal(ModelExecutionErrorCode.ProviderFailure, outcome.Failure?.Code, "Malformed usage is a typed failure.");
        Check.Equal(
            ModelProviderErrorCode.MalformedUsage,
            outcome.Failure!.ProviderError,
            "The malformed usage reason is retained.");
        Check.True(outcome.Failure.ReservationRetained, "Malformed usage never settles or frees the reservation.");
        failures.Add(outcome.Failure.Message);
        Check.True(
            handler.Bodies.All(body => !body.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal)),
            "The request body never contains the credential.");

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentMalformedUsage, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(Fixtures.DefaultReservationUnits, budget!.ReservedUnits, "The malformed-usage reservation remains held.");
        Check.Equal(0L, budget.SettledActualUnits, "Malformed usage settles nothing.");
    }

    private static async Task ProviderErrorAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var harness = Harness.Create(connectionString, new OpenAiCompatibleModelProvider(client), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentProviderError, "Agent Provider Error", 1_000)
            .ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentProviderError,
                    "req-provider-error",
                    "idem-provider-error"))).ConfigureAwait(false);

        Check.Equal(ModelExecutionErrorCode.ProviderFailure, outcome.Failure?.Code, "A provider error is typed.");
        Check.Equal(
            ModelProviderErrorCode.UpstreamUnavailable,
            outcome.Failure!.ProviderError,
            "The upstream error reason is retained.");
        Check.True(outcome.Failure.ReservationRetained, "A provider error retains the reservation.");
        failures.Add(outcome.Failure.Message);
    }

    private static async Task TimeoutAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        using var handler = new ScriptedHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var harness = Harness.Create(connectionString, new OpenAiCompatibleModelProvider(client), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentTimeout, "Agent Timeout", 1_000).ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentTimeout,
                    "req-timeout",
                    "idem-timeout",
                    deadline: TimeSpan.FromMilliseconds(200)))).ConfigureAwait(false);

        Check.Equal(ModelExecutionErrorCode.DeadlineExceeded, outcome.Failure?.Code, "The deadline is a typed failure.");
        Check.True(outcome.Failure!.ReservationRetained, "A deadline retains the ambiguous reservation.");
        failures.Add(outcome.Failure.Message);

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentTimeout, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(Fixtures.DefaultReservationUnits, budget!.ReservedUnits, "The timed-out reservation remains held.");
    }

    private static async Task CallerCancellationAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        var harness = Harness.Create(connectionString, new CancelledModelProvider(), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentCancellation, "Agent Cancellation", 1_000).ConfigureAwait(false);

        using var cancellation = new CancellationTokenSource();
        ModelExecutionStarted? started = null;
        ModelExecutionFailure? failure = null;
        IAsyncEnumerator<ModelExecutionEvent> enumerator = harness.Execution
            .ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentCancellation,
                    "req-cancellation",
                    "idem-cancellation"),
                cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);
        try
        {
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                if (enumerator.Current is ModelExecutionStarted value)
                {
                    started = value;
                    cancellation.Cancel();
                }
                else if (enumerator.Current is ModelExecutionFailed failed)
                {
                    failure = failed.Failure;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The service should yield a typed failure, not throw.
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }

        Check.True(started is not null, "The execution starts before cancellation.");
        Check.Equal(ModelExecutionErrorCode.Cancelled, failure?.Code, "Caller cancellation is a typed failure.");
        Check.True(failure!.ReservationRetained, "Cancellation retains the in-flight reservation.");
        failures.Add(failure.Message);

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentCancellation, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(Fixtures.DefaultReservationUnits, budget!.ReservedUnits, "The cancelled reservation remains held.");
    }

    private static async Task ConcurrencyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        List<string> failures)
    {
        var provider = new BlockingModelProvider();
        var harness = Harness.Create(connectionString, provider, clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentConcurrency, "Agent Concurrency", 500).ConfigureAwait(false);

        var tasks = new List<Task<ExecutionOutcome>>();
        for (int index = 0; index < 6; index++)
        {
            ModelExecutionCommand command = Fixtures.Command(
                Fixtures.AgentConcurrency,
                $"req-concurrent-{index}",
                $"idem-concurrent-{index}");
            tasks.Add(Task.Run(() => Execution.RunAsync(harness.Execution.ExecuteAsync(command))));
        }

        for (int attempt = 0; attempt < 200 && provider.Started < 2; attempt++)
        {
            await Task.Delay(25).ConfigureAwait(false);
        }

        Check.Equal(2, provider.Started, "Exactly two reservations reach the provider under a 500-unit limit.");
        BudgetLedgerState? held = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentConcurrency, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(
            2L * Fixtures.DefaultReservationUnits,
            held!.ReservedUnits,
            "Two upper-bound reservations are held.");
        Check.Equal(
            500L - (2L * Fixtures.DefaultReservationUnits),
            held.LimitUnits - held.SettledActualUnits - held.ReservedUnits,
            "The remainder stays bounded.");

        provider.Release();
        ExecutionOutcome[] outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        int completed = outcomes.Count(outcome => outcome.Completed is not null);
        int denied = outcomes.Count(outcome => outcome.Failure?.Code == ModelExecutionErrorCode.BudgetDenied);
        Check.Equal(2, completed, "Only two executions complete within the hard budget.");
        Check.Equal(4, denied, "The other requests are denied before any provider call.");
        failures.AddRange(
            outcomes
                .Where(outcome => outcome.Failure is not null)
                .Select(outcome => outcome.Failure!.Message));

        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentConcurrency, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(400L, budget!.SettledActualUnits, "Two validated costs are settled.");
        Check.Equal(0L, budget.ReservedUnits, "No reservation remains after settlement.");
        Check.Equal(100L, budget.LimitUnits - budget.SettledActualUnits - budget.ReservedUnits, "The hard budget is not exceeded.");
    }

    private static async Task RouteMissingAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        var provider = new BlockingModelProvider();
        var harness = Harness.Create(connectionString, provider, clock, ids);
        AgentCommandResult created = await harness.Control.CreateAgentAsync(
            Fixtures.Create(
                Fixtures.Owner,
                Fixtures.AgentRouteMissing,
                "Agent Route Missing",
                1_000,
                new AgentModelConfiguration(Fixtures.Provider, "unconfigured-model", Fixtures.SecretKeyName)))
            .ConfigureAwait(false);
        Check.True(created.Succeeded, "The route-missing Agent is created.");
        AgentCommandResult resumed = await harness.Control.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.Owner,
                Fixtures.AgentRouteMissing,
                "cmd-route-missing-resume",
                1,
                AgentControlOperation.Resume)).ConfigureAwait(false);
        Check.True(resumed.Succeeded, "The route-missing Agent is available.");

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentRouteMissing,
                    "req-route-missing",
                    "idem-route-missing"))).ConfigureAwait(false);

        Check.Equal(
            ModelExecutionErrorCode.PricingUnavailable,
            outcome.Failure?.Code,
            "An unconfigured route cannot execute.");
        Check.Equal(0, provider.Started, "No provider call is made without a trusted route.");
        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRouteMissing, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.True(budget is null, "No budget partition or reservation is created for a denied route.");
    }

    private static async Task CredentialInPromptAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        var provider = new BlockingModelProvider();
        var harness = Harness.Create(connectionString, provider, clock, ids);
        Guid agentId = Guid.Parse("22222222-2222-4222-8222-22222222220a");
        await harness.CreateAvailableAsync(agentId, "Agent Credential In Prompt", 1_000).ConfigureAwait(false);

        ExecutionOutcome outcome = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    agentId,
                    "req-credential-prompt",
                    "idem-credential-prompt",
                    Fixtures.Chat(Fixtures.CredentialSentinel)))).ConfigureAwait(false);

        Check.Equal(
            ModelExecutionErrorCode.CredentialInPrompt,
            outcome.Failure?.Code,
            "A prompt containing the credential is rejected.");
        Check.Equal(0, provider.Started, "A credential-bearing prompt never reaches the provider.");
        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, agentId, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.True(budget is null, "A credential-bearing prompt creates no partition or reservation.");
    }
}
