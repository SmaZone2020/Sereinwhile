using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal static class AtomicityChecks
{
    public static void Run()
    {
        AuditIdFailureOnAuthorization();
        TicketIdFailureOnAuthorization();
        AuditIdFailureOnGrantRegistration();
        AuditIdFailureOnRevocation();
        AuditIdFailureOnReservation();
        ReservationIdFailure();
        AuditIdFailureOnBeginExecution();
        PermitIdFailure();
        AuditIdFailureOnSettlement();
        AuditIdFailureOnRelease();
        AuditIdFailureOnRecovery();
        AuditIdFailureOnBudgetConfiguration();
        DuplicateTicketIdentifier();
        TicketIdentifierReuseAfterCleanup();
        DuplicateReservationIdentifier();
        DuplicatePermitIdentifier();
        MalformedGeneratedIdentifiers();
        ForgedTicketIdempotencyProbe();
    }

    private static void AuditIdFailureOnAuthorization()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationRequest request = Fixtures.CreateRequest(requestId: "request-audit-auth");

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Authorize(request),
            "audit identifier failure during authorization");
        ids.ThrowOnPrefix = null;

        AuthorizationResult result = context.Policy.Authorize(request);
        Assertions.True(result.Allowed, "authorization after audit failure");
        Assertions.Equal("auth-1", result.Ticket!.TicketId, "failed authorization consumed no ticket identifier");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed authorization holds no budget");
    }

    private static void TicketIdFailureOnAuthorization()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);

        ids.ThrowOnPrefix = "auth";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Authorize(Fixtures.CreateRequest(requestId: "request-auth-id-failure")),
            "ticket identifier failure during authorization");
        ids.ThrowOnPrefix = null;

        AuthorizationResult result = context.Policy.Authorize(Fixtures.CreateRequest(requestId: "request-auth-id-failure"));
        Assertions.True(result.Allowed, "authorization after ticket identifier failure");
        Assertions.Equal("auth-1", result.Ticket!.TicketId, "failed authorization did not leak a ticket");
    }

    private static void AuditIdFailureOnGrantRegistration()
    {
        var clock = new ManualClock(Fixtures.Start);
        var ids = new SequenceIds();
        CapabilityBudgetPolicy policy = Fixtures.CreatePolicy(clock, idGenerator: ids);

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => policy.RegisterGrant(Fixtures.CreateGrant()),
            "audit identifier failure during grant registration");
        ids.ThrowOnPrefix = null;

        AuthorizationResult denied = policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-after-grant-audit-failure",
            grantId: null));
        Assertions.False(denied.Allowed, "authorization after failed grant registration");
        Assertions.Equal(PolicyErrorCode.GrantMissing, denied.ErrorCode, "failed grant registration registered nothing");
        Assertions.True(policy.RegisterGrant(Fixtures.CreateGrant()).Succeeded, "grant registration after audit failure");
    }

    private static void AuditIdFailureOnRevocation()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.RevokeGrant(context.Grant.GrantId),
            "audit identifier failure during revocation");
        ids.ThrowOnPrefix = null;

        AuthorizationResult allowed = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-after-revoke-audit-failure"));
        Assertions.True(allowed.Allowed, "grant remains usable after failed revocation");
    }

    private static void AuditIdFailureOnReservation()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Reserve(ticket, BudgetAmount.FromUnits(40), "idem-audit-reserve"),
            "audit identifier failure during reservation");
        ids.ThrowOnPrefix = null;

        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed reservation holds no budget");
        Fixtures.Reserve(context.Policy, ticket, 40, "idem-audit-reserve");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "retry after audit failure reserves once");
    }

    private static void ReservationIdFailure()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());

        ids.ThrowOnPrefix = "res";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Reserve(ticket, BudgetAmount.FromUnits(40), "idem-res-id-failure"),
            "reservation identifier failure");
        ids.ThrowOnPrefix = null;

        Assertions.False(context.Policy.TryGetReservation("res-1", out _), "failed reservation identifier was not recorded");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed reservation identifier holds no budget");

        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-res-id-failure");
        Assertions.Equal("res-1", reservation.ReservationId, "failed reservation did not consume an identifier");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "retry after identifier failure reserves once");
    }

    private static void AuditIdFailureOnBeginExecution()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-begin-audit");

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.BeginExecution(reservation.ReservationId),
            "audit identifier failure during begin execution");
        ids.ThrowOnPrefix = null;

        AssertReservationNotStarted(context, reservation, "audit failure during begin");
        ExecutionPermit permit = Fixtures.Begin(context.Policy, reservation);
        Assertions.Equal("permit-1", permit.PermitId, "failed begin did not consume a permit identifier");
    }

    private static void PermitIdFailure()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-permit-id-failure");

        ids.ThrowOnPrefix = "permit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.BeginExecution(reservation.ReservationId),
            "permit identifier failure");
        ids.ThrowOnPrefix = null;

        AssertReservationNotStarted(context, reservation, "permit identifier failure");
        ExecutionPermit permit = Fixtures.Begin(context.Policy, reservation);
        Assertions.Equal("permit-1", permit.PermitId, "failed permit did not consume an identifier");
    }

    private static void AuditIdFailureOnSettlement()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-settle-audit");
        Fixtures.Begin(context.Policy, reservation);

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(30)),
            "audit identifier failure during settlement");
        ids.ThrowOnPrefix = null;

        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(0L, snapshot.SettledActualUnits, "failed settlement charged nothing");
        Assertions.Equal(40L, snapshot.ReservedUnits, "failed settlement kept the reservation");
        Assertions.True(
            context.Policy.TryGetReservation(reservation.ReservationId, out BudgetReservation? unchanged),
            "reservation after failed settlement");
        BudgetReservation inFlight = Assertions.NotNull(unchanged, "reservation after failed settlement");
        Assertions.True(inFlight.ExecutionStarted, "failed settlement kept execution state");
        Assertions.Equal(ReservationState.Active, inFlight.State, "failed settlement kept the reservation active");
        Assertions.True(
            context.Policy.Settle(reservation.ReservationId, BudgetAmount.FromUnits(30)).Succeeded,
            "settlement after audit failure");
    }

    private static void AuditIdFailureOnRelease()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-release-audit");

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.Release(reservation.ReservationId),
            "audit identifier failure during release");
        ids.ThrowOnPrefix = null;

        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed release kept the reservation");
        Assertions.True(
            context.Policy.TryGetReservation(reservation.ReservationId, out BudgetReservation? unchanged),
            "reservation after failed release");
        BudgetReservation active = Assertions.NotNull(unchanged, "reservation after failed release");
        Assertions.Equal(ReservationState.Active, active.State, "failed release kept the reservation active");
        Assertions.True(context.Policy.Release(reservation.ReservationId).Succeeded, "release after audit failure");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "release after audit failure clears the reservation");
    }

    private static void AuditIdFailureOnRecovery()
    {
        var ids = new SequenceIds();
        PolicyContext context = Fixtures.CreateContext(
            limit: 500,
            reservationLifetime: TimeSpan.FromMinutes(1),
            idGenerator: ids);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, Fixtures.CreateRequest());
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            40,
            "idem-recovery-audit",
            TimeSpan.FromMinutes(1));

        context.Clock.Advance(TimeSpan.FromMinutes(2));
        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.RecoverExpiredReservations(),
            "audit identifier failure during recovery");
        ids.ThrowOnPrefix = null;

        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "failed recovery kept the reservation");
        Assertions.True(
            context.Policy.TryGetReservation(reservation.ReservationId, out BudgetReservation? unchanged),
            "reservation after failed recovery");
        BudgetReservation expired = Assertions.NotNull(unchanged, "reservation after failed recovery");
        Assertions.Equal(ReservationState.Active, expired.State, "failed recovery kept the reservation active");
        Assertions.True(context.Policy.RecoverExpiredReservations().Succeeded, "recovery after audit failure");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "recovery after audit failure releases the reservation");
    }

    private static void AuditIdFailureOnBudgetConfiguration()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);

        ids.ThrowOnPrefix = "audit";
        Assertions.Throws<InvalidOperationException>(
            () => context.Policy.ConfigureBudget(
                Fixtures.Owner,
                Fixtures.Agent,
                BudgetCategory.Background,
                BudgetAmount.FromUnits(900),
                expectedVersion: 1),
            "audit identifier failure during budget configuration");
        ids.ThrowOnPrefix = null;

        BudgetSnapshot snapshot = Fixtures.Snapshot(context.Policy);
        Assertions.Equal(500L, snapshot.LimitUnits, "failed budget configuration kept the limit");
        Assertions.Equal(1L, snapshot.Version, "failed budget configuration kept the version");
    }

    private static void DuplicateTicketIdentifier()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        ids.Enqueue("auth", "auth-dup");
        ids.Enqueue("auth", "auth-dup");

        AuthorizationRequest firstRequest = Fixtures.CreateRequest(requestId: "request-ticket-first");
        AuthorizationRequest secondRequest = Fixtures.CreateRequest(requestId: "request-ticket-second");
        AuthorizationTicket first = Fixtures.AuthorizeTicket(context.Policy, firstRequest);

        AuthorizationResult duplicate = context.Policy.Authorize(secondRequest);
        Assertions.False(duplicate.Allowed, "duplicate ticket identifier authorization");
        Assertions.Equal(PolicyErrorCode.IdentifierConflict, duplicate.ErrorCode, "duplicate ticket identifier code");
        Assertions.True(duplicate.Ticket is null, "duplicate ticket identifier issued no ticket");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "duplicate ticket identifier reserved nothing");

        var forged = first with { Request = secondRequest };
        ReservationResult forgedResult = context.Policy.Reserve(
            forged,
            BudgetAmount.FromUnits(10),
            "idem-forged-duplicate-ticket");
        Assertions.False(forgedResult.Succeeded, "duplicate ticket identifier did not replace the existing ticket");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, forgedResult.ErrorCode, "forged duplicate ticket code");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "forged duplicate ticket reserved nothing");

        Fixtures.Reserve(context.Policy, first, 10, "idem-original-ticket");
        Assertions.Equal(10L, Fixtures.Snapshot(context.Policy).ReservedUnits, "original ticket still works after duplicate denial");
    }

    private static void TicketIdentifierReuseAfterCleanup()
    {
        var ids = new SequenceIds();
        PolicyContext context = Fixtures.CreateContext(
            limit: 500,
            authorizationLifetime: TimeSpan.FromSeconds(30),
            idGenerator: ids);

        ids.Enqueue("auth", "auth-reused");
        AuthorizationTicket first = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-ticket-reuse-first"));
        Assertions.Equal("auth-reused", first.TicketId, "first reused ticket identifier");

        context.Clock.Advance(TimeSpan.FromSeconds(31));
        AuthorizationTicket cleanupTicket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-ticket-reuse-cleanup"));
        Assertions.Equal("auth-1", cleanupTicket.TicketId, "cleanup authorization ticket identifier");

        ids.Enqueue("auth", "auth-reused");
        AuthorizationResult reused = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-ticket-reuse-second"));
        Assertions.False(reused.Allowed, "ticket identifier reuse after cleanup");
        Assertions.Equal(PolicyErrorCode.IdentifierConflict, reused.ErrorCode, "ticket identifier reuse code");
        Assertions.True(reused.Ticket is null, "ticket identifier reuse issues no ticket");

        AuthorizationResult replay = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-ticket-reuse-first"));
        Assertions.False(replay.Allowed, "expired request replay after refused reuse");
        Assertions.Equal(PolicyErrorCode.AuthorizationExpired, replay.ErrorCode, "expired request replay code");
        Assertions.True(replay.Ticket is null, "expired request replay issues no ticket");
    }

    private static void DuplicateReservationIdentifier()
    {
        PolicyContext context = CreateContext(out SequenceIds ids);
        ids.Enqueue("res", "res-dup");
        ids.Enqueue("res", "res-dup");

        AuthorizationTicket firstTicket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-res-first"));
        AuthorizationTicket secondTicket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-res-second"));
        BudgetReservation first = Fixtures.Reserve(context.Policy, firstTicket, 40, "idem-res-first");

        ReservationResult duplicate = context.Policy.Reserve(secondTicket, BudgetAmount.FromUnits(30), "idem-res-second");
        Assertions.False(duplicate.Succeeded, "duplicate reservation identifier");
        Assertions.Equal(PolicyErrorCode.IdentifierConflict, duplicate.ErrorCode, "duplicate reservation identifier code");
        Assertions.True(duplicate.Reservation is null, "duplicate reservation identifier returned no reservation");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "duplicate reservation identifier did not reserve budget");

        Assertions.True(
            context.Policy.TryGetReservation("res-dup", out BudgetReservation? existing),
            "original reservation after duplicate identifier");
        BudgetReservation original = Assertions.NotNull(existing, "original reservation after duplicate identifier");
        Assertions.Equal(first.ReservationId, original.ReservationId, "duplicate reservation identifier kept the original id");
        Assertions.Equal("idem-res-first", original.IdempotencyKey, "duplicate reservation identifier kept the original key");

        ReservationResult retry = context.Policy.Reserve(secondTicket, BudgetAmount.FromUnits(30), "idem-res-second-retry");
        Assertions.True(retry.Succeeded, "reservation after duplicate identifier denial");
        Assertions.Equal("res-1", retry.Reservation!.ReservationId, "duplicate reservation did not consume the next identifier");
        Assertions.Equal(70L, Fixtures.Snapshot(context.Policy).ReservedUnits, "retry after duplicate identifier reserves once");
    }

    private static void DuplicatePermitIdentifier()
    {
        PolicyContext context = CreateContext(out SequenceIds ids, limit: 500);
        AuthorizationTicket firstTicket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-permit-first"));
        AuthorizationTicket secondTicket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-permit-second"));
        BudgetReservation first = Fixtures.Reserve(context.Policy, firstTicket, 40, "idem-permit-first");
        BudgetReservation second = Fixtures.Reserve(context.Policy, secondTicket, 40, "idem-permit-second");

        ids.Enqueue("permit", "permit-dup");
        ids.Enqueue("permit", "permit-dup");

        ExecutionPermitResult firstBegin = context.Policy.BeginExecution(first.ReservationId);
        Assertions.True(firstBegin.Succeeded, "first permit issuance");
        Assertions.Equal("permit-dup", firstBegin.Permit!.PermitId, "first permit identifier");

        ExecutionPermitResult duplicate = context.Policy.BeginExecution(second.ReservationId);
        Assertions.False(duplicate.Succeeded, "duplicate permit identifier");
        Assertions.Equal(PolicyErrorCode.IdentifierConflict, duplicate.ErrorCode, "duplicate permit identifier code");
        Assertions.True(duplicate.Permit is null, "duplicate permit identifier issues no permit");
        BudgetReservation unchanged = Assertions.NotNull(duplicate.Reservation, "reservation after duplicate permit");
        Assertions.Equal(ReservationState.Active, unchanged.State, "duplicate permit keeps the reservation active");
        Assertions.False(unchanged.ExecutionStarted, "duplicate permit does not start execution");
        Assertions.Equal(80L, Fixtures.Snapshot(context.Policy).ReservedUnits, "duplicate permit holds only the reservations");

        ExecutionPermitResult retry = context.Policy.BeginExecution(second.ReservationId);
        Assertions.True(retry.Succeeded, "begin after duplicate permit denial");
        Assertions.Equal("permit-1", retry.Permit!.PermitId, "duplicate permit did not consume the next identifier");
        Assertions.True(retry.Reservation!.ExecutionStarted, "retry after duplicate permit starts execution");
    }

    private static void MalformedGeneratedIdentifiers()
    {
        PolicyContext context = CreateContext(out SequenceIds ids, limit: 500);
        AuthorizationRequest request = Fixtures.CreateRequest(requestId: "request-malformed-ids");

        ids.Enqueue("auth", "bad auth");
        AuthorizationResult authorization = context.Policy.Authorize(request);
        Assertions.False(authorization.Allowed, "malformed ticket identifier");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, authorization.ErrorCode, "malformed ticket identifier code");
        Assertions.True(authorization.Ticket is null, "malformed ticket identifier issues no ticket");

        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, request);
        Assertions.Equal("auth-1", ticket.TicketId, "malformed ticket did not consume an identifier");

        ids.Enqueue("res", "bad res");
        ReservationResult reservationDenied = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(40),
            "idem-malformed-res");
        Assertions.False(reservationDenied.Succeeded, "malformed reservation identifier");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, reservationDenied.ErrorCode, "malformed reservation identifier code");
        Assertions.True(reservationDenied.Reservation is null, "malformed reservation identifier returns no reservation");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "malformed reservation reserves nothing");

        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-malformed-res");
        Assertions.Equal("res-1", reservation.ReservationId, "malformed reservation did not consume an identifier");

        ids.Enqueue("permit", "bad permit");
        ExecutionPermitResult permitDenied = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(permitDenied.Succeeded, "malformed permit identifier");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, permitDenied.ErrorCode, "malformed permit identifier code");
        Assertions.True(permitDenied.Permit is null, "malformed permit identifier issues no permit");
        BudgetReservation unchanged = Assertions.NotNull(permitDenied.Reservation, "reservation after malformed permit");
        Assertions.False(unchanged.ExecutionStarted, "malformed permit does not start execution");
        Assertions.Equal(ReservationState.Active, unchanged.State, "malformed permit keeps the reservation active");

        ExecutionPermit permit = Fixtures.Begin(context.Policy, reservation);
        Assertions.Equal("permit-1", permit.PermitId, "malformed permit did not consume an identifier");
    }

    private static void ForgedTicketIdempotencyProbe()
    {
        PolicyContext context = CreateContext(out _, limit: 500);
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-probe"));
        BudgetReservation reservation = Fixtures.Reserve(context.Policy, ticket, 40, "idem-probe");

        var forged = ticket with { TicketId = "auth-forged-probe" };
        ReservationResult forgedResult = context.Policy.Reserve(
            forged,
            BudgetAmount.FromUnits(40),
            "idem-probe");
        Assertions.False(forgedResult.Succeeded, "forged ticket idempotency probe");
        Assertions.Equal(PolicyErrorCode.AuthorizationNotFound, forgedResult.ErrorCode, "forged ticket probe code");
        Assertions.True(forgedResult.Reservation is null, "forged ticket probe leaks no reservation");
        Assertions.True(forgedResult.Audit.ReservationId is null, "forged ticket probe audit has no reservation id");
        Assertions.DoesNotContain(
            reservation.ReservationId,
            forgedResult.Audit.ToString(),
            "forged ticket probe audit text");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "forged ticket probe reserves nothing");

        var forgedChangedRequest = ticket with
        {
            TicketId = "auth-forged-probe-2",
            Request = ticket.Request with { RequestId = "request-probe-other" },
        };
        ReservationResult changed = context.Policy.Reserve(
            forgedChangedRequest,
            BudgetAmount.FromUnits(1),
            "idem-probe-other");
        Assertions.False(changed.Succeeded, "forged ticket with a changed request");
        Assertions.Equal(PolicyErrorCode.AuthorizationNotFound, changed.ErrorCode, "forged changed request code");
        Assertions.True(changed.Reservation is null, "forged changed request leaks no reservation");
        Assertions.True(changed.Audit.ReservationId is null, "forged changed request audit has no reservation id");
    }

    private static PolicyContext CreateContext(out SequenceIds ids, long limit = 500)
    {
        ids = new SequenceIds();
        return Fixtures.CreateContext(limit: limit, idGenerator: ids);
    }

    private static void AssertReservationNotStarted(
        PolicyContext context,
        BudgetReservation reservation,
        string subject)
    {
        Assertions.True(
            context.Policy.TryGetReservation(reservation.ReservationId, out BudgetReservation? unchanged),
            $"{subject} reservation");
        BudgetReservation after = Assertions.NotNull(unchanged, $"{subject} reservation");
        Assertions.False(after.ExecutionStarted, $"{subject} did not start execution");
        Assertions.Equal(ReservationState.Active, after.State, $"{subject} kept the reservation active");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, $"{subject} kept the budget reserved");
    }
}
