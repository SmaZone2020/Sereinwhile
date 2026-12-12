namespace Sereinwhile.Policy;

/// <summary>
/// Hard capability authorization and budget policy for one bounded runtime slice.
///
/// Invariants:
/// - Deny by default. A grant must match owner, agent, capability, resource scope,
///   operation, purpose, approval mode, expiry and policy version.
/// - Every mutation is serialized by one private gate. New reservations and the
///   one-time begin-execution step therefore linearize against revocation.
/// - Once <see cref="BeginExecution"/> returns a permit, the external operation is
///   in flight. Revocation cannot recall it or release its reservation.
/// - State is in-memory only. This type makes no durability claim; a future
///   persistence adapter must preserve the same single-transaction boundary.
/// - No external operation, model call, network request or file access is made.
/// </summary>
/// <remarks>
/// The public policy is intentionally kept in one file so every mutation path and
/// the single linearization gate can be reviewed together. Budget state is in
/// <see cref="BudgetBook"/> but is only called while the policy gate is held.
/// </remarks>
public sealed class CapabilityBudgetPolicy
{
    private static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(365);

    private readonly object _gate = new();
    private readonly int _policyVersion;
    private readonly IPolicyClock _clock;
    private readonly IPolicyIdGenerator _idGenerator;
    private readonly IPolicyApprovalVerifier? _approvalVerifier;
    private readonly TimeSpan _authorizationLifetime;
    private readonly TimeSpan _reservationLifetime;
    private readonly Dictionary<string, CapabilityGrant> _grants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AuthorizationEntry> _tickets = new(StringComparer.Ordinal);
    private readonly Dictionary<AuthorizedRequestKey, AuthorizedRequest> _authorizedRequests = new();
    private readonly HashSet<string> _issuedTicketIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _issuedPermitIds = new(StringComparer.Ordinal);
    private readonly BudgetBook _budget = new();

    public CapabilityBudgetPolicy(
        int policyVersion,
        IEnumerable<BudgetAllocation> budgetAllocations,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator,
        TimeSpan? authorizationLifetime = null,
        TimeSpan? reservationLifetime = null,
        IPolicyApprovalVerifier? approvalVerifier = null,
        IReadOnlyList<BudgetLedgerState>? restoredLedger = null)
    {
        if (policyVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(policyVersion), "A positive policy version is required.");
        }

        ArgumentNullException.ThrowIfNull(budgetAllocations);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        _policyVersion = policyVersion;
        _clock = clock;
        _idGenerator = idGenerator;
        _approvalVerifier = approvalVerifier;
        _authorizationLifetime = ValidateLifetime(
            authorizationLifetime ?? TimeSpan.FromSeconds(30),
            nameof(authorizationLifetime));
        _reservationLifetime = ValidateLifetime(
            reservationLifetime ?? TimeSpan.FromMinutes(5),
            nameof(reservationLifetime));

        foreach (BudgetAllocation allocation in budgetAllocations)
        {
            if (!IsValidAllocation(allocation))
            {
                throw new ArgumentException("A budget allocation contains an invalid identifier or category.", nameof(budgetAllocations));
            }

            var key = new BudgetPartitionKey(
                allocation.OwnerUserId,
                allocation.AgentId,
                allocation.Category);
            if (!_budget.TryAddPartition(key, allocation.Limit.Units))
            {
                throw new ArgumentException("Budget allocations must not repeat an owner/agent/category partition.", nameof(budgetAllocations));
            }
        }

