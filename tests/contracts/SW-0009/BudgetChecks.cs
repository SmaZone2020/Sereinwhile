using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal static class BudgetChecks
{
    public static void RunReservationAndSettlement()
    {
        PartitionIsolation();
        ReserveSettleAndRelease();
        ConfigureBudget();
        InvalidInputs();
    }

    public static void RunRecoveryAndBoundaries()
    {
        IdempotentReserve();
        DuplicateSettlement();
        ExpirationRecovery();
        BoundaryArithmetic();
        ReservationTimeOverflow();
        CancellationLeavesStateIntact();
    }

    private static void PartitionIsolation()
    {
        var clock = new ManualClock(Fixtures.Start);
        var policy = new CapabilityBudgetPolicy(
            3,
            new[]
            {
                new BudgetAllocation(Fixtures.Owner, Fixtures.Agent, BudgetCategory.Background, BudgetAmount.FromUnits(100)),
                new BudgetAllocation(Fixtures.Owner, Fixtures.Agent, BudgetCategory.Maintenance, BudgetAmount.FromUnits(200)),
                new BudgetAllocation("user-2", Fixtures.Agent, BudgetCategory.Background, BudgetAmount.FromUnits(300)),
            },
            clock,
            new SequenceIds());
        Assertions.True(policy.RegisterGrant(Fixtures.CreateGrant()).Succeeded, "partition grant registration");

        AuthorizationTicket backgroundTicket = Fixtures.AuthorizeTicket(policy, Fixtures.CreateRequest());
        Fixtures.Reserve(policy, backgroundTicket, 40, "idem-partition-background");
        Assertions.Equal(40L, Fixtures.Snapshot(policy, BudgetCategory.Background).ReservedUnits, "background reserved");
        Assertions.Equal(0L, Fixtures.Snapshot(policy, BudgetCategory.Maintenance).ReservedUnits, "maintenance untouched");
        Assertions.Equal(0L, Fixtures.Snapshot(policy, BudgetCategory.Background, owner: "user-2").ReservedUnits, "other owner untouched");

        AuthorizationTicket maintenanceTicket = Fixtures.AuthorizeTicket(policy, Fixtures.CreateRequest(
            requestId: "request-maintenance",
            budgetCategory: BudgetCategory.Maintenance));
        Fixtures.Reserve(policy, maintenanceTicket, 50, "idem-partition-maintenance");
        Assertions.Equal(50L, Fixtures.Snapshot(policy, BudgetCategory.Maintenance).ReservedUnits, "maintenance reserved");
        Assertions.Equal(40L, Fixtures.Snapshot(policy, BudgetCategory.Background).ReservedUnits, "background remains isolated");

        AuthorizationTicket unknownTicket = Fixtures.AuthorizeTicket(policy, Fixtures.CreateRequest(
            requestId: "request-unknown-partition",
            budgetCategory: BudgetCategory.AuthorizedTask));
        ReservationResult unknown = policy.Reserve(
            unknownTicket,
            BudgetAmount.FromUnits(10),
            "idem-unknown-partition");
        Assertions.False(unknown.Succeeded, "reservation without a partition");
        Assertions.Equal(PolicyErrorCode.BudgetPartitionNotFound, unknown.ErrorCode, "missing partition code");
    }

    private static void ReserveSettleAndRelease()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-reserve-40");

        BudgetSnapshot before = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(40L, before.ReservedUnits, "reserved 40");
        Assertions.Equal(60L, before.AvailableUnits, "available after reserve");

        AuthorizationTicket secondTicket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(requestId: "request-second"));
        ReservationResult insufficient = context.Policy.Reserve(
            secondTicket,
            BudgetAmount.FromUnits(70),
            "idem-reserve-70");
        Assertions.False(insufficient.Succeeded, "reserve beyond available");
        Assertions.Equal(PolicyErrorCode.BudgetInsufficient, insufficient.ErrorCode, "insufficient budget code");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed reserve changes nothing");

        Fixtures.Begin(context.Policy, reservation);
        SettlementResult under = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(30));
        Assertions.True(under.Succeeded, "settle under reserved amount");
        Assertions.NotNull(under.Settlement, "under settlement");
        Assertions.Equal(10L, under.Settlement!.ReleasedUnits, "under settlement releases difference");
        Assertions.Equal(0L, under.Settlement.AdditionalUnits, "under settlement has no overage");
        BudgetSnapshot afterUnder = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(30L, afterUnder.SettledActualUnits, "under settlement actual");
        Assertions.Equal(70L, afterUnder.AvailableUnits, "under settlement available");
        ReleaseResult settledRelease = context.Policy.Release(reservation.ReservationId);
        Assertions.False(settledRelease.Succeeded, "release a settled reservation");
        Assertions.Equal(PolicyErrorCode.ReservationNotActive, settledRelease.ErrorCode, "release settled code");

        PolicyContext exactContext = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket exactTicket = Fixtures.AuthorizeTicket(exactContext.Policy, Fixtures.CreateRequest());
        BudgetReservation exactReservation = Fixtures.Reserve(exactContext.Policy, exactTicket, 40, "idem-exact");
        Fixtures.Begin(exactContext.Policy, exactReservation);
        SettlementResult exact = exactContext.Policy.Settle(
            exactReservation.ReservationId,
            BudgetAmount.FromUnits(40));
        Assertions.True(exact.Succeeded, "settle exact reserved amount");
        Assertions.Equal(0L, exact.Settlement!.ReleasedUnits, "exact settlement releases nothing");
        Assertions.Equal(60L, Fixtures.Snapshot(exactContext.Policy).AvailableUnits, "exact settlement available");

        PolicyContext overContext = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket overTicket = Fixtures.AuthorizeTicket(overContext.Policy, Fixtures.CreateRequest());
        BudgetReservation overReservation = Fixtures.Reserve(overContext.Policy, overTicket, 40, "idem-over");
        Fixtures.Begin(overContext.Policy, overReservation);
        SettlementResult over = overContext.Policy.Settle(
            overReservation.ReservationId,
            BudgetAmount.FromUnits(50));
        Assertions.True(over.Succeeded, "settle over reserved with headroom");
        Assertions.Equal(0L, over.Settlement!.ReleasedUnits, "over settlement releases nothing");
        Assertions.Equal(10L, over.Settlement.AdditionalUnits, "over settlement additional units");
        BudgetSnapshot afterOver = Fixtures.Snapshot(overContext.Policy);
        Assertions.Equal(50L, afterOver.SettledActualUnits, "over settlement actual");
        Assertions.Equal(50L, afterOver.AvailableUnits, "over settlement available");

        PolicyContext noHeadroomContext = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket noHeadroomTicket = Fixtures.AuthorizeTicket(noHeadroomContext.Policy, Fixtures.CreateRequest());
        BudgetReservation noHeadroomReservation = Fixtures.Reserve(noHeadroomContext.Policy, noHeadroomTicket, 100, "idem-no-headroom");
        Fixtures.Begin(noHeadroomContext.Policy, noHeadroomReservation);
        SettlementResult rejectedOver = noHeadroomContext.Policy.Settle(
            noHeadroomReservation.ReservationId,
            BudgetAmount.FromUnits(101));
        Assertions.False(rejectedOver.Succeeded, "settle over reserved without headroom");
        Assertions.Equal(PolicyErrorCode.BudgetInsufficient, rejectedOver.ErrorCode, "over settlement insufficient code");
        Assertions.Equal(100L, Fixtures.Snapshot(noHeadroomContext.Policy).ReservedUnits, "rejected settlement keeps reservation");
        Assertions.True(
            noHeadroomContext.Policy.Settle(noHeadroomReservation.ReservationId, BudgetAmount.FromUnits(100)).Succeeded,
            "settle exact after rejected overage");
        Assertions.Equal(0L, Fixtures.Snapshot(noHeadroomContext.Policy).AvailableUnits, "exact full settlement available");

        PolicyContext releaseContext = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket releaseTicket = Fixtures.AuthorizeTicket(releaseContext.Policy, Fixtures.CreateRequest());
        BudgetReservation releaseReservation = Fixtures.Reserve(releaseContext.Policy, releaseTicket, 40, "idem-release");
        ReleaseResult release = releaseContext.Policy.Release(releaseReservation.ReservationId);
        Assertions.True(release.Succeeded, "release active reservation");
        Assertions.Equal(40L, release.ReleasedUnits, "release units");
        Assertions.Equal(100L, Fixtures.Snapshot(releaseContext.Policy).AvailableUnits, "release restores budget");
        ReleaseResult replay = releaseContext.Policy.Release(releaseReservation.ReservationId);
        Assertions.True(replay.Succeeded, "duplicate release is idempotent");
        Assertions.True(replay.WasIdempotent, "duplicate release marked idempotent");
        Assertions.Equal(0L, replay.ReleasedUnits, "duplicate release releases nothing");

        SettlementResult afterRelease = releaseContext.Policy.Settle(
            releaseReservation.ReservationId,
            BudgetAmount.FromUnits(10));
        Assertions.False(afterRelease.Succeeded, "settle a released reservation");
        Assertions.Equal(PolicyErrorCode.ReservationNotActive, afterRelease.ErrorCode, "settle released code");

        PolicyContext unknownContext = Fixtures.CreateContext(limit: 100);
        SettlementResult unknownSettlement = unknownContext.Policy.Settle(
            "res-unknown",
            BudgetAmount.FromUnits(10));
        Assertions.Equal(PolicyErrorCode.ReservationNotFound, unknownSettlement.ErrorCode, "unknown settlement");
        ReleaseResult unknownRelease = unknownContext.Policy.Release("res-unknown");
        Assertions.Equal(PolicyErrorCode.ReservationNotFound, unknownRelease.ErrorCode, "unknown release");
    }

    private static void ConfigureBudget()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 50, "idem-configure");
        Fixtures.Begin(context.Policy, reservation);
        Assertions.True(
            context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(50)).Succeeded,
            "settle before budget reconfiguration");

        BudgetConfigurationResult mismatch = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.Background,
            BudgetAmount.FromUnits(200),
            expectedVersion: 0);
        Assertions.False(mismatch.Succeeded, "budget version mismatch");
        Assertions.Equal(PolicyErrorCode.BudgetVersionMismatch, mismatch.ErrorCode, "budget version mismatch code");

        BudgetConfigurationResult belowCommitted = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.Background,
            BudgetAmount.FromUnits(40),
            expectedVersion: 1);
        Assertions.False(belowCommitted.Succeeded, "limit below committed actual");
        Assertions.Equal(PolicyErrorCode.BudgetLimitBelowCommitted, belowCommitted.ErrorCode, "limit below committed code");

        BudgetConfigurationResult updated = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.Background,
            BudgetAmount.FromUnits(200),
            expectedVersion: 1);
        Assertions.True(updated.Succeeded, "budget update");
        Assertions.NotNull(updated.Snapshot, "updated snapshot");
        Assertions.Equal(200L, updated.Snapshot!.LimitUnits, "updated limit");
        Assertions.Equal(2L, updated.Snapshot.Version, "updated version");

        BudgetConfigurationResult newMismatch = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.AuthorizedTask,
            BudgetAmount.FromUnits(75),
            expectedVersion: 1);
        Assertions.Equal(PolicyErrorCode.BudgetVersionMismatch, newMismatch.ErrorCode, "new partition expected version");

        BudgetConfigurationResult created = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.AuthorizedTask,
            BudgetAmount.FromUnits(75),
            expectedVersion: 0);
        Assertions.True(created.Succeeded, "new budget partition");
        Assertions.NotNull(created.Snapshot, "new partition snapshot");
        Assertions.Equal(75L, created.Snapshot!.LimitUnits, "new partition limit");
        Assertions.Equal(1L, created.Snapshot.Version, "new partition version");

        BudgetConfigurationResult invalid = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            (BudgetCategory)99,
            BudgetAmount.FromUnits(10),
            expectedVersion: 0);
        Assertions.Equal(PolicyErrorCode.InvalidRequest, invalid.ErrorCode, "invalid budget category");
    }

    private static void InvalidInputs()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());

        ReservationResult zero = context.Policy.Reserve(ticket, BudgetAmount.Zero, "idem-zero");
        Assertions.Equal(PolicyErrorCode.AmountMustBePositive, zero.ErrorCode, "zero reservation amount");

        ReservationResult missingKey = context.Policy.Reserve(ticket, BudgetAmount.FromUnits(10), string.Empty);
        Assertions.Equal(PolicyErrorCode.IdempotencyKeyRequired, missingKey.ErrorCode, "missing idempotency key");

        ReservationResult badLifetime = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(10),
            "idem-bad-lifetime",
            TimeSpan.Zero);
        Assertions.Equal(PolicyErrorCode.InvalidRequest, badLifetime.ErrorCode, "invalid reservation lifetime");

        ReservationResult nullTicket = context.Policy.Reserve(
            null!,
            BudgetAmount.FromUnits(10),
            "idem-null-ticket");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, nullTicket.ErrorCode, "null ticket");

        Assertions.False(BudgetAmount.TryFromUnits(-1, out _), "negative budget amount");
        Assertions.Throws<ArgumentOutOfRangeException>(
            () => BudgetAmount.FromUnits(-1),
            "negative budget amount factory");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "invalid inputs reserve nothing");
    }

    private static void IdempotentReserve()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation first = Fixtures.Reserve(context.Policy, ticket, 40, "idem-same-key");

        ReservationResult replay = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(40),
            "idem-same-key");
        Assertions.True(replay.Succeeded, "idempotent reserve replay");
        Assertions.True(replay.WasIdempotent, "idempotent reserve replay flag");
        Assertions.Equal(first.ReservationId, replay.Reservation!.ReservationId, "idempotent reserve id");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "idempotent reserve does not double count");

        ReservationResult conflict = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(41),
            "idem-same-key");
        Assertions.False(conflict.Succeeded, "reserve idempotency conflict");
        Assertions.Equal(PolicyErrorCode.IdempotencyConflict, conflict.ErrorCode, "reserve conflict code");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "conflict does not reserve");
    }

    private static void DuplicateSettlement()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-duplicate-settle");
        Fixtures.Begin(context.Policy, reservation);

        SettlementResult first = context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(30));
        Assertions.True(first.Succeeded, "first settlement");
        SettlementResult replay = context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(30));
        Assertions.True(replay.Succeeded, "duplicate settlement is idempotent");
        Assertions.True(replay.Settlement!.WasIdempotent, "duplicate settlement marked idempotent");
        BudgetSnapshot after = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(30L, after.SettledActualUnits, "duplicate settlement charges once");
        Assertions.Equal(70L, after.AvailableUnits, "duplicate settlement available");

        SettlementResult conflict = context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(31));
        Assertions.False(conflict.Succeeded, "settlement with a different actual cost");
        Assertions.Equal(PolicyErrorCode.SettlementConflict, conflict.ErrorCode, "settlement conflict code");
        Assertions.Equal(30L, Fixtures.Snapshot(context.Policy).SettledActualUnits, "settlement conflict changes nothing");
    }

    private static void ExpirationRecovery()
    {
        PolicyContext context = Fixtures.CreateContext(
            limit: 100,
            reservationLifetime: TimeSpan.FromMinutes(1));
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            40,
            "idem-expiry",
            TimeSpan.FromMinutes(1));

        context.Clock.Advance(TimeSpan.FromMinutes(2));
        ExpirationRecoveryResult recovered = context.Policy.RecoverExpiredReservations();
        Assertions.Equal(1, recovered.RecoveredReservations, "recovered reservation count");
        Assertions.Equal(0, recovered.RetainedInFlightReservations, "no in-flight retention");
        Assertions.Equal(40L, recovered.ReleasedUnits, "recovered units");
        BudgetSnapshot afterRecovery = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(0L, afterRecovery.ReservedUnits, "recovery releases reservation");
        Assertions.Equal(100L, afterRecovery.AvailableUnits, "recovery restores budget");

        ExpirationRecoveryResult second = context.Policy.RecoverExpiredReservations();
        Assertions.Equal(0, second.RecoveredReservations, "recovery is idempotent");
        ReservationResult reusedKey = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(40),
            "idem-expiry");
        Assertions.Equal(PolicyErrorCode.ReservationExpired, reusedKey.ErrorCode, "reused idempotency key after expiry");
        Assertions.Equal(PolicyErrorCode.ReservationExpired, context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(10)).ErrorCode, "settle recovered reservation");
        Assertions.Equal(PolicyErrorCode.ReservationExpired, context.Policy.Release(
            reservation.ReservationId).ErrorCode, "release recovered reservation");
        Assertions.Equal(PolicyErrorCode.ReservationExpired, context.Policy.BeginExecution(
            reservation.ReservationId).ErrorCode, "begin recovered reservation");

        PolicyContext lazyContext = Fixtures.CreateContext(
            limit: 100,
            reservationLifetime: TimeSpan.FromMinutes(1));
        AuthorizationTicket lazyTicket = Fixtures.AuthorizeTicket(lazyContext.Policy, Fixtures.CreateRequest());
        Fixtures.Reserve(lazyContext.Policy, lazyTicket, 40, "idem-lazy-expiry", TimeSpan.FromMinutes(1));
        lazyContext.Clock.Advance(TimeSpan.FromMinutes(2));
        AuthorizationTicket newTicket = Fixtures.AuthorizeTicket(lazyContext.Policy, Fixtures.CreateRequest(requestId: "request-lazy-new"));
        BudgetReservation newReservation = Fixtures.Reserve(lazyContext.Policy, newTicket, 60, "idem-lazy-new");
        Assertions.NotNull(newReservation, "new reservation after lazy expiry");
        BudgetSnapshot afterLazy = Fixtures.Snapshot(lazyContext.Policy);
        Assertions.Equal(60L, afterLazy.ReservedUnits, "lazy expiry reclaims old reservation");
        Assertions.Equal(40L, afterLazy.AvailableUnits, "lazy expiry makes budget available");

        PolicyContext inFlightContext = Fixtures.CreateContext(
            limit: 100,
            reservationLifetime: TimeSpan.FromMinutes(1));
        AuthorizationTicket inFlightTicket = Fixtures.AuthorizeTicket(inFlightContext.Policy, Fixtures.CreateRequest());
        BudgetReservation inFlightReservation = Fixtures.Reserve(
            inFlightContext.Policy,
            inFlightTicket,
            40,
            "idem-expiry-in-flight",
            TimeSpan.FromMinutes(1));
        Assertions.True(inFlightContext.Policy.BeginExecution(inFlightReservation.ReservationId).Succeeded, "begin before expiry");
        inFlightContext.Clock.Advance(TimeSpan.FromMinutes(2));
        ExpirationRecoveryResult retained = inFlightContext.Policy.RecoverExpiredReservations();
        Assertions.Equal(0, retained.RecoveredReservations, "in-flight reservation is not recovered");
        Assertions.Equal(1, retained.RetainedInFlightReservations, "in-flight reservation is retained");
        Assertions.Equal(40L, Fixtures.Snapshot(inFlightContext.Policy).ReservedUnits, "in-flight reservation remains held");
        SettlementResult afterExpiry = inFlightContext.Policy.Settle(
            inFlightReservation.ReservationId,
            BudgetAmount.FromUnits(30));
        Assertions.True(afterExpiry.Succeeded, "in-flight settlement after reservation expiry");
        Assertions.Equal(70L, Fixtures.Snapshot(inFlightContext.Policy).AvailableUnits, "in-flight settlement releases capacity");
    }

    private static void BoundaryArithmetic()
    {
        Assertions.True(
            BudgetAmount.TryFromUnits(long.MaxValue, out BudgetAmount maximum),
            "maximum budget amount");
        Assertions.Equal(long.MaxValue, maximum.Units, "maximum budget units");

        PolicyContext context = Fixtures.CreateContext(limit: long.MaxValue);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            long.MaxValue - 1,
            "idem-boundary");
        BudgetSnapshot atBoundary = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(1L, atBoundary.AvailableUnits, "one unit remains at the boundary");

        AuthorizationTicket overflowTicket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(requestId: "request-boundary-overflow"));
        ReservationResult overflow = context.Policy.Reserve(
            overflowTicket,
            BudgetAmount.FromUnits(2),
            "idem-boundary-overflow");
        Assertions.False(overflow.Succeeded, "reserve past the boundary");
        Assertions.Equal(PolicyErrorCode.BudgetInsufficient, overflow.ErrorCode, "boundary reserve code");
        Assertions.Equal(1L, Fixtures.Snapshot(context.Policy).AvailableUnits, "boundary arithmetic does not wrap");

        Fixtures.Begin(context.Policy, reservation);
        SettlementResult settleMaximum = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(long.MaxValue));
        Assertions.True(settleMaximum.Succeeded, "settle at maximum actual cost");
        Assertions.Equal(1L, settleMaximum.Settlement!.AdditionalUnits, "maximum settlement overage");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).AvailableUnits, "maximum settlement exhausts the partition");

        AuthorizationTicket exhaustedTicket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(requestId: "request-boundary-exhausted"));
        ReservationResult exhausted = context.Policy.Reserve(
            exhaustedTicket,
            BudgetAmount.FromUnits(1),
            "idem-boundary-exhausted");
        Assertions.Equal(PolicyErrorCode.BudgetInsufficient, exhausted.ErrorCode, "exhausted boundary partition");
    }

    private static void ReservationTimeOverflow()
    {
        var clock = new ManualClock(DateTimeOffset.MaxValue.AddMinutes(-1));
        CapabilityBudgetPolicy policy = Fixtures.CreatePolicy(
            clock,
            limit: 100,
            authorizationLifetime: TimeSpan.FromSeconds(10));
        Assertions.True(
            policy.RegisterGrant(Fixtures.CreateGrant(
                grantId: "grant-reserve-time-overflow",
                expiresAt: DateTimeOffset.MaxValue)).Succeeded,
            "reserve time-overflow grant registration");
        AuthorizationResult authorization = policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-reserve-time-overflow",
            grantId: "grant-reserve-time-overflow"));
        Assertions.True(authorization.Allowed, "authorization before reserve time overflow");

        ReservationResult overflow = policy.Reserve(
            authorization.Ticket!,
            BudgetAmount.FromUnits(40),
            "idem-reserve-time-overflow");
        Assertions.False(overflow.Succeeded, "reservation at the maximum time boundary");
        Assertions.Equal(PolicyErrorCode.TimeOverflow, overflow.ErrorCode, "reservation time overflow code");
        Assertions.True(overflow.Reservation is null, "reservation time overflow returns no reservation");
        Assertions.Equal(0L, Fixtures.Snapshot(policy).ReservedUnits, "reservation time overflow reserves nothing");

        ReservationResult retry = policy.Reserve(
            authorization.Ticket!,
            BudgetAmount.FromUnits(40),
            "idem-reserve-time-overflow",
            TimeSpan.FromSeconds(10));
        Assertions.True(retry.Succeeded, "reservation after a shorter lifetime");
        Assertions.Equal(40L, Fixtures.Snapshot(policy).ReservedUnits, "reservation retry reserves once");
    }

    private static void CancellationLeavesStateIntact()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 100);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-cancel-state");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        SettlementResult settle = context.Policy.Settle(
            reservation.ReservationId,
            BudgetAmount.FromUnits(30),
            cancellation.Token);
        Assertions.Equal(PolicyErrorCode.Cancelled, settle.ErrorCode, "cancelled settlement");
        ReleaseResult release = context.Policy.Release(reservation.ReservationId, cancellation.Token);
        Assertions.Equal(PolicyErrorCode.Cancelled, release.ErrorCode, "cancelled release");
        ExpirationRecoveryResult recovery = context.Policy.RecoverExpiredReservations(cancellation.Token);
        Assertions.Equal(0, recovery.RecoveredReservations, "cancelled recovery");
        BudgetConfigurationResult configuration = context.Policy.ConfigureBudget(
            Fixtures.Owner,
            Fixtures.Agent,
            BudgetCategory.Background,
            BudgetAmount.FromUnits(200),
            expectedVersion: 1,
            cancellationToken: cancellation.Token);
        Assertions.Equal(PolicyErrorCode.Cancelled, configuration.ErrorCode, "cancelled budget configuration");

        AuthorizationTicket canceledTicket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest(requestId: "request-cancel-reserve"));
        ReservationResult reserve = context.Policy.Reserve(
            canceledTicket,
            BudgetAmount.FromUnits(10),
            "idem-cancel-reserve",
            lifetime: null,
            cancellationToken: cancellation.Token);
        Assertions.Equal(PolicyErrorCode.Cancelled, reserve.ErrorCode, "cancelled reserve");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "cancellation leaves the reservation intact");
    }
}
