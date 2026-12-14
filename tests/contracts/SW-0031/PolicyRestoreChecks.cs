using Sereinwhile.Policy;

namespace SW0031.ModelProviderChecks;

/// <summary>
/// Negative restore cases for the optional SW-0009 checkpoint surface. A malformed
/// durable state must fail closed before the policy can authorize or settle.
/// </summary>
internal static class PolicyRestoreChecks
{
    public static void Run()
    {
        var clock = new TestClock();
        var ids = new TestIdGenerator("restore");
        const string agentId = "agent-restore";
        var allocation = new BudgetAllocation(
            Fixtures.Owner,
            agentId,
            BudgetCategory.UserInteraction,
            BudgetAmount.FromUnits(100));
        var request = new AuthorizationRequest(
            "req-restore",
            Fixtures.Owner,
            agentId,
            Fixtures.Capability,
            Fixtures.Operation,
            Fixtures.Purpose,
            ResourceScope.ForScope("local"),
            ApprovalMode.PreApproved,
            1,
            BudgetCategory.UserInteraction);
        var reservation = new BudgetLedgerReservation(
            "res-restore",
            "ticket-restore",
            "grant-restore",
            request,
            50,
            Fixtures.Start,
            Fixtures.Start.AddMinutes(5),
            "idem-restore",
            ReservationState.Active,
            null,
            null,
            true,
            Fixtures.Start,
            "permit-restore");
        var valid = new BudgetLedgerState(
            Fixtures.Owner,
            agentId,
            BudgetCategory.UserInteraction,
            100,
            0,
            50,
            1,
            [reservation]);

        _ = new CapabilityBudgetPolicy(1, [allocation], clock, ids, restoredLedger: [valid]);
        Check.True(
            Throws(() => _ = new CapabilityBudgetPolicy(
                1,
                [allocation],
                clock,
                ids,
                restoredLedger: [valid with { ReservedUnits = 60 }])),
            "A reserved total that does not match active reservations fails closed.");
        Check.True(
            Throws(() => _ = new CapabilityBudgetPolicy(
                1,
                [allocation],
                clock,
                ids,
                restoredLedger: [valid with { LimitUnits = 200 }])),
            "A restored limit that differs from the allocation fails closed.");
        Check.True(
            Throws(() => _ = new CapabilityBudgetPolicy(
                1,
                [allocation],
                clock,
                ids,
                restoredLedger:
                [
                    valid with
                    {
                        Reservations =
                        [
                            reservation with
                            {
                                Request = request with { AgentId = "another-agent" },
                            },
                        ],
                    },
                ])),
            "A reservation owned by another Agent fails closed.");

        Console.WriteLine("PASS  policy restore validation — malformed durable state fails closed");
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
