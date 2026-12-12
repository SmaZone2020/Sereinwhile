using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal static class ExecutionChecks
{
    public static void Run()
    {
        OneTimePermit();
        SettlementRequiresBegin();
        RevokeAfterBegin();
        RevokeBeforeBegin();
        BeginAfterGrantExpiry();
        ExpiredReservation();
        CancelledBegin();
        TicketConsumption();
    }

    private static void OneTimePermit()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 100, "idem-permit");

        BudgetSnapshot before = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(100L, before.ReservedUnits, "reserved before execution");
        Assertions.Equal(400L, before.AvailableUnits, "available before execution");

        ExecutionPermitResult first = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.True(first.Succeeded, "first begin execution");
        Assertions.NotNull(first.Permit, "first execution permit");
        Assertions.NotNull(first.Reservation, "first execution reservation");
        Assertions.True(first.Reservation!.ExecutionStarted, "reservation marked in flight");
        Assertions.Equal(PolicyAction.ExecutionStarted, first.Audit.Action, "execution audit action");

        ExecutionPermitResult second = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(second.Succeeded, "second begin execution");
        Assertions.Equal(PolicyErrorCode.AlreadyStarted, second.ErrorCode, "second begin code");
        Assertions.True(second.Permit is null, "no second execution permit");

        SettlementResult settlement = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(60));
        Assertions.True(settlement.Succeeded, "settle under reserved amount");
        Assertions.NotNull(settlement.Settlement, "settlement result");
        Assertions.Equal(40L, settlement.Settlement!.ReleasedUnits, "released difference");

        BudgetSnapshot after = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(60L, after.SettledActualUnits, "settled actual");
        Assertions.Equal(0L, after.ReservedUnits, "reserved after settlement");
        Assertions.Equal(440L, after.AvailableUnits, "available after settlement");
    }

    private static void SettlementRequiresBegin()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 100, "idem-settle-before-begin");

        BudgetSnapshot before = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(100L, before.ReservedUnits, "reserved before begin");
        Assertions.Equal(400L, before.AvailableUnits, "available before begin");
        Assertions.Equal(0L, before.SettledActualUnits, "settled before begin");

        SettlementResult denied = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(60));
        Assertions.False(denied.Succeeded, "settle before begin");
        Assertions.Equal(PolicyErrorCode.ExecutionNotStarted, denied.ErrorCode, "settle before begin code");
        Assertions.True(denied.Settlement is null, "settle before begin result");

        BudgetSnapshot afterDenial = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(100L, afterDenial.ReservedUnits, "settle before begin keeps reservation");
        Assertions.Equal(400L, afterDenial.AvailableUnits, "settle before begin keeps capacity");
        Assertions.Equal(0L, afterDenial.SettledActualUnits, "settle before begin charges nothing");

        Fixtures.Begin(context.Policy, reservation);
        SettlementResult settled = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(60));
        Assertions.True(settled.Succeeded, "settle after begin");
        Assertions.Equal(40L, settled.Settlement!.ReleasedUnits, "settle after begin releases the difference");
        BudgetSnapshot afterSettlement = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(60L, afterSettlement.SettledActualUnits, "settle after begin actual");
        Assertions.Equal(0L, afterSettlement.ReservedUnits, "settle after begin clears reservation");
        Assertions.Equal(440L, afterSettlement.AvailableUnits, "settle after begin available");
    }

    private static void RevokeAfterBegin()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 100, "idem-revoke-in-flight");
        ExecutionPermitResult begin = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.True(begin.Succeeded, "begin before revocation");

        RevocationResult revoke = context.Policy.RevokeGrant(context.Grant.GrantId);
        Assertions.True(revoke.Succeeded, "revocation after begin");
        Assertions.Equal(0, revoke.ReleasedReservations, "in-flight reservation is not released");
        Assertions.Equal(1, revoke.InFlightReservations, "in-flight reservation is reported");
        Assertions.Equal(0L, revoke.ReleasedUnits, "in-flight units are retained");

        BudgetSnapshot inFlight = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(100L, inFlight.ReservedUnits, "in-flight reservation remains reserved");
        Assertions.Equal(400L, inFlight.AvailableUnits, "in-flight reservation keeps budget held");

        ExecutionPermitResult retry = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.Equal(PolicyErrorCode.AlreadyStarted, retry.ErrorCode, "in-flight permit cannot be reissued");

        SettlementResult settlement = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(100));
        Assertions.True(settlement.Succeeded, "in-flight settlement after revocation");
        Assertions.Equal(400L, Fixtures.Snapshot(context.Policy).AvailableUnits, "in-flight settlement releases capacity");

        PolicyContext releaseContext = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket releaseTicket = Fixtures.AuthorizeTicket(releaseContext.Policy, Fixtures.CreateRequest());
        BudgetReservation releaseReservation = Fixtures.Reserve(releaseContext.Policy, releaseTicket, 100, "idem-release-in-flight");
        Assertions.True(releaseContext.Policy.BeginExecution(releaseReservation.ReservationId).Succeeded, "begin before release attempt");
        ReleaseResult inFlightRelease = releaseContext.Policy.Release(releaseReservation.ReservationId);
        Assertions.False(inFlightRelease.Succeeded, "release after begin");
        Assertions.Equal(PolicyErrorCode.ReservationInFlight, inFlightRelease.ErrorCode, "release in-flight code");
        Assertions.Equal(100L, Fixtures.Snapshot(releaseContext.Policy).ReservedUnits, "in-flight release keeps reservation");
        Assertions.True(
            releaseContext.Policy.Settle(releaseReservation.ReservationId, BudgetAmount.Zero).Succeeded,
            "settle an in-flight reservation at zero actual cost");
        Assertions.Equal(500L, Fixtures.Snapshot(releaseContext.Policy).AvailableUnits, "zero settlement releases capacity");
    }

    private static void RevokeBeforeBegin()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 100, "idem-revoke-before-begin");

        RevocationResult revoke = context.Policy.RevokeGrant(context.Grant.GrantId);
        Assertions.True(revoke.Succeeded, "revocation before begin");
        Assertions.Equal(1, revoke.ReleasedReservations, "pending reservation is released");
        Assertions.Equal(100L, revoke.ReleasedUnits, "pending units are released");

        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(0L, snapshot.ReservedUnits, "pending reservation released");
        Assertions.Equal(500L, snapshot.AvailableUnits, "all budget restored after revocation");

        ExecutionPermitResult begin = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(begin.Succeeded, "begin after revocation");
        Assertions.Equal(PolicyErrorCode.ReservationNotActive, begin.ErrorCode, "begin after release code");

        SettlementResult settle = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(10));
        Assertions.False(settle.Succeeded, "settle after release");
        Assertions.Equal(PolicyErrorCode.ReservationNotActive, settle.ErrorCode, "settle after release code");

        PolicyContext revokedTicketContext = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket pendingTicket = Fixtures.AuthorizeTicket(
            revokedTicketContext.Policy,
            Fixtures.CreateRequest(requestId: "request-revoked-before-reserve"));
        Assertions.True(
            revokedTicketContext.Policy.RevokeGrant(revokedTicketContext.Grant.GrantId).Succeeded,
            "revocation before reservation");
        ReservationResult deniedReservation = revokedTicketContext.Policy.Reserve(
            pendingTicket,
            BudgetAmount.FromUnits(100),
            "idem-revoked-before-reserve");
        Assertions.False(deniedReservation.Succeeded, "reservation after revocation");
        Assertions.Equal(PolicyErrorCode.GrantRevoked, deniedReservation.ErrorCode, "reservation after revocation code");
        Assertions.Equal(0L, Fixtures.Snapshot(revokedTicketContext.Policy).ReservedUnits, "revoked reservation holds no budget");
    }

    private static void BeginAfterGrantExpiry()
    {
        PolicyContext context = Fixtures.CreateContext(
            limit: 500,
            grant: Fixtures.CreateGrant(
                grantId: "grant-begin-expiry",
                expiresAt: Fixtures.Start.AddMinutes(10)),
            reservationLifetime: TimeSpan.FromHours(1));
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(
            requestId: "request-begin-expiry",
            grantId: "grant-begin-expiry"));
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            100,
            "idem-begin-grant-expiry",
            TimeSpan.FromHours(1));

        context.Clock.Advance(TimeSpan.FromMinutes(10));
        ExecutionPermitResult begin = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(begin.Succeeded, "begin after grant expiry");
        Assertions.Equal(PolicyErrorCode.GrantExpired, begin.ErrorCode, "begin after grant expiry code");
        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(0L, snapshot.ReservedUnits, "failed begin releases the reservation");
        Assertions.Equal(500L, snapshot.AvailableUnits, "failed begin restores budget");
    }

    private static void ExpiredReservation()
    {
        PolicyContext context = Fixtures.CreateContext(
            limit: 500,
            reservationLifetime: TimeSpan.FromMinutes(1));
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            100,
            "idem-expired-reservation",
            TimeSpan.FromMinutes(1));

        context.Clock.Advance(TimeSpan.FromMinutes(2));
        ExecutionPermitResult begin = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(begin.Succeeded, "begin on an expired reservation");
        Assertions.Equal(PolicyErrorCode.ReservationExpired, begin.ErrorCode, "expired begin code");

        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(0L, snapshot.ReservedUnits, "expired reservation released");
        Assertions.Equal(500L, snapshot.AvailableUnits, "expired reservation restores budget");
    }

    private static void CancelledBegin()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 100, "idem-cancelled-begin");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        ExecutionPermitResult begin = context.Policy.BeginExecution(
            reservation.ReservationId,
            cancellation.Token);
        Assertions.False(begin.Succeeded, "cancelled begin");
        Assertions.Equal(PolicyErrorCode.Cancelled, begin.ErrorCode, "cancelled begin code");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "cancelled begin releases budget");
    }

    private static void TicketConsumption()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation first = Fixtures.Reserve(context.Policy, ticket, 100, "idem-ticket-once");

        ReservationResult replay = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(100),
            "idem-ticket-once");
        Assertions.True(replay.Succeeded, "idempotent reservation replay");
        Assertions.True(replay.WasIdempotent, "reservation replay is marked idempotent");
        Assertions.NotNull(replay.Reservation, "replayed reservation");
        Assertions.Equal(first.ReservationId, replay.Reservation!.ReservationId, "replayed reservation id");
        Assertions.Equal(100L, Fixtures.Snapshot(context.Policy).ReservedUnits, "replay does not double reserve");

        ReservationResult secondKey = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(100),
            "idem-ticket-second-key");
        Assertions.False(secondKey.Succeeded, "consumed ticket with a new key");
        Assertions.Equal(PolicyErrorCode.AuthorizationConsumed, secondKey.ErrorCode, "consumed ticket code");
        Assertions.Equal(100L, Fixtures.Snapshot(context.Policy).ReservedUnits, "consumed ticket reserves nothing");

        PolicyContext forgedContext = Fixtures.CreateContext(limit: 500);
        AuthorizationTicket validTicket = Fixtures.AuthorizeTicket(forgedContext.Policy, Fixtures.CreateRequest());
        var forgedTicket = validTicket with
        {
            Request = Fixtures.CreateRequest(requestId: "request-forged", owner: "user-2"),
        };
        ReservationResult forged = forgedContext.Policy.Reserve(
            forgedTicket,
            BudgetAmount.FromUnits(10),
            "idem-forged-ticket");
        Assertions.False(forged.Succeeded, "modified ticket is rejected");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, forged.ErrorCode, "modified ticket code");
        Assertions.True(forged.Reservation is null, "modified ticket leaks no reservation");
        Assertions.True(forged.Audit.ReservationId is null, "modified ticket audit has no reservation id");
        Assertions.Equal(0L, Fixtures.Snapshot(forgedContext.Policy).ReservedUnits, "modified ticket reserves nothing");
    }
}
