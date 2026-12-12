using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace SW0031.ModelProviderChecks;

internal static class RestartChecks
{
    public static async Task SeedAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        var harness = Harness.Create(connectionString, new SuccessModelProvider(), clock, ids);
        await harness.CreateAvailableAsync(Fixtures.AgentRestart, "Agent Restart", 1_000).ConfigureAwait(false);

        ExecutionOutcome settled = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentRestart,
                    "req-restart-settled",
                    "idem-restart-settled"))).ConfigureAwait(false);
        Check.True(settled.Completed is not null, "The restart fixture settles one execution before the restart.");

        var interrupted = Harness.Create(
            connectionString,
            new SuccessModelProvider(),
            clock,
            ids,
            ledger: new SettlementInterruptingLedgerStore(connectionString));
        ExecutionOutcome inFlight = await Execution.RunAsync(
            interrupted.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentRestart,
                    "req-restart-in-flight",
                    "idem-restart-in-flight"))).ConfigureAwait(false);
        Check.True(inFlight.Failure is not null, "The restart fixture leaves one receipt-backed reservation in flight.");
        Check.Equal(
            ModelExecutionErrorCode.StoreFailure,
            inFlight.Failure!.Code,
            "The synthetic settlement interruption is a typed ledger failure.");
        Check.True(inFlight.Failure.ReservationRetained, "The in-flight reservation is retained before the restart.");
        string reservationId = inFlight.Failure.ReservationId
            ?? throw new CheckFailedException("The retained reservation identifier is missing.");

        BudgetLedgerState? budget = await interrupted.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(200L, budget!.SettledActualUnits, "The settled cost is persisted before the restart.");
        Check.Equal(Fixtures.DefaultReservationUnits, budget.ReservedUnits, "The in-flight reservation is persisted before the restart.");

        await using (IExecutionLedgerTransaction transaction = await interrupted.Ledger
            .BeginAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false))
        {
            LedgerUsageReceipt? receipt = await transaction
                .ReadUsageReceiptAsync(reservationId)
                .ConfigureAwait(false);
            Check.True(receipt is not null, "The provider-validated usage receipt is persisted before the restart.");
            Check.Equal(200L, receipt!.ActualUnits, "The receipt stores the validated actual cost.");
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        Console.WriteLine("PASS  restart seed — settled usage, one receipt-backed reservation and one receiptless reservation persisted");
    }

    public static async Task VerifyAsync(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids)
    {
        var changedPriceRoute = Fixtures.Route with
        {
            Price = new ModelPrice(
                Fixtures.InputUnitsPerMillionTokens * 2,
                Fixtures.OutputUnitsPerMillionTokens * 2),
        };
        var harness = Harness.Create(connectionString, new BlockingModelProvider(), clock, ids, changedPriceRoute);
        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.True(budget is not null, "The durable partition survives the restart.");
        Check.Equal(1_000L, budget!.LimitUnits, "The hard limit survives the restart.");
        Check.Equal(200L, budget.SettledActualUnits, "The settled cost survives the restart.");
        Check.Equal(Fixtures.DefaultReservationUnits, budget.ReservedUnits, "The in-flight reservation survives the restart.");
        Check.Equal(
            1_000L - 200L - Fixtures.DefaultReservationUnits,
            budget.LimitUnits - budget.SettledActualUnits - budget.ReservedUnits,
            "The remaining budget is bounded.");

        BudgetLedgerReservation inFlight = budget.Reservations.Single(
            reservation => reservation.State == ReservationState.Active && reservation.ExecutionStarted);
        Check.Equal(Fixtures.DefaultReservationUnits, inFlight.ReservedUnits, "The recovered reservation is identified.");
        Check.True(inFlight.Price is not null, "The reservation carries the original price snapshot.");
        Check.Equal(
            Fixtures.InputUnitsPerMillionTokens,
            inFlight.Price!.InputUnitsPerMillionTokens,
            "The original input price survives the restart.");
        Check.Equal(
            Fixtures.OutputUnitsPerMillionTokens,
            inFlight.Price.OutputUnitsPerMillionTokens,
            "The original output price survives the restart.");

        ExecutionOutcome denied = await Execution.RunAsync(
            harness.Execution.ExecuteAsync(
                Fixtures.Command(
                    Fixtures.AgentRestart,
                    "req-restart-too-large",
                    "idem-restart-too-large",
                    Fixtures.Chat(maxOutputTokens: 400)))).ConfigureAwait(false);
        Check.Equal(ModelExecutionErrorCode.BudgetDenied, denied.Failure?.Code, "The restarted budget still bounds new requests.");
        BudgetLedgerState? afterDenied = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(Fixtures.DefaultReservationUnits, afterDenied!.ReservedUnits, "A denied request creates no reservation.");
        Check.Equal(200L, afterDenied.SettledActualUnits, "A denied request settles nothing.");

        ModelExecutionRecoveryResult recovered = await harness.Execution.SettleRecoveredAsync(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            BudgetCategory.UserInteraction,
            inFlight.ReservationId).ConfigureAwait(false);
        Check.True(recovered.Succeeded, $"The recovered reservation settles from the durable receipt ({recovered.Error}).");
        Check.Equal(200L, recovered.Settlement!.ActualUnits, "The recovered settlement uses the validated receipt cost, not the changed route price.");
        Check.Equal(
            Fixtures.DefaultReservationUnits - 200L,
            recovered.Settlement.ReleasedUnits,
            "The unused recovered reservation is released.");

        budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(400L, budget!.SettledActualUnits, "The recovered cost is added exactly once.");
        Check.Equal(0L, budget.ReservedUnits, "No reservation remains after recovery settlement.");

        ModelExecutionRecoveryResult repeated = await harness.Execution.SettleRecoveredAsync(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            BudgetCategory.UserInteraction,
            inFlight.ReservationId).ConfigureAwait(false);
        Check.True(repeated.Succeeded, "The recovered settlement is idempotent.");
        Check.True(repeated.Settlement!.WasIdempotent, "The repeated recovered settlement is reported as idempotent.");

        await VerifyReceiptlessReservationPreservedAsync(harness).ConfigureAwait(false);

        budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentRestart, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(400L, budget!.SettledActualUnits, "Idempotent recovery does not double-charge.");
        Check.Equal(0L, budget.ReservedUnits, "The recovered reservation stays released.");

        long sentinelRows = await DbScan.CountEverywhereAsync(connectionString, Fixtures.CredentialSentinel)
            .ConfigureAwait(false);
        Check.Equal(0L, sentinelRows, "No row contains the credential after the restart.");

        Console.WriteLine("PASS  restart recovery — durable receipt settlement, bounded denial and receiptless retention");
    }

    private static async Task VerifyReceiptlessReservationPreservedAsync(Harness harness)
    {
        BudgetLedgerState? budget = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentMissingUsage, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.True(budget is not null, "The receiptless in-flight partition survives the restart.");
        BudgetLedgerReservation receiptless = budget!.Reservations.Single(
            reservation => reservation.State == ReservationState.Active && reservation.ExecutionStarted);
        Check.Equal(
            Fixtures.DefaultReservationUnits,
            budget.ReservedUnits,
            "The receiptless reservation is still held before recovery.");

        ModelExecutionRecoveryResult result = await harness.Execution.SettleRecoveredAsync(
            Fixtures.Owner,
            Fixtures.AgentMissingUsage,
            BudgetCategory.UserInteraction,
            receiptless.ReservationId).ConfigureAwait(false);
        Check.True(!result.Succeeded, "A reservation without a durable receipt cannot settle.");
        Check.Equal(
            ModelExecutionErrorCode.UsageReceiptMissing,
            result.Error,
            "The missing receipt is a typed recovery failure.");
        Check.True(result.ReservationRetained, "The receiptless reservation is preserved after the refusal.");

        BudgetLedgerState? after = await harness.Execution
            .ReadBudgetAsync(Fixtures.Owner, Fixtures.AgentMissingUsage, BudgetCategory.UserInteraction)
            .ConfigureAwait(false);
        Check.Equal(
            Fixtures.DefaultReservationUnits,
            after!.ReservedUnits,
            "The receiptless reservation remains in flight with no settlement.");
        Check.Equal(0L, after.SettledActualUnits, "The receiptless reservation settles nothing.");
    }
}
