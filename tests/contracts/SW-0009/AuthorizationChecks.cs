using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal static class AuthorizationChecks
{
    public static void Run()
    {
        PositiveAuthorization();
        ApprovalBinding();
        VerifierFailure();
        BindingMismatches();
        DenyByDefault();
        ExpiryAndRevocation();
        AuditMinimization();
        DuplicateRequestId();
    }

    private static void PositiveAuthorization()
    {
        PolicyContext context = Fixtures.CreateContext();
        AuthorizationResult result = context.Policy.Authorize(Fixtures.CreateRequest());

        Assertions.True(result.Allowed, "matching authorization");
        Assertions.Equal(PolicyErrorCode.None, result.ErrorCode, "matching authorization code");
        Assertions.NotNull(result.Ticket, "matching authorization ticket");
        Assertions.Equal(Fixtures.GrantId, result.GrantId, "selected grant");
        Assertions.Equal(PolicyAction.AuthorizationEvaluated, result.Audit.Action, "authorization audit action");
        Assertions.Equal(PolicyErrorCode.None, result.Audit.Outcome, "authorization audit outcome");

        AuthorizationResult child = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-child",
            scope: ResourceScope.Exact("workspace-1", "docs/readme.md")));
        Assertions.True(child.Allowed, "prefix grant covers an exact descendant");

        PolicyContext exactContext = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-exact",
                scope: ResourceScope.Exact("workspace-1", "docs/readme.md")));
        AuthorizationResult exact = exactContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-exact",
            scope: ResourceScope.Exact("workspace-1", "docs/readme.md"),
            grantId: "grant-exact"));
        Assertions.True(exact.Allowed, "exact grant covers the exact resource");

        AuthorizationResult exactSibling = exactContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-exact-sibling",
            scope: ResourceScope.Exact("workspace-1", "docs/other.md"),
            grantId: "grant-exact"));
        Assertions.False(exactSibling.Allowed, "exact grant does not cover a sibling resource");
        Assertions.Equal(PolicyErrorCode.ScopeMismatch, exactSibling.ErrorCode, "exact sibling scope");

        var verifier = new TestApprovalVerifier();
        verifier.Add(Fixtures.CreateApproval());
        PolicyContext approvalContext = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-approval",
                approvalMode: ApprovalMode.PerOperation),
            approvalVerifier: verifier);
        AuthorizationResult approved = approvalContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-approved",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-1",
            grantId: "grant-approval"));
        Assertions.True(approved.Allowed, "verified per-operation approval");

        AuthorizationResult missingApproval = approvalContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-missing-approval",
            approvalMode: ApprovalMode.PerOperation,
            grantId: "grant-approval"));
        Assertions.False(missingApproval.Allowed, "per-operation request without an approval reference");
        Assertions.Equal(PolicyErrorCode.ApprovalRequired, missingApproval.ErrorCode, "missing approval");

        AuthorizationResult randomReference = approvalContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-random-approval",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-random",
            grantId: "grant-approval"));
        Assertions.False(randomReference.Allowed, "random nonempty approval reference");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, randomReference.ErrorCode, "random approval denial");

        PolicyContext unverifiedContext = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-unverified",
                approvalMode: ApprovalMode.PerOperation));
        AuthorizationResult unverified = unverifiedContext.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-unverified",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-1",
            grantId: "grant-unverified"));
        Assertions.False(unverified.Allowed, "default policy denies an unverified approval");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, unverified.ErrorCode, "default approval denial");
    }

    private static void ApprovalBinding()
    {
        TestApproval approval = Fixtures.CreateApproval(
            reference: "approval-bind",
            requestId: "request-bind",
            grantId: "grant-bind");
        AuthorizationRequest request = Fixtures.CreateRequest(
            requestId: "request-bind",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-bind",
            grantId: "grant-bind");

        AssertApprovalAllowed(approval, request, "exact approval binding");

        AssertApprovalDenied(
            approval with { RequestId = "request-other" },
            request,
            "approval bound to a different request id");
        AssertApprovalDenied(
            approval with { GrantId = "grant-other" },
            request,
            "approval bound to a different grant id");
        AssertApprovalDenied(
            approval with { Owner = "user-2" },
            request,
            "approval bound to a different owner");
        AssertApprovalDenied(
            approval with { Agent = "agent-2" },
            request,
            "approval bound to a different agent");
        AssertApprovalDenied(
            approval with { Capability = "workspace.write" },
            request,
            "approval bound to a different capability");
        AssertApprovalDenied(
            approval with { Operation = "write" },
            request,
            "approval bound to a different operation");
        AssertApprovalDenied(
            approval with { Purpose = "other" },
            request,
            "approval bound to a different purpose");
        AssertApprovalDenied(
            approval with { Scope = ResourceScope.Prefix("workspace-2", "docs") },
            request,
            "approval bound to a different scope");
        AssertApprovalDenied(
            approval with { ApprovalMode = ApprovalMode.None },
            request,
            "approval bound to a different approval mode");
        AssertApprovalDenied(
            approval with { Category = BudgetCategory.AuthorizedTask },
            request,
            "approval bound to a different budget category");
        AssertApprovalDenied(
            approval with { PolicyVersion = 2 },
            request,
            "approval bound to a different policy version");
        AssertApprovalDenied(
            approval with { ExpiresAt = Fixtures.Start.AddMinutes(-1) },
            request,
            "expired approval");

        AssertApprovalDenied(
            approval,
            request with { RequestId = "request-changed" },
            "approval reference reused for a different request");
        AssertApprovalDenied(
            approval,
            request with { BudgetCategory = BudgetCategory.AuthorizedTask },
            "approval reference reused for a different budget category");
    }

    private static void VerifierFailure()
    {
        var verifier = new TestApprovalVerifier();
        verifier.Add(Fixtures.CreateApproval(
            reference: "approval-verifier-failure",
            requestId: "request-verifier-failure",
            grantId: "grant-verifier-failure"));
        PolicyContext context = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-verifier-failure",
                approvalMode: ApprovalMode.PerOperation),
            approvalVerifier: verifier);
        AuthorizationRequest request = Fixtures.CreateRequest(
            requestId: "request-verifier-failure",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-verifier-failure",
            grantId: "grant-verifier-failure");

        verifier.ThrowOnVerify = true;
        AuthorizationResult denied = context.Policy.Authorize(request);
        Assertions.False(denied.Allowed, "verifier exception authorization");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, denied.ErrorCode, "verifier exception authorization code");
        Assertions.True(denied.Ticket is null, "verifier exception issues no ticket");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "verifier exception holds no budget");
        Assertions.DoesNotContain("approval-verifier-failure", denied.Audit.ToString(), "verifier exception audit");

        verifier.ThrowOnVerify = false;
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(context.Policy, request);

        verifier.ThrowOnVerify = true;
        ReservationResult reservationDenied = context.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(40),
            "idem-verifier-exception-reserve");
        Assertions.False(reservationDenied.Succeeded, "verifier exception reservation");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, reservationDenied.ErrorCode, "verifier exception reservation code");
        Assertions.True(reservationDenied.Reservation is null, "verifier exception leaks no reservation");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "verifier exception reservation holds no budget");

        verifier.ThrowOnVerify = false;
        BudgetReservation reservation = Fixtures.Reserve(
            context.Policy,
            ticket,
            40,
            "idem-verifier-exception-begin");

        verifier.ThrowOnVerify = true;
        ExecutionPermitResult beginDenied = context.Policy.BeginExecution(reservation.ReservationId);
        Assertions.False(beginDenied.Succeeded, "verifier exception begin");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, beginDenied.ErrorCode, "verifier exception begin code");
        Assertions.True(beginDenied.Permit is null, "verifier exception issues no permit");
        Assertions.True(
            context.Policy.TryGetReservation(reservation.ReservationId, out BudgetReservation? released),
            "reservation after verifier exception begin");
        BudgetReservation afterBegin = Assertions.NotNull(released, "reservation after verifier exception begin");
        Assertions.False(afterBegin.ExecutionStarted, "verifier exception does not start execution");
        Assertions.Equal(ReservationState.Released, afterBegin.State, "verifier exception releases the failed begin");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "verifier exception begin restores budget");
    }

    private static void BindingMismatches()
    {
        PolicyContext context = Fixtures.CreateContext();

        AssertDenied(context.Policy, Fixtures.CreateRequest(owner: "user-2"), PolicyErrorCode.OwnerMismatch, "owner mismatch");
        AssertDenied(context.Policy, Fixtures.CreateRequest(agent: "agent-2"), PolicyErrorCode.AgentMismatch, "agent mismatch");
        AssertDenied(context.Policy, Fixtures.CreateRequest(capability: "workspace.write"), PolicyErrorCode.CapabilityMismatch, "capability mismatch");
        AssertDenied(context.Policy, Fixtures.CreateRequest(operation: "write"), PolicyErrorCode.OperationMismatch, "operation mismatch");
        AssertDenied(context.Policy, Fixtures.CreateRequest(purpose: "other"), PolicyErrorCode.PurposeMismatch, "purpose mismatch");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(scope: ResourceScope.Prefix("workspace-2", "docs")),
            PolicyErrorCode.ScopeMismatch,
            "scope id mismatch");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(scope: ResourceScope.Prefix("workspace-1", "docs-private")),
            PolicyErrorCode.ScopeMismatch,
            "prefix boundary mismatch");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(scope: ResourceScope.Global),
            PolicyErrorCode.ScopeMismatch,
            "global request against a resource grant");
        Assertions.False(
            ResourceScope.TryExact("workspace-1", "../private.txt", out _),
            "scope traversal rejection");
        Assertions.False(
            ResourceScope.TryPrefix("workspace-1", "/absolute", out _),
            "absolute scope path rejection");
        Assertions.False(
            ResourceScope.TryPrefix("workspace-1", "docs\\private", out _),
            "backslash scope path rejection");
        Assertions.False(
            ResourceScope.TryExact("workspace-1", "docs//private", out _),
            "empty scope segment rejection");
        Assertions.False(
            ResourceScope.TryExact("workspace-1", "docs/../private", out _),
            "parent scope segment rejection");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(approvalMode: ApprovalMode.PerOperation),
            PolicyErrorCode.ApprovalModeMismatch,
            "approval mode mismatch");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(policyVersion: 2),
            PolicyErrorCode.PolicyVersionStale,
            "stale request policy version");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(grantId: "missing-grant"),
            PolicyErrorCode.GrantNotFound,
            "unknown grant");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(approvalMode: (ApprovalMode)99),
            PolicyErrorCode.InvalidRequest,
            "unknown approval mode");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(budgetCategory: (BudgetCategory)99),
            PolicyErrorCode.InvalidRequest,
            "unknown budget category");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(requestId: "bad request"),
            PolicyErrorCode.InvalidRequest,
            "invalid request id");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(owner: string.Empty),
            PolicyErrorCode.InvalidRequest,
            "empty owner");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest() with { Scope = null! },
            PolicyErrorCode.InvalidRequest,
            "missing scope");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(approvalMode: ApprovalMode.PerOperation, approvalReference: "\n"),
            PolicyErrorCode.InvalidRequest,
            "control character in approval reference");
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(grantId: "bad grant"),
            PolicyErrorCode.InvalidRequest,
            "invalid grant id");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        AssertDenied(
            context.Policy,
            Fixtures.CreateRequest(requestId: "request-cancelled"),
            PolicyErrorCode.Cancelled,
            "cancelled authorization",
            cancellation.Token);

        var exactGrant = Fixtures.CreateGrant(
            grantId: "grant-exact",
            scope: ResourceScope.Exact("workspace-1", "docs/readme.md"));
        PolicyContext exactContext = Fixtures.CreateContext(grant: exactGrant);
        AssertDenied(
            exactContext.Policy,
            Fixtures.CreateRequest(
                requestId: "request-prefix-against-exact",
                scope: ResourceScope.Prefix("workspace-1", "docs"),
                grantId: "grant-exact"),
            PolicyErrorCode.ScopeMismatch,
            "prefix request against an exact grant");

        var otherGrant = Fixtures.CreateGrant(grantId: "grant-other", owner: "user-2");
        GrantRegistrationResult otherRegistration = context.Policy.RegisterGrant(otherGrant);
        Assertions.True(otherRegistration.Succeeded, "second grant registration");
        AuthorizationResult selected = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-search",
            grantId: null));
        Assertions.True(selected.Allowed, "search selects the matching grant among several");
        Assertions.Equal(Fixtures.GrantId, selected.GrantId, "search selected grant id");

        GrantRegistrationResult duplicate = context.Policy.RegisterGrant(Fixtures.CreateGrant());
        Assertions.False(duplicate.Succeeded, "duplicate grant rejection");
        Assertions.Equal(PolicyErrorCode.GrantAlreadyExists, duplicate.ErrorCode, "duplicate grant code");

        GrantRegistrationResult invalid = context.Policy.RegisterGrant(Fixtures.CreateGrant(grantId: "bad grant"));
        Assertions.False(invalid.Succeeded, "invalid grant rejection");
        Assertions.Equal(PolicyErrorCode.InvalidRequest, invalid.ErrorCode, "invalid grant code");
    }

    private static void DenyByDefault()
    {
        var clock = new ManualClock(Fixtures.Start);
        CapabilityBudgetPolicy empty = Fixtures.CreatePolicy(clock);
        AuthorizationResult missing = empty.Authorize(Fixtures.CreateRequest(
            requestId: "request-no-grant",
            grantId: null));
        Assertions.False(missing.Allowed, "deny by default without a grant");
        Assertions.Equal(PolicyErrorCode.GrantMissing, missing.ErrorCode, "deny by default code");
        Assertions.True(missing.Audit.Outcome == PolicyErrorCode.GrantMissing, "deny by default audit");

        PolicyContext revoked = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(grantId: "grant-revoked", revoked: true));
        AssertDenied(revoked.Policy, Fixtures.CreateRequest(
            requestId: "request-revoked",
            grantId: "grant-revoked"), PolicyErrorCode.GrantRevoked, "pre-revoked grant");

        PolicyContext expired = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-expired",
                expiresAt: Fixtures.Start.AddMinutes(-1)));
        AssertDenied(expired.Policy, Fixtures.CreateRequest(
            requestId: "request-expired-grant",
            grantId: "grant-expired"), PolicyErrorCode.GrantExpired, "pre-expired grant");

        PolicyContext stale = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(grantId: "grant-stale", policyVersion: 2));
        AssertDenied(stale.Policy, Fixtures.CreateRequest(
            requestId: "request-stale-grant",
            grantId: "grant-stale"), PolicyErrorCode.PolicyVersionStale, "stale grant policy version");

        PolicyContext scope = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-scope",
                scope: ResourceScope.ForScope("workspace-1")));
        Assertions.True(scope.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-whole-scope",
            scope: ResourceScope.Exact("workspace-1", "docs/readme.md"),
            grantId: "grant-scope")).Allowed, "whole-scope grant covers a child resource");

        AssertDenied(
            scope.Policy,
            Fixtures.CreateRequest(
                requestId: "request-other-scope",
                scope: ResourceScope.Exact("workspace-2", "docs/readme.md"),
                grantId: "grant-scope"),
            PolicyErrorCode.ScopeMismatch,
            "whole-scope grant does not cover another scope");
    }

    private static void ExpiryAndRevocation()
    {
        PolicyContext context = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-expiring",
                expiresAt: Fixtures.Start.AddMinutes(10)));

        AuthorizationResult beforeExpiry = context.Policy.Authorize(Fixtures.CreateRequest(
            requestId: "request-before-expiry",
            grantId: "grant-expiring"));
        Assertions.True(beforeExpiry.Allowed, "authorization before grant expiry");

        context.Clock.Advance(TimeSpan.FromMinutes(10));
        AssertDenied(context.Policy, Fixtures.CreateRequest(
            requestId: "request-at-expiry",
            grantId: "grant-expiring"), PolicyErrorCode.GrantExpired, "authorization at grant expiry");

        RevocationResult revocation = context.Policy.RevokeGrant("grant-expiring");
        Assertions.True(revocation.Succeeded, "explicit revocation");
        Assertions.Equal(PolicyErrorCode.None, revocation.ErrorCode, "revocation code");
        AssertDenied(context.Policy, Fixtures.CreateRequest(
            requestId: "request-after-revoke",
            grantId: "grant-expiring"), PolicyErrorCode.GrantRevoked, "authorization after revocation");

        RevocationResult duplicate = context.Policy.RevokeGrant("grant-expiring");
        Assertions.True(duplicate.Succeeded, "duplicate revocation is idempotent");
        Assertions.Equal(0, duplicate.ReleasedReservations, "duplicate revocation releases nothing");

        RevocationResult unknown = context.Policy.RevokeGrant("grant-unknown");
        Assertions.False(unknown.Succeeded, "unknown revocation");
        Assertions.Equal(PolicyErrorCode.GrantNotFound, unknown.ErrorCode, "unknown revocation code");

        PolicyContext ticketContext = Fixtures.CreateContext(
            authorizationLifetime: TimeSpan.FromSeconds(30));
        AuthorizationTicket ticket = Fixtures.AuthorizeTicket(ticketContext.Policy, Fixtures.CreateRequest());
        ticketContext.Clock.Advance(TimeSpan.FromSeconds(31));
        ReservationResult expiredTicket = ticketContext.Policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(10),
            "idem-expired-ticket");
        Assertions.False(expiredTicket.Succeeded, "expired authorization ticket");
        Assertions.Equal(PolicyErrorCode.AuthorizationExpired, expiredTicket.ErrorCode, "expired ticket code");
        Assertions.Equal(0L, Fixtures.Snapshot(ticketContext.Policy).ReservedUnits, "expired ticket reserves nothing");

        var maxClock = new ManualClock(DateTimeOffset.MaxValue.AddMinutes(-1));
        CapabilityBudgetPolicy maxPolicy = Fixtures.CreatePolicy(
            maxClock,
            limit: 100,
            authorizationLifetime: TimeSpan.FromMinutes(2));
        Assertions.True(
            maxPolicy.RegisterGrant(Fixtures.CreateGrant(
                grantId: "grant-time-overflow",
                expiresAt: DateTimeOffset.MaxValue)).Succeeded,
            "time-overflow grant registration");
        AuthorizationResult timeOverflow = maxPolicy.Authorize(Fixtures.CreateRequest(
            requestId: "request-time-overflow",
            grantId: "grant-time-overflow"));
        Assertions.False(timeOverflow.Allowed, "authorization at the maximum time boundary");
        Assertions.Equal(PolicyErrorCode.TimeOverflow, timeOverflow.ErrorCode, "time overflow code");
        Assertions.True(timeOverflow.Ticket is null, "time overflow issues no ticket");
    }

    private static void AuditMinimization()
    {
        var verifier = new TestApprovalVerifier();
        verifier.Add(Fixtures.CreateApproval(
            reference: "secret-approval-sentinel",
            requestId: "request-audit",
            grantId: "grant-audit",
            purpose: "secret-purpose-sentinel",
            scope: ResourceScope.Exact("workspace-1", "private/secret-body/note.md")));
        PolicyContext context = Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: "grant-audit",
                purpose: "secret-purpose-sentinel",
                scope: ResourceScope.Prefix("workspace-1", "private/secret-body"),
                approvalMode: ApprovalMode.PerOperation),
            approvalVerifier: verifier);

        AuthorizationRequest request = Fixtures.CreateRequest(
            requestId: "request-audit",
            purpose: "secret-purpose-sentinel",
            scope: ResourceScope.Exact("workspace-1", "private/secret-body/note.md"),
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "secret-approval-sentinel",
            grantId: "grant-audit");
        AuthorizationResult result = context.Policy.Authorize(request);
        Assertions.True(result.Allowed, "audited authorization");

        string auditText = result.Audit.ToString();
        Assertions.DoesNotContain("secret-purpose-sentinel", auditText, "audit purpose");
        Assertions.DoesNotContain("secret-approval-sentinel", auditText, "audit approval reference");
        Assertions.DoesNotContain("secret-body", auditText, "audit resource path");
        Assertions.Equal(Fixtures.Owner, result.Audit.OwnerUserId, "audit owner");
        Assertions.Equal(Fixtures.Agent, result.Audit.AgentId, "audit agent");
        Assertions.Equal(Fixtures.Capability, result.Audit.Capability, "audit capability");
        Assertions.Equal(Fixtures.Operation, result.Audit.Operation, "audit operation");
        Assertions.Equal("grant-audit", result.Audit.GrantId, "audit grant");
        Assertions.True(result.Audit.AmountUnits >= 0, "audit amount is nonnegative");

        AuthorizationResult denied = context.Policy.Authorize(request with
        {
            RequestId = "request-audit-denied",
            Purpose = "other-secret-purpose",
        });
        Assertions.False(denied.Allowed, "audited denial");
        string deniedText = denied.Audit.ToString();
        Assertions.DoesNotContain("other-secret-purpose", deniedText, "denied audit purpose");
        Assertions.DoesNotContain("secret-approval-sentinel", deniedText, "denied audit approval reference");
        Assertions.DoesNotContain("secret-body", deniedText, "denied audit resource path");
    }

    private static void DuplicateRequestId()
    {
        PolicyContext context = Fixtures.CreateContext(limit: 500);
        AuthorizationRequest request = Fixtures.CreateRequest(requestId: "request-once");

        AuthorizationResult first = context.Policy.Authorize(request);
        Assertions.True(first.Allowed, "first request authorization");
        Assertions.NotNull(first.Ticket, "first request ticket");

        AuthorizationResult replay = context.Policy.Authorize(request);
        Assertions.True(replay.Allowed, "identical request replay");
        Assertions.NotNull(replay.Ticket, "identical request replay ticket");
        Assertions.Equal(first.Ticket!.TicketId, replay.Ticket!.TicketId, "identical request returns the same ticket");
        Assertions.Equal(0L, Fixtures.Snapshot(context.Policy).ReservedUnits, "duplicate authorization reserves nothing");

        AuthorizationResult changed = context.Policy.Authorize(request with
        {
            Scope = ResourceScope.Exact("workspace-1", "docs/readme.md"),
        });
        Assertions.False(changed.Allowed, "changed request under the same request id");
        Assertions.Equal(PolicyErrorCode.IdentifierConflict, changed.ErrorCode, "changed request request-id conflict");
        Assertions.True(changed.Ticket is null, "changed request issues no ticket");

        AuthorizationResult next = context.Policy.Authorize(Fixtures.CreateRequest(requestId: "request-next"));
        Assertions.True(next.Allowed, "new request after a duplicate");
        Assertions.Equal("auth-2", next.Ticket!.TicketId, "duplicate authorization consumed no ticket identifier");

        BudgetReservation reservation = Fixtures.Reserve(context.Policy, first.Ticket, 40, "idem-request-once");
        AuthorizationResult consumed = context.Policy.Authorize(request);
        Assertions.False(consumed.Allowed, "request replay after reservation");
        Assertions.Equal(PolicyErrorCode.AuthorizationConsumed, consumed.ErrorCode, "consumed request replay code");
        Assertions.True(consumed.Ticket is null, "consumed request replay issues no ticket");
        Assertions.Equal(40L, Fixtures.Snapshot(context.Policy).ReservedUnits, "consumed request replay reserves nothing");

        PolicyContext expiryContext = Fixtures.CreateContext(
            limit: 500,
            authorizationLifetime: TimeSpan.FromSeconds(30));
        AuthorizationRequest expiryRequest = Fixtures.CreateRequest(requestId: "request-once-expiring");
        Assertions.True(expiryContext.Policy.Authorize(expiryRequest).Allowed, "request before ticket expiry");
        expiryContext.Clock.Advance(TimeSpan.FromSeconds(31));
        AuthorizationResult expired = expiryContext.Policy.Authorize(expiryRequest);
        Assertions.False(expired.Allowed, "request replay after ticket expiry");
        Assertions.Equal(PolicyErrorCode.AuthorizationExpired, expired.ErrorCode, "expired ticket replay code");
        Assertions.True(expired.Ticket is null, "expired ticket replay issues no ticket");

        Assertions.True(
            expiryContext.Policy.Authorize(Fixtures.CreateRequest(requestId: "request-expiry-cleanup")).Allowed,
            "new request after ticket expiry");
        AuthorizationResult expiredAfterCleanup = expiryContext.Policy.Authorize(expiryRequest);
        Assertions.Equal(
            PolicyErrorCode.AuthorizationExpired,
            expiredAfterCleanup.ErrorCode,
            "expired ticket replay after cleanup");

        var verifier = new TestApprovalVerifier();
        verifier.Add(Fixtures.CreateApproval(
            reference: "approval-request-once",
            requestId: "request-approval-once",
            grantId: "grant-approval-once"));
        PolicyContext approvalContext = Fixtures.CreateContext(
            limit: 500,
            grant: Fixtures.CreateGrant(
                grantId: "grant-approval-once",
                approvalMode: ApprovalMode.PerOperation),
            approvalVerifier: verifier);
        AuthorizationRequest approvalRequest = Fixtures.CreateRequest(
            requestId: "request-approval-once",
            approvalMode: ApprovalMode.PerOperation,
            approvalReference: "approval-request-once",
            grantId: "grant-approval-once");
        Assertions.True(
            approvalContext.Policy.Authorize(approvalRequest).Allowed,
            "approval ticket before replay");

        verifier.ThrowOnVerify = true;
        AuthorizationResult approvalReplay = approvalContext.Policy.Authorize(approvalRequest);
        Assertions.False(approvalReplay.Allowed, "approval is re-verified on replay");
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, approvalReplay.ErrorCode, "approval replay denial");
        Assertions.True(approvalReplay.Ticket is null, "approval replay issues no ticket");
        Assertions.Equal(0L, Fixtures.Snapshot(approvalContext.Policy).ReservedUnits, "approval replay reserves nothing");
    }

    private static void AssertApprovalAllowed(
        TestApproval approval,
        AuthorizationRequest request,
        string subject)
    {
        var verifier = new TestApprovalVerifier();
        verifier.Add(approval);
        PolicyContext context = CreateApprovalContext(approval, request, verifier);
        AuthorizationResult result = context.Policy.Authorize(request);
        Assertions.True(result.Allowed, subject);
        Assertions.Equal(PolicyErrorCode.None, result.ErrorCode, $"{subject} code");
        Assertions.NotNull(result.Ticket, $"{subject} ticket");
    }

    private static void AssertApprovalDenied(
        TestApproval approval,
        AuthorizationRequest request,
        string subject)
    {
        var verifier = new TestApprovalVerifier();
        verifier.Add(approval);
        PolicyContext context = CreateApprovalContext(approval, request, verifier);
        AuthorizationResult result = context.Policy.Authorize(request);
        Assertions.False(result.Allowed, subject);
        Assertions.Equal(PolicyErrorCode.ApprovalNotVerified, result.ErrorCode, $"{subject} code");
        Assertions.True(result.Ticket is null, $"{subject} ticket");
    }

    private static PolicyContext CreateApprovalContext(
        TestApproval approval,
        AuthorizationRequest request,
        IPolicyApprovalVerifier verifier) =>
        Fixtures.CreateContext(
            grant: Fixtures.CreateGrant(
                grantId: request.GrantId ?? approval.GrantId,
                owner: request.OwnerUserId,
                agent: request.AgentId,
                capability: request.Capability,
                operation: request.Operation,
                purpose: request.Purpose,
                scope: request.Scope,
                approvalMode: request.ApprovalMode,
                policyVersion: request.PolicyVersion),
            approvalVerifier: verifier);

    private static void AssertDenied(
        CapabilityBudgetPolicy policy,
        AuthorizationRequest request,
        PolicyErrorCode expected,
        string subject,
        CancellationToken cancellationToken = default)
    {
        AuthorizationResult result = policy.Authorize(request, cancellationToken);
        Assertions.False(result.Allowed, subject);
        Assertions.Equal(expected, result.ErrorCode, subject);
        Assertions.True(result.Ticket is null, $"{subject} ticket");
        Assertions.Equal(expected, result.Audit.Outcome, $"{subject} audit");
    }
}
