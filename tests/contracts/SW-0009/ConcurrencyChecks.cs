using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal static class ConcurrencyChecks
{
    public static void Run()
    {
        NoOverspend();
        ConcurrentSameKey();
        ConcurrentDuplicateAuthorization();
        ConcurrentDuplicateSettlement();
        RevokeVersusReserve();
        RevokeVersusBeginExecution();
    }

    private static void NoOverspend()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        var tickets = new List<AuthorizationTicket>(64);
        for (int index = 0; index < 64; index++)
        {
            tickets.Add(Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(
                requestId: $"request-concurrent-{index}",
                grantId: context.Grant.GrantId)));
        }

        using var start = new ManualResetEventSlim(false);
        Task<ReservationResult>[] tasks = tickets
            .Select((ticket, index) => Task.Run(() =>
            {
                start.Wait();
                return context.Policy.Reserve(
                    ticket,
                    BudgetAmount.FromUnits(3),
                    $"idem-concurrent-{index}");
            }))
            .ToArray();
        start.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        int successes = tasks.Count(task => task.Result.Succeeded);
        Assertions.Equal(33, successes, "concurrent reservations that fit");
        Assertions.True(
            tasks.Where(task => !task.Result.Succeeded)
                .All(task => task.Result.ErrorCode == PolicyErrorCode.BudgetInsufficient),
            "all concurrent over-budget reservations are typed denials");
        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(99L, snapshot.ReservedUnits, "concurrent reservations never overspend");
        Assertions.Equal(1L, snapshot.AvailableUnits, "concurrent reservations leave the remainder");
    }

    private static void ConcurrentSameKey()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        using var start = new ManualResetEventSlim(false);
        Task<ReservationResult>[] tasks = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return context.Policy.Reserve(
                    ticket,
                    BudgetAmount.FromUnits(40),
                    "idem-concurrent-same-key");
            }))
            .ToArray();
        start.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        Assertions.True(tasks.All(task => task.Result.Succeeded), "same-key concurrent reservations succeed idempotently");
        Assertions.Equal(
            1,
            tasks.Select(task => task.Result.Reservation!.ReservationId).Distinct(StringComparer.Ordinal).Count(),
            "same-key concurrent reservations create one reservation");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "same-key concurrent reservations reserve once");
    }

    private static void ConcurrentDuplicateAuthorization()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationRequest request = Fixtures.CreateRequest(requestId: "request-concurrent-duplicate");
        using var start = new ManualResetEventSlim(false);
        Task<AuthorizationResult>[] tasks = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return context.Policy.Authorize(request);
            }))
            .ToArray();
        start.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        Assertions.True(tasks.All(task => task.Result.Allowed), "concurrent duplicate authorizations succeed");
        Assertions.Equal(
            1,
            tasks.Select(task => task.Result.Ticket!.TicketId).Distinct(StringComparer.Ordinal).Count(),
            "concurrent duplicate authorizations issue one ticket");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "concurrent duplicate authorizations reserve nothing");
    }

    private static void ConcurrentDuplicateSettlement()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-concurrent-settle");
        Fixtures.Begin(context.Policy, reservation);

        using var start = new ManualResetEventSlim(false);
        Task<SettlementResult>[] tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(30));
            }))
            .ToArray();
        start.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        Assertions.True(tasks.All(task => task.Result.Succeeded), "same-cost duplicate settlements succeed");
        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(30L, snapshot.SettledActualUnits, "same-cost duplicate settlements charge once");
        Assertions.Equal(70L, snapshot.AvailableUnits, "same-cost duplicate settlements release once");

        PolicyContext conflictContext = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket conflictTicket = Fixtures.AuthorizeTicket(conflictContext.Policy, Fixtures.CreateRequest());
        BudgetReservation conflictReservation = Fixtures.Reserve(conflictContext.Policy, conflictTicket, 40, "idem-concurrent-conflict");
        Fixtures.Begin(conflictContext.Policy, conflictReservation);
        using var conflictStart = new ManualResetEventSlim(false);
        Task<SettlementResult> lower = Task.Run(() =>
        {
            conflictStart.Wait();
            return conflictContext.Policy.Settle(conflictReservation.ReservationId, BudgetAmount.FromUnits(20));
        });
        Task<SettlementResult> higher = Task.Run(() =>
        {
            conflictStart.Wait();
            return conflictContext.Policy.Settle(conflictReservation.ReservationId, BudgetAmount.FromUnits(30));
        });
        conflictStart.Set();
        Task.WhenAll(lower, higher).GetAwaiter().GetResult();

        Assertions.Equal(
            1,
            new[] { lower.Result, higher.Result }.Count(result => result.Succeeded),
            "one conflicting settlement succeeds");
        Assertions.Equal(
            1,
            new[] { lower.Result, higher.Result }.Count(result => result.ErrorCode == PolicyErrorCode.SettlementConflict),
            "one conflicting settlement is rejected");
        long settled = Fixtures.Snapshot(conflictContext.Policy).SettledActualUnits;
        Assertions.True(settled is 20 or 30, "conflicting settlement records exactly one actual cost");
    }

    private static void RevokeVersusReserve()
    {
        for (int iteration = 0; iteration < 100; iteration++)
        {
            PolicyContext context = Fixtures.CreateContext(limit: 100);
            AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(
                requestId: $"request-revoke-reserve-{iteration}"));

            using var start = new ManualResetEventSlim(false);
            Task<ReservationResult> reserveTask = Task.Run(() =>
            {
                start.Wait();
                return context.Policy.Reserve(ticket, BudgetAmount.FromUnits(100), $"idem-revoke-reserve-{iteration}");
            });
            Task<RevocationResult> revokeTask = Task.Run(() =>
            {
                start.Wait();
                return context.Policy.RevokeGrant(context.Grant.GrantId);
            });
            start.Set();
            Task.WhenAll(reserveTask, revokeTask).GetAwaiter().GetResult();

            ReservationResult reserve = reserveTask.Result;
            RevocationResult revoke = revokeTask.Result;
            BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
            Assertions.Equal(0L, snapshot.ReservedUnits, $"revoke/reserve final reserved state iteration {iteration}");
            Assertions.Equal(100L, snapshot.AvailableUnits, $"revoke/reserve final available state iteration {iteration}");

            if (reserve.Succeeded)
            {
                Assertions.Equal(1, revoke.ReleasedReservations, $"reserve-before-revoke release iteration {iteration}");
                Assertions.Equal(100L, revoke.ReleasedUnits, $"reserve-before-revoke units iteration {iteration}");
            }
            else
            {
                Assertions.Equal(PolicyErrorCode.GrantRevoked, reserve.ErrorCode, $"revoke-before-reserve denial iteration {iteration}");
                Assertions.Equal(0, revoke.ReleasedReservations, $"revoke-before-reserve release iteration {iteration}");
            }
        }
    }

    private static void RevokeVersusBeginExecution()
    {
        for (int iteration = 0; iteration < 100; iteration++)
        {
            PolicyContext context = Fixtures.CreateContext(limit: 100);
            AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(
                requestId: $"request-revoke-begin-{iteration}"));
            BudgetReservation reservation = Fixtures.Reserve(
                context.Policy,
                ticket,
                100,
                $"idem-revoke-begin-{iteration}");

            using var start = new ManualResetEventSlim(false);
            Task<ExecutionPermitResult> beginTask = Task.Run(() =>
            {
                start.Wait();
                return context.Policy.BeginExecution(reservation.ReservationId);
            });
            Task<RevocationResult> revokeTask = Task.Run(() =>
            {
                start.Wait();
                return context.Policy.RevokeGrant(context.Grant.GrantId);
            });
            start.Set();
            Task.WhenAll(beginTask, revokeTask).GetAwaiter().GetResult();

            ExecutionPermitResult begin = beginTask.Result;
            RevocationResult revoke = revokeTask.Result;
            BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
            if (begin.Succeeded)
            {
                Assertions.Equal(0, revoke.ReleasedReservations, $"in-flight begin is not released iteration {iteration}");
                Assertions.Equal(1, revoke.InFlightReservations, $"in-flight begin is reported iteration {iteration}");
                Assertions.Equal(100L, snapshot.ReservedUnits, $"in-flight begin keeps reservation iteration {iteration}");
                Assertions.True(
                    context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(100)).Succeeded,
                    $"in-flight begin can settle iteration {iteration}");
                Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).AvailableUnits, $"in-flight settlement iteration {iteration}");
            }
            else
            {
                Assertions.Equal(PolicyErrorCode.ReservationNotActive, begin.ErrorCode, $"revoked begin denial iteration {iteration}");
                Assertions.Equal(1, revoke.ReleasedReservations, $"revoked begin release iteration {iteration}");
                Assertions.Equal(0L, snapshot.ReservedUnits, $"revoked begin releases reservation iteration {iteration}");
                Assertions.Equal(100L, snapshot.AvailableUnits, $"revoked begin restores budget iteration {iteration}");
            }
        }
    }
}