        RestoreLedger(restoredLedger);
    }

    public int PolicyVersion => _policyVersion;

    public GrantRegistrationResult RegisterGrant(
        CapabilityGrant grant,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return new GrantRegistrationResult(
                    false,
                    PolicyErrorCode.Cancelled,
                    null,
                    Audit(auditId, PolicyAction.GrantRegistered, PolicyErrorCode.Cancelled, now));
            }

            if (!IsValidGrant(grant))
            {
                return new GrantRegistrationResult(
                    false,
                    PolicyErrorCode.InvalidRequest,
                    null,
                    Audit(auditId, PolicyAction.GrantRegistered, PolicyErrorCode.InvalidRequest, now));
            }

            if (_grants.ContainsKey(grant.GrantId))
            {
                return new GrantRegistrationResult(
                    false,
                    PolicyErrorCode.GrantAlreadyExists,
                    grant.GrantId,
                    Audit(
                        auditId,
                        PolicyAction.GrantRegistered,
                        PolicyErrorCode.GrantAlreadyExists,
                        now,
                        ownerUserId: grant.OwnerUserId,
                        agentId: grant.AgentId,
                        capability: grant.Capability,
                        operation: grant.Operation,
                        grantId: grant.GrantId));
            }

            _grants.Add(grant.GrantId, grant);
            return new GrantRegistrationResult(
                true,
                PolicyErrorCode.None,
                grant.GrantId,
                Audit(
                    auditId,
                    PolicyAction.GrantRegistered,
                    PolicyErrorCode.None,
                    now,
                    ownerUserId: grant.OwnerUserId,
                    agentId: grant.AgentId,
                    capability: grant.Capability,
                    operation: grant.Operation,
                    grantId: grant.GrantId));
        }
    }

    public RevocationResult RevokeGrant(
        string grantId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return new RevocationResult(
                    false,
                    PolicyErrorCode.Cancelled,
                    0,
                    0,
                    0,
                    Audit(auditId, PolicyAction.GrantRevoked, PolicyErrorCode.Cancelled, now, grantId: grantId));
            }

            if (!PolicyText.IsIdentifier(grantId))
            {
                return new RevocationResult(
                    false,
                    PolicyErrorCode.InvalidRequest,
                    0,
                    0,
                    0,
                    Audit(auditId, PolicyAction.GrantRevoked, PolicyErrorCode.InvalidRequest, now));
            }

            if (!_grants.TryGetValue(grantId, out CapabilityGrant? grant) || grant is null)
            {
                return new RevocationResult(
                    false,
                    PolicyErrorCode.GrantNotFound,
                    0,
                    0,
                    0,
                    Audit(auditId, PolicyAction.GrantRevoked, PolicyErrorCode.GrantNotFound, now, grantId: grantId));
            }

            if (grant.Revoked)
            {
                RevokeReleaseOutcome repeated = _budget.ReleaseActiveForGrant(grantId);
                return new RevocationResult(
                    true,
                    PolicyErrorCode.None,
                    repeated.ReleasedReservations,
                    repeated.InFlightReservations,
                    repeated.ReleasedUnits,
                    Audit(
                        auditId,
                        PolicyAction.GrantRevoked,
                        PolicyErrorCode.None,
                        now,
                        ownerUserId: grant.OwnerUserId,
                        agentId: grant.AgentId,
                        capability: grant.Capability,
                        operation: grant.Operation,
                        grantId: grant.GrantId,
                        amountUnits: repeated.ReleasedUnits));
            }

            _grants[grantId] = grant with { Revoked = true };
            RevokeReleaseOutcome release = _budget.ReleaseActiveForGrant(grantId);
            return new RevocationResult(
                true,
                PolicyErrorCode.None,
                release.ReleasedReservations,
                release.InFlightReservations,
                release.ReleasedUnits,
                Audit(
                    auditId,
                    PolicyAction.GrantRevoked,
                    PolicyErrorCode.None,
                    now,
                    ownerUserId: grant.OwnerUserId,
                    agentId: grant.AgentId,
                    capability: grant.Capability,
                    operation: grant.Operation,
                    grantId: grant.GrantId,
                    amountUnits: release.ReleasedUnits));
        }
    }

    public AuthorizationResult Authorize(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return AuthorizationFailure(PolicyErrorCode.Cancelled, null, request, now, auditId);
            }

            if (!IsValidRequest(request))
            {
                return AuthorizationFailure(PolicyErrorCode.InvalidRequest, null, request, now, auditId);
            }

            if (request.PolicyVersion != _policyVersion)
            {
                return AuthorizationFailure(PolicyErrorCode.PolicyVersionStale, null, request, now, auditId);
            }

            // A request identifier addresses at most one issued ticket. An
            // identical retry returns that ticket; a changed request is a
            // conflict. Because the bound grant is re-evaluated here, a
            // revoked, expired or unapproved grant can never be replayed.
            var requestKey = new AuthorizedRequestKey(
                request.OwnerUserId,
                request.AgentId,
                request.RequestId);
            AuthorizationResult? replay = ReplayAuthorizedRequest(requestKey, request, now, auditId);
            if (replay is not null)
            {
                return replay;
            }

            (CapabilityGrant? grant, PolicyErrorCode error) = SelectGrant(request, now);
            if (grant is null || error != PolicyErrorCode.None)
            {
                return AuthorizationFailure(error, grant?.GrantId, request, now, auditId);
            }

            if (!TryAddTime(now, _authorizationLifetime, out DateTimeOffset expiresAt))
            {
                return AuthorizationFailure(PolicyErrorCode.TimeOverflow, grant.GrantId, request, now, auditId);
            }

            // Resolve the fallible ticket identifier before ticket cleanup or
            // insertion so a generator failure cannot mutate ticket state.
            string ticketId = _idGenerator.NextId("auth");
            if (!PolicyText.IsIdentifier(ticketId))
            {
                return AuthorizationFailure(
                    PolicyErrorCode.InvalidRequest,
                    grant.GrantId,
                    request,
                    now,
                    auditId);
            }

            // Ticket identifiers stay reserved for the policy lifetime. An
            // evicted ticket must never free its identifier for a different
            // request, because the request binding still references it.
            if (_issuedTicketIds.Contains(ticketId))
            {
                return AuthorizationFailure(
                    PolicyErrorCode.IdentifierConflict,
                    grant.GrantId,
                    request,
                    now,
                    auditId);
            }

            CleanupExpiredTickets(now);
            var ticket = new AuthorizationTicket(ticketId, grant.GrantId, request, now, expiresAt);
            _tickets.Add(ticketId, new AuthorizationEntry(ticket));
            _issuedTicketIds.Add(ticketId);
            _authorizedRequests.Add(requestKey, new AuthorizedRequest(request, ticketId, grant.GrantId));
            return new AuthorizationResult(
                true,
                PolicyErrorCode.None,
                ticket,
                grant.GrantId,
                Audit(
                    auditId,
                    PolicyAction.AuthorizationEvaluated,
                    PolicyErrorCode.None,
                    now,
                    ownerUserId: request.OwnerUserId,
                    agentId: request.AgentId,
                    capability: request.Capability,
                    operation: request.Operation,
                    requestId: request.RequestId,
                    grantId: grant.GrantId));
        }
    }

    /// <summary>
    /// Evaluates grant eligibility without issuing a ticket or touching budget
    /// state. It reuses the same deny-by-default grant checks as
    /// <see cref="Authorize"/> but generates no identifiers and mutates no ticket,
    /// reservation or execution state.
    ///
    /// A true result is not permission to start provider work. It only reports
    /// that the persisted grant and approval would currently allow the request.
    /// An execution path must keep one policy session and call
    /// <see cref="Authorize"/>, <see cref="Reserve"/> and
    /// <see cref="BeginExecution"/> before performing external work.
    /// </summary>
    public PolicyEligibility EvaluateEligibility(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return new PolicyEligibility(false, PolicyErrorCode.Cancelled, null);
            }

            if (!IsValidRequest(request))
            {
                return new PolicyEligibility(false, PolicyErrorCode.InvalidRequest, null);
            }

            if (request.PolicyVersion != _policyVersion)
            {
                return new PolicyEligibility(false, PolicyErrorCode.PolicyVersionStale, null);
            }

            (CapabilityGrant? grant, PolicyErrorCode error) = SelectGrant(request, now);
            return grant is null || error != PolicyErrorCode.None
                ? new PolicyEligibility(false, error, grant?.GrantId)
                : new PolicyEligibility(true, PolicyErrorCode.None, grant.GrantId);
        }
    }

    public ReservationResult Reserve(
        AuthorizationTicket ticket,
        BudgetAmount amount,
        string idempotencyKey,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return ReservationFailure(
                    PolicyErrorCode.Cancelled,
                    ticket?.Request,
                    null,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (ticket is null
                || !PolicyText.IsIdentifier(ticket.TicketId)
                || !PolicyText.IsIdentifier(ticket.GrantId)
                || !IsValidRequest(ticket.Request))
            {
                return ReservationFailure(
                    PolicyErrorCode.InvalidRequest,
                    ticket?.Request,
                    null,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (!PolicyText.IsIdentifier(idempotencyKey))
            {
                return ReservationFailure(
                    PolicyErrorCode.IdempotencyKeyRequired,
                    ticket.Request,
                    ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (amount.Units <= 0)
            {
                return ReservationFailure(
                    PolicyErrorCode.AmountMustBePositive,
                    ticket.Request,
                    ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            TimeSpan effectiveLifetime = lifetime ?? _reservationLifetime;
            if (!IsValidLifetime(effectiveLifetime))
            {
                return ReservationFailure(
                    PolicyErrorCode.InvalidRequest,
                    ticket.Request,
                    ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            var partitionKey = new BudgetPartitionKey(
                ticket.Request.OwnerUserId,
                ticket.Request.AgentId,
                ticket.Request.BudgetCategory);

            // The ticket is the authorization credential. Resolve and verify it
            // before any idempotency lookup so a forged or unissued ticket can
            // neither probe nor read an existing reservation.
            if (!_tickets.TryGetValue(ticket.TicketId, out AuthorizationEntry? entry) || entry is null)
            {
                return ReservationFailure(
                    ticket.ExpiresAt <= now
                        ? PolicyErrorCode.AuthorizationExpired
                        : PolicyErrorCode.AuthorizationNotFound,
                    ticket.Request,
                    ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (!Equals(entry.Ticket.Request, ticket.Request)
                || !string.Equals(entry.Ticket.GrantId, ticket.GrantId, StringComparison.Ordinal)
                || entry.Ticket.IssuedAt != ticket.IssuedAt
                || entry.Ticket.ExpiresAt != ticket.ExpiresAt)
            {
                return ReservationFailure(
                    PolicyErrorCode.InvalidRequest,
                    ticket.Request,
                    entry.Ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            // A consumed ticket may only replay its own recorded reservation.
            // The record state decides whether the replay succeeds, is expired
            // or is no longer active; a different key is not a new reservation.
            if (entry.ConsumedReservationId is not null)
            {
                ReserveOutcome replay = _budget.FindIdempotent(
                    partitionKey,
                    idempotencyKey,
                    ticket.TicketId,
                    amount.Units,
                    now) ?? new ReserveOutcome(PolicyErrorCode.AuthorizationConsumed, null, WasIdempotent: false);

                if (replay.ErrorCode != PolicyErrorCode.None)
                {
                    return ReservationFailure(
                        replay.ErrorCode,
                        entry.Ticket.Request,
                        entry.Ticket.GrantId,
                        null,
                        amount.Units,
                        now,
                        auditId);
                }

                return BuildReservationResult(replay, entry.Ticket.Request, amount.Units, now, auditId);
            }

            if (entry.Ticket.ExpiresAt <= now)
            {
                _tickets.Remove(ticket.TicketId);
                return ReservationFailure(
                    PolicyErrorCode.AuthorizationExpired,
                    ticket.Request,
                    entry.Ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (!_grants.TryGetValue(entry.Ticket.GrantId, out CapabilityGrant? grant) || grant is null)
            {
                return ReservationFailure(
                    PolicyErrorCode.GrantNotFound,
                    ticket.Request,
                    entry.Ticket.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            List<PolicyErrorCode> errors = EvaluateGrant(grant, entry.Ticket.Request, now);
            if (errors.Count > 0)
            {
                return ReservationFailure(
                    errors[0],
                    ticket.Request,
                    grant.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (!_budget.TryGetPartition(partitionKey, out PartitionState? partition) || partition is null)
            {
                return ReservationFailure(
                    PolicyErrorCode.BudgetPartitionNotFound,
                    ticket.Request,
                    grant.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (!TryAddTime(now, effectiveLifetime, out DateTimeOffset expiresAt))
            {
                return ReservationFailure(
                    PolicyErrorCode.TimeOverflow,
                    ticket.Request,
                    grant.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            string reservationId = _idGenerator.NextId("res");
            if (!PolicyText.IsIdentifier(reservationId))
            {
                return ReservationFailure(
                    PolicyErrorCode.InvalidRequest,
                    ticket.Request,
                    grant.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            if (_budget.TryGetRecord(reservationId, out _))
            {
                return ReservationFailure(
                    PolicyErrorCode.IdentifierConflict,
                    ticket.Request,
                    grant.GrantId,
                    null,
                    amount.Units,
                    now,
                    auditId);
            }

            ReserveOutcome outcome = _budget.Reserve(
                partition,
                reservationId,
                ticket.TicketId,
                grant.GrantId,
                entry.Ticket.Request,
                amount.Units,
                expiresAt,
                idempotencyKey,
                now);
            if (outcome.ErrorCode == PolicyErrorCode.None && outcome.Record is not null)
            {
                entry.ConsumedReservationId = outcome.Record.ReservationId;
            }

            return BuildReservationResult(outcome, entry.Ticket.Request, amount.Units, now, auditId);
        }
    }

    /// <summary>
    /// Performs the one-time authorization-to-begin-execution step. A denial or
    /// cancellation before this point releases the reservation. After success the
    /// reservation is in flight and cannot be recalled by revocation.
    /// </summary>
    public ExecutionPermitResult BeginExecution(
        string reservationId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (!PolicyText.IsIdentifier(reservationId))
            {
                return ExecutionFailure(PolicyErrorCode.InvalidRequest, null, now, auditId);
            }

            if (!_budget.TryGetRecord(reservationId, out BudgetRecord? record) || record is null)
            {
                return ExecutionFailure(PolicyErrorCode.ReservationNotFound, null, now, auditId);
            }

            if (record.State == ReservationState.Settled || record.State == ReservationState.Released)
            {
                return ExecutionFailure(PolicyErrorCode.ReservationNotActive, record, now, auditId);
            }

            if (record.State == ReservationState.Expired)
            {
                return ExecutionFailure(PolicyErrorCode.ReservationExpired, record, now, auditId);
            }

            if (record.ExecutionStarted)
            {
                return ExecutionFailure(PolicyErrorCode.AlreadyStarted, record, now, auditId);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                _budget.ReleaseBeforeExecution(record);
                return ExecutionFailure(PolicyErrorCode.Cancelled, record, now, auditId);
            }

            if (record.ExpiresAt <= now)
            {
                _budget.ReleaseBeforeExecution(record);
                return ExecutionFailure(PolicyErrorCode.ReservationExpired, record, now, auditId);
            }

            if (!_grants.TryGetValue(record.GrantId, out CapabilityGrant? grant) || grant is null)
            {
                _budget.ReleaseBeforeExecution(record);
                return ExecutionFailure(PolicyErrorCode.GrantNotFound, record, now, auditId);
            }

            List<PolicyErrorCode> errors = EvaluateGrant(grant, record.Request, now);
            if (errors.Count > 0)
            {
                _budget.ReleaseBeforeExecution(record);
                return ExecutionFailure(errors[0], record, now, auditId);
            }

            string permitId = _idGenerator.NextId("permit");
            if (!PolicyText.IsIdentifier(permitId))
            {
                return ExecutionFailure(PolicyErrorCode.InvalidRequest, record, now, auditId);
            }

            if (_issuedPermitIds.Contains(permitId))
            {
                return ExecutionFailure(PolicyErrorCode.IdentifierConflict, record, now, auditId);
            }

            _budget.MarkExecutionStarted(record, now, permitId);
            _issuedPermitIds.Add(permitId);
            var permit = new ExecutionPermit(permitId, record.ReservationId, record.GrantId, now);
            return new ExecutionPermitResult(
                true,
                PolicyErrorCode.None,
                permit,
                record.ToSnapshot(),
                Audit(
                    auditId,
                    PolicyAction.ExecutionStarted,
                    PolicyErrorCode.None,
                    now,
                    ownerUserId: record.Request.OwnerUserId,
                    agentId: record.Request.AgentId,
                    capability: record.Request.Capability,
                    operation: record.Request.Operation,
                    requestId: record.Request.RequestId,
                    grantId: record.GrantId,
                    reservationId: record.ReservationId,
                    amountUnits: record.ReservedUnits));
        }
    }

    public SettlementResult Settle(
        string reservationId,
        BudgetAmount actualCost,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                _budget.TryGetRecord(reservationId, out BudgetRecord? canceled);
                return SettlementFailure(PolicyErrorCode.Cancelled, canceled, actualCost.Units, now, auditId);
            }

            if (!PolicyText.IsIdentifier(reservationId))
            {
                return SettlementFailure(PolicyErrorCode.InvalidRequest, null, actualCost.Units, now, auditId);
            }

            SettleOutcome outcome = _budget.Settle(reservationId, actualCost.Units, now);
            return new SettlementResult(
                outcome.ErrorCode == PolicyErrorCode.None,
                outcome.ErrorCode,
                outcome.Settlement,
                Audit(
                    auditId,
                    PolicyAction.BudgetSettled,
                    outcome.ErrorCode,
                    now,
                    ownerUserId: outcome.Record?.Request.OwnerUserId,
                    agentId: outcome.Record?.Request.AgentId,
                    capability: outcome.Record?.Request.Capability,
                    operation: outcome.Record?.Request.Operation,
                    requestId: outcome.Record?.Request.RequestId,
                    grantId: outcome.Record?.GrantId,
                    reservationId: reservationId,
                    amountUnits: actualCost.Units));
        }
    }

    public ReleaseResult Release(
        string reservationId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                _budget.TryGetRecord(reservationId, out BudgetRecord? canceled);
                return ReleaseFailure(PolicyErrorCode.Cancelled, canceled, now, auditId);
            }

            if (!PolicyText.IsIdentifier(reservationId))
            {
                return ReleaseFailure(PolicyErrorCode.InvalidRequest, null, now, auditId);
            }

            ReleaseOutcome outcome = _budget.Release(reservationId, now);
            return new ReleaseResult(
                outcome.ErrorCode == PolicyErrorCode.None,
                outcome.ErrorCode,
                outcome.Record?.ToSnapshot(),
                outcome.WasIdempotent,
                outcome.ReleasedUnits,
                Audit(
                    auditId,
                    PolicyAction.BudgetReleased,
                    outcome.ErrorCode,
                    now,
                    ownerUserId: outcome.Record?.Request.OwnerUserId,
                    agentId: outcome.Record?.Request.AgentId,
                    capability: outcome.Record?.Request.Capability,
                    operation: outcome.Record?.Request.Operation,
                    requestId: outcome.Record?.Request.RequestId,
                    grantId: outcome.Record?.GrantId,
                    reservationId: reservationId,
                    amountUnits: outcome.ReleasedUnits));
        }
    }

    /// <summary>
    /// Reclaims expired reservations that never began execution. Expired in-flight
    /// reservations stay held for settlement and are reported separately.
    /// </summary>
    public ExpirationRecoveryResult RecoverExpiredReservations(
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return new ExpirationRecoveryResult(
                    0,
                    0,
                    0,
                    Audit(auditId, PolicyAction.BudgetExpired, PolicyErrorCode.Cancelled, now));
            }

            RecoverOutcome outcome = _budget.RecoverExpired(now);
            return new ExpirationRecoveryResult(
                outcome.RecoveredReservations,
                outcome.RetainedInFlightReservations,
                outcome.ReleasedUnits,
                Audit(
                    auditId,
                    PolicyAction.BudgetExpired,
                    PolicyErrorCode.None,
                    now,
                    amountUnits: outcome.ReleasedUnits));
        }
    }

    public BudgetConfigurationResult ConfigureBudget(
        string ownerUserId,
        string agentId,
        BudgetCategory category,
        BudgetAmount limit,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string auditId = NextAuditId();
            DateTimeOffset now = _clock.UtcNow;
            if (cancellationToken.IsCancellationRequested)
            {
                return new BudgetConfigurationResult(
                    false,
                    PolicyErrorCode.Cancelled,
                    null,
                    Audit(auditId, PolicyAction.BudgetConfigured, PolicyErrorCode.Cancelled, now));
            }

            if (!PolicyText.IsIdentifier(ownerUserId)
                || !PolicyText.IsIdentifier(agentId)
                || !Enum.IsDefined(category)
                || expectedVersion < 0)
            {
                return new BudgetConfigurationResult(
                    false,
                    PolicyErrorCode.InvalidRequest,
                    null,
                    Audit(auditId, PolicyAction.BudgetConfigured, PolicyErrorCode.InvalidRequest, now));
            }

            var key = new BudgetPartitionKey(ownerUserId, agentId, category);
            ConfigureOutcome outcome = _budget.Configure(key, limit.Units, expectedVersion);
            return new BudgetConfigurationResult(
                outcome.ErrorCode == PolicyErrorCode.None,
                outcome.ErrorCode,
                outcome.Snapshot,
                Audit(
                    auditId,
                    PolicyAction.BudgetConfigured,
                    outcome.ErrorCode,
                    now,
                    ownerUserId: ownerUserId,
                    agentId: agentId,
                    amountUnits: limit.Units));
        }
    }

    public bool TryGetBudgetSnapshot(
        string ownerUserId,
        string agentId,
        BudgetCategory category,
        out BudgetSnapshot? snapshot)
    {
        lock (_gate)
        {
            snapshot = null;
            if (!PolicyText.IsIdentifier(ownerUserId)
                || !PolicyText.IsIdentifier(agentId)
                || !Enum.IsDefined(category))
            {
                return false;
            }

            snapshot = _budget.GetSnapshot(new BudgetPartitionKey(ownerUserId, agentId, category));
            return snapshot is not null;
        }
    }

    /// <summary>
    /// Exports the durable state of one partition for checkpointing. The snapshot
    /// never contains approval references or prompt content.
    /// </summary>
    public bool TryExportBudgetLedger(
        string ownerUserId,
        string agentId,
        BudgetCategory category,
        out BudgetLedgerState? state)
    {
        lock (_gate)
        {
            state = null;
            if (!PolicyText.IsIdentifier(ownerUserId)
                || !PolicyText.IsIdentifier(agentId)
                || !Enum.IsDefined(category))
            {
                return false;
            }

            var key = new BudgetPartitionKey(ownerUserId, agentId, category);
            if (!_budget.TryGetPartition(key, out PartitionState? partition) || partition is null)
            {
                return false;
            }

            state = _budget.Export(key, partition);
            return true;
        }
    }

    public bool TryGetReservation(string reservationId, out BudgetReservation? reservation)
    {
        lock (_gate)
        {
            reservation = null;
            if (!PolicyText.IsIdentifier(reservationId)
                || !_budget.TryGetRecord(reservationId, out BudgetRecord? record)
                || record is null)
            {
                return false;
            }

            reservation = record.ToSnapshot();
            return true;
        }
    }

    private AuthorizationResult? ReplayAuthorizedRequest(
        AuthorizedRequestKey key,
        AuthorizationRequest request,
        DateTimeOffset now,
        string auditId)
    {
        if (!_authorizedRequests.TryGetValue(key, out AuthorizedRequest? prior) || prior is null)
        {
            return null;
        }

        if (!Equals(prior.Request, request))
        {
            return AuthorizationFailure(PolicyErrorCode.IdentifierConflict, prior.GrantId, request, now, auditId);
        }

        if (!_grants.TryGetValue(prior.GrantId, out CapabilityGrant? grant) || grant is null)
        {
            return AuthorizationFailure(PolicyErrorCode.GrantNotFound, prior.GrantId, request, now, auditId);
        }

        List<PolicyErrorCode> errors = EvaluateGrant(grant, prior.Request, now);
        if (errors.Count > 0)
        {
            return AuthorizationFailure(errors[0], grant.GrantId, request, now, auditId);
        }

        if (!_tickets.TryGetValue(prior.TicketId, out AuthorizationEntry? entry) || entry is null)
        {
            return AuthorizationFailure(PolicyErrorCode.AuthorizationExpired, grant.GrantId, request, now, auditId);
        }

        if (!Equals(entry.Ticket.Request, prior.Request)
            || !string.Equals(entry.Ticket.GrantId, prior.GrantId, StringComparison.Ordinal))
        {
            return AuthorizationFailure(PolicyErrorCode.IdentifierConflict, grant.GrantId, request, now, auditId);
        }

        if (entry.ConsumedReservationId is not null)
        {
            return AuthorizationFailure(PolicyErrorCode.AuthorizationConsumed, grant.GrantId, request, now, auditId);
        }

        if (entry.Ticket.ExpiresAt <= now)
        {
            // A denial does not mutate ticket state; cleanup owns eviction.
            return AuthorizationFailure(PolicyErrorCode.AuthorizationExpired, grant.GrantId, request, now, auditId);
        }

        return new AuthorizationResult(
            true,
            PolicyErrorCode.None,
            entry.Ticket,
            grant.GrantId,
            Audit(
                auditId,
                PolicyAction.AuthorizationEvaluated,
                PolicyErrorCode.None,
                now,
                ownerUserId: request.OwnerUserId,
                agentId: request.AgentId,
                capability: request.Capability,
                operation: request.Operation,
                requestId: request.RequestId,
                grantId: grant.GrantId));
    }

    private (CapabilityGrant? Grant, PolicyErrorCode ErrorCode) SelectGrant(
        AuthorizationRequest request,
        DateTimeOffset now)
    {
        if (request.GrantId is not null)
        {
            if (!_grants.TryGetValue(request.GrantId, out CapabilityGrant? exact) || exact is null)
            {
                return (null, PolicyErrorCode.GrantNotFound);
            }

            List<PolicyErrorCode> exactErrors = EvaluateGrant(exact, request, now);
            return exactErrors.Count == 0
                ? (exact, PolicyErrorCode.None)
                : (exact, exactErrors[0]);
        }

        if (_grants.Count == 0)
        {
            return (null, PolicyErrorCode.GrantMissing);
        }

        CapabilityGrant? best = null;
        PolicyErrorCode bestError = PolicyErrorCode.GrantMissing;
        int bestErrorCount = int.MaxValue;
        foreach (KeyValuePair<string, CapabilityGrant> pair in _grants.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            List<PolicyErrorCode> errors = EvaluateGrant(pair.Value, request, now);
            if (errors.Count == 0)
            {
                return (pair.Value, PolicyErrorCode.None);
            }

            if (errors.Count < bestErrorCount)
            {
                best = pair.Value;
                bestError = errors[0];
                bestErrorCount = errors.Count;
            }
        }

        return (best, bestError);
    }

    private List<PolicyErrorCode> EvaluateGrant(
        CapabilityGrant grant,
        AuthorizationRequest request,
        DateTimeOffset now)
    {
        var errors = new List<PolicyErrorCode>(4);
        if (grant.PolicyVersion != request.PolicyVersion)
        {
            errors.Add(PolicyErrorCode.PolicyVersionStale);
        }

        if (!string.Equals(grant.OwnerUserId, request.OwnerUserId, StringComparison.Ordinal))
        {
            errors.Add(PolicyErrorCode.OwnerMismatch);
        }

        if (!string.Equals(grant.AgentId, request.AgentId, StringComparison.Ordinal))
        {
            errors.Add(PolicyErrorCode.AgentMismatch);
        }

        if (!string.Equals(grant.Capability, request.Capability, StringComparison.Ordinal))
        {
            errors.Add(PolicyErrorCode.CapabilityMismatch);
        }

        if (grant.Scope is null || request.Scope is null || !grant.Scope.Covers(request.Scope))
        {
            errors.Add(PolicyErrorCode.ScopeMismatch);
        }

        if (!string.Equals(grant.Operation, request.Operation, StringComparison.Ordinal))
        {
            errors.Add(PolicyErrorCode.OperationMismatch);
        }

        if (!string.Equals(grant.Purpose, request.Purpose, StringComparison.Ordinal))
        {
            errors.Add(PolicyErrorCode.PurposeMismatch);
        }

        if (grant.ApprovalMode != request.ApprovalMode)
        {
            errors.Add(PolicyErrorCode.ApprovalModeMismatch);
        }
        else if (request.ApprovalMode == ApprovalMode.PerOperation)
        {
            if (string.IsNullOrWhiteSpace(request.ApprovalReference))
            {
                errors.Add(PolicyErrorCode.ApprovalRequired);
            }
            else if (!IsApprovalVerified(grant, request, now))
            {
                errors.Add(PolicyErrorCode.ApprovalNotVerified);
            }
        }

        if (grant.Revoked)
        {
            errors.Add(PolicyErrorCode.GrantRevoked);
        }

        if (grant.ExpiresAt <= now)
        {
            errors.Add(PolicyErrorCode.GrantExpired);
        }

        return errors;
    }

    /// <summary>
    /// Restores a previously checkpointed ledger. Every state must match an
    /// allocation loaded from the same Agent, every reservation must belong to its
    /// partition, and the active reservation sum must equal the reserved total.
    /// A malformed snapshot fails closed before the policy can authorize anything.
    /// </summary>
    private void RestoreLedger(IReadOnlyList<BudgetLedgerState>? states)
    {
        if (states is null)
        {
            return;
        }

        if (states.Count > 64)
        {
            throw new ArgumentException("Too many restored budget partitions.", nameof(states));
        }

        var seen = new HashSet<BudgetPartitionKey>();
        foreach (BudgetLedgerState state in states)
        {
            if (!IsValidLedgerState(state))
            {
                throw new ArgumentException("A restored budget partition is invalid.", nameof(states));
            }

            var key = new BudgetPartitionKey(state.OwnerUserId, state.AgentId, state.Category);
            if (!seen.Add(key)
                || !_budget.TryGetPartition(key, out PartitionState? partition)
                || partition is null
                || partition.LimitUnits != state.LimitUnits)
            {
                throw new ArgumentException(
                    "A restored budget partition does not match a loaded allocation.",
                    nameof(states));
            }

            _budget.RestorePartition(partition, state.SettledActualUnits, state.ReservedUnits, state.Version);
            long activeReserved = 0;
            foreach (BudgetLedgerReservation reservation in state.Reservations)
            {
                if (!IsValidLedgerReservation(reservation, state))
                {
                    throw new ArgumentException("A restored budget reservation is invalid.", nameof(states));
                }

                var record = new BudgetRecord(
                    reservation.ReservationId,
                    reservation.AuthorizationTicketId,
                    reservation.GrantId,
                    reservation.Request,
                    reservation.ReservedUnits,
                    reservation.CreatedAt,
                    reservation.ExpiresAt,
                    reservation.IdempotencyKey)
                {
                    State = reservation.State,
                    ActualUnits = reservation.ActualUnits,
                    SettledAt = reservation.SettledAt,
                    ExecutionStarted = reservation.ExecutionStarted,
                    ExecutionStartedAt = reservation.ExecutionStartedAt,
                    PermitId = reservation.PermitId,
                };
                if (!_budget.TryRestoreRecord(record))
                {
                    throw new ArgumentException(
                        "A restored reservation identifier or idempotency key is duplicated.",
                        nameof(states));
                }

                if (record.State == ReservationState.Active)
                {
                    try
                    {
                        activeReserved = checked(activeReserved + record.ReservedUnits);
                    }
                    catch (OverflowException)
                    {
                        throw new ArgumentException("A restored reservation total overflowed.", nameof(states));
                    }
                }

                if (record.PermitId is not null)
                {
                    _issuedPermitIds.Add(record.PermitId);
                }
            }

            if (activeReserved != state.ReservedUnits)
            {
                throw new ArgumentException(
                    "Restored active reservations do not equal the partition reserved total.",
                    nameof(states));
            }
        }
    }

    private static bool IsValidLedgerState(BudgetLedgerState? state) =>
        state is not null
        && PolicyText.IsIdentifier(state.OwnerUserId)
        && PolicyText.IsIdentifier(state.AgentId)
        && Enum.IsDefined(state.Category)
        && state.LimitUnits >= 0
        && state.SettledActualUnits >= 0
        && state.ReservedUnits >= 0
        && state.Version >= 0
        && state.SettledActualUnits <= state.LimitUnits - state.ReservedUnits
        && state.Reservations is not null;

    private static bool IsValidLedgerReservation(
        BudgetLedgerReservation? reservation,
        BudgetLedgerState state)
    {
        if (reservation is null
            || !PolicyText.IsIdentifier(reservation.ReservationId)
            || !PolicyText.IsIdentifier(reservation.AuthorizationTicketId)
            || !PolicyText.IsIdentifier(reservation.GrantId)
            || !PolicyText.IsIdentifier(reservation.IdempotencyKey)
            || !IsValidRequest(reservation.Request)
            || !string.Equals(reservation.Request.OwnerUserId, state.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(reservation.Request.AgentId, state.AgentId, StringComparison.Ordinal)
            || reservation.Request.BudgetCategory != state.Category
            || reservation.ReservedUnits <= 0
            || !Enum.IsDefined(reservation.State)
            || reservation.ExpiresAt < reservation.CreatedAt)
        {
            return false;
        }

        if (reservation.ExecutionStarted)
        {
            if (reservation.ExecutionStartedAt is null
                || !PolicyText.IsIdentifier(reservation.PermitId))
            {
                return false;
            }
        }
        else if (reservation.ExecutionStartedAt is not null || reservation.PermitId is not null)
        {
            return false;
        }

        if (reservation.Price is not null
            && (reservation.Price.InputUnitsPerMillionTokens < 0
                || reservation.Price.OutputUnitsPerMillionTokens < 0
                || (reservation.Price.InputUnitsPerMillionTokens == 0
                    && reservation.Price.OutputUnitsPerMillionTokens == 0)))
        {
            return false;
        }

        return reservation.State switch
        {
            ReservationState.Active => reservation.ActualUnits is null && reservation.SettledAt is null,
            ReservationState.Settled => reservation.ExecutionStarted
                && reservation.ActualUnits is >= 0
                && reservation.SettledAt is not null,
            ReservationState.Released or ReservationState.Expired => !reservation.ExecutionStarted
                && reservation.ActualUnits is null
                && reservation.SettledAt is null,
            _ => false,
        };
    }

    private AuthorizationResult AuthorizationFailure(
        PolicyErrorCode errorCode,
        string? grantId,
        AuthorizationRequest? request,
        DateTimeOffset now,
        string auditId) => new(
            false,
            errorCode,
            null,
            grantId,
            Audit(
                auditId,
                PolicyAction.AuthorizationEvaluated,
                errorCode,
                now,
                ownerUserId: request?.OwnerUserId,
                agentId: request?.AgentId,
                capability: request?.Capability,
                operation: request?.Operation,
                requestId: request?.RequestId,
                grantId: grantId));

    private ReservationResult ReservationFailure(
        PolicyErrorCode errorCode,
        AuthorizationRequest? request,
        string? grantId,
        string? reservationId,
        long amountUnits,
        DateTimeOffset now,
        string auditId) => new(
            false,
            errorCode,
            null,
            false,
            Audit(
                auditId,
                PolicyAction.BudgetReserved,
                errorCode,
                now,
                ownerUserId: request?.OwnerUserId,
                agentId: request?.AgentId,
                capability: request?.Capability,
                operation: request?.Operation,
                requestId: request?.RequestId,
                grantId: grantId,
                reservationId: reservationId,
                amountUnits: amountUnits));

    private ReservationResult BuildReservationResult(
        ReserveOutcome outcome,
        AuthorizationRequest request,
        long amountUnits,
        DateTimeOffset now,
        string auditId) => new(
            outcome.ErrorCode == PolicyErrorCode.None,
            outcome.ErrorCode,
            outcome.Record?.ToSnapshot(),
            outcome.WasIdempotent,
            Audit(
                auditId,
                PolicyAction.BudgetReserved,
                outcome.ErrorCode,
                now,
                ownerUserId: request.OwnerUserId,
                agentId: request.AgentId,
                capability: request.Capability,
                operation: request.Operation,
                requestId: request.RequestId,
                grantId: outcome.Record?.GrantId,
                reservationId: outcome.Record?.ReservationId,
                amountUnits: outcome.Record?.ReservedUnits ?? amountUnits));

    private ExecutionPermitResult ExecutionFailure(
        PolicyErrorCode errorCode,
        BudgetRecord? record,
        DateTimeOffset now,
        string auditId) => new(
            false,
            errorCode,
            null,
            record?.ToSnapshot(),
            Audit(
                auditId,
                PolicyAction.ExecutionStarted,
                errorCode,
                now,
                ownerUserId: record?.Request.OwnerUserId,
                agentId: record?.Request.AgentId,
                capability: record?.Request.Capability,
                operation: record?.Request.Operation,
                requestId: record?.Request.RequestId,
                grantId: record?.GrantId,
                reservationId: record?.ReservationId,
                amountUnits: record?.ReservedUnits ?? 0));

    private SettlementResult SettlementFailure(
        PolicyErrorCode errorCode,
        BudgetRecord? record,
        long amountUnits,
        DateTimeOffset now,
        string auditId) => new(
            false,
            errorCode,
            null,
            Audit(
                auditId,
                PolicyAction.BudgetSettled,
                errorCode,
                now,
                ownerUserId: record?.Request.OwnerUserId,
                agentId: record?.Request.AgentId,
                capability: record?.Request.Capability,
                operation: record?.Request.Operation,
                requestId: record?.Request.RequestId,
                grantId: record?.GrantId,
                reservationId: record?.ReservationId,
                amountUnits: amountUnits));

    private ReleaseResult ReleaseFailure(
        PolicyErrorCode errorCode,
        BudgetRecord? record,
        DateTimeOffset now,
        string auditId) => new(
            false,
            errorCode,
            record?.ToSnapshot(),
            false,
            0,
            Audit(
                auditId,
                PolicyAction.BudgetReleased,
                errorCode,
                now,
                ownerUserId: record?.Request.OwnerUserId,
                agentId: record?.Request.AgentId,
                capability: record?.Request.Capability,
                operation: record?.Request.Operation,
                requestId: record?.Request.RequestId,
                grantId: record?.GrantId,
                reservationId: record?.ReservationId));

    /// <summary>
    /// Verifies a per-operation approval against the exact authorization binding.
    /// No verifier means no approval: a reference string alone never authorizes.
    /// A verifier exception is caught at this trust boundary and treated as a typed
    /// rejection so an infrastructure failure can never grant access.
    /// </summary>
    private bool IsApprovalVerified(
        CapabilityGrant grant,
        AuthorizationRequest request,
        DateTimeOffset now)
    {
        if (_approvalVerifier is null || string.IsNullOrWhiteSpace(request.ApprovalReference))
        {
            return false;
        }

        var context = new ApprovalVerificationContext(
            request.ApprovalReference,
            request.RequestId,
            grant.GrantId,
            request.OwnerUserId,
            request.AgentId,
            request.Capability,
            request.Operation,
            request.Purpose,
            request.Scope,
            request.ApprovalMode,
            request.BudgetCategory,
            request.PolicyVersion,
            now);
        try
        {
            return _approvalVerifier.Verify(context).IsVerified;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A verifier failure is not proof of approval. Deny without logging the
            // approval reference or exception details and without mutating state.
            return false;
        }
    }

    /// <summary>
    /// Fallible audit identifier generation is deliberately performed before any
    /// state mutation. Business identifiers are also resolved before the mutation
    /// they address. A generator exception therefore propagates with the ledger,
    /// ticket and execution state unchanged.
    /// </summary>
    private string NextAuditId() => _idGenerator.NextId("audit");

    private PolicyAuditEvent Audit(
        string auditId,
        PolicyAction action,
        PolicyErrorCode outcome,
        DateTimeOffset now,
        string? ownerUserId = null,
        string? agentId = null,
        string? capability = null,
        string? operation = null,
        string? requestId = null,
        string? grantId = null,
        string? reservationId = null,
        long amountUnits = 0) => new(
            auditId,
            now,
            action,
            outcome,
            _policyVersion,
            SafeIdentifier(ownerUserId),
            SafeIdentifier(agentId),
            SafeIdentifier(capability),
            SafeIdentifier(operation),
            SafeIdentifier(requestId),
            SafeIdentifier(grantId),
            SafeIdentifier(reservationId),
            amountUnits < 0 ? 0 : amountUnits);

    private static string? SafeIdentifier(string? value) =>
        PolicyText.IsIdentifier(value) ? value : null;

    private void CleanupExpiredTickets(DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach (KeyValuePair<string, AuthorizationEntry> pair in _tickets)
        {
            if (pair.Value.Ticket.ExpiresAt <= now)
            {
                expired ??= new List<string>();
                expired.Add(pair.Key);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (string ticketId in expired)
        {
            _tickets.Remove(ticketId);
        }
    }

    private static bool IsValidGrant(CapabilityGrant? grant) =>
        grant is not null
        && PolicyText.IsIdentifier(grant.GrantId)
        && PolicyText.IsIdentifier(grant.OwnerUserId)
        && PolicyText.IsIdentifier(grant.AgentId)
        && PolicyText.IsIdentifier(grant.Capability)
        && PolicyText.IsIdentifier(grant.Operation)
        && PolicyText.IsIdentifier(grant.Purpose)
        && grant.Scope is not null
        && Enum.IsDefined(grant.ApprovalMode)
        && grant.PolicyVersion > 0
        && grant.ExpiresAt != default;

    private static bool IsValidRequest(AuthorizationRequest? request) =>
        request is not null
        && PolicyText.IsIdentifier(request.RequestId)
        && PolicyText.IsIdentifier(request.OwnerUserId)
        && PolicyText.IsIdentifier(request.AgentId)
        && PolicyText.IsIdentifier(request.Capability)
        && PolicyText.IsIdentifier(request.Operation)
        && PolicyText.IsIdentifier(request.Purpose)
        && request.Scope is not null
        && Enum.IsDefined(request.ApprovalMode)
        && request.PolicyVersion > 0
        && Enum.IsDefined(request.BudgetCategory)
        && (request.ApprovalReference is null || PolicyText.IsReference(request.ApprovalReference))
        && (request.GrantId is null || PolicyText.IsIdentifier(request.GrantId));

    private static bool IsValidAllocation(BudgetAllocation? allocation) =>
        allocation is not null
        && PolicyText.IsIdentifier(allocation.OwnerUserId)
        && PolicyText.IsIdentifier(allocation.AgentId)
        && Enum.IsDefined(allocation.Category);

    private static TimeSpan ValidateLifetime(TimeSpan lifetime, string parameterName)
    {
        if (!IsValidLifetime(lifetime))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "A lifetime must be positive and no longer than 365 days.");
        }

        return lifetime;
    }

    private static bool IsValidLifetime(TimeSpan lifetime) =>
        lifetime > TimeSpan.Zero && lifetime <= MaximumLifetime;

    private static bool TryAddTime(
        DateTimeOffset start,
        TimeSpan duration,
        out DateTimeOffset result)
    {
        try
        {
            result = start + duration;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            result = default;
            return false;
        }
    }

    private sealed class AuthorizationEntry(AuthorizationTicket ticket)
    {
        public AuthorizationTicket Ticket { get; } = ticket;

        public string? ConsumedReservationId { get; set; }
    }

    private readonly record struct AuthorizedRequestKey(
        string OwnerUserId,
        string AgentId,
        string RequestId);

    private sealed class AuthorizedRequest(
        AuthorizationRequest request,
        string ticketId,
        string grantId)
    {
        public AuthorizationRequest Request { get; } = request;

        public string TicketId { get; } = ticketId;

        public string GrantId { get; } = grantId;
    }
}
