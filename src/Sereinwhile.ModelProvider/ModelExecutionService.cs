using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Sereinwhile.ControlPlane;
using Sereinwhile.Policy;

namespace Sereinwhile.ModelProvider;

/// <summary>
/// One bounded model-execution session. It resolves a trusted route, retains a
/// single policy session across authorization, reservation, BeginExecution,
/// provider streaming, durable provider-validated usage receipt persistence and
/// settlement, and checkpoints every budget mutation to the durable ledger in the
/// same PostgreSQL transaction that locks the partition.
///
/// The provider is called only after the reservation and BeginExecution commit.
/// A timeout, cancellation, provider error or missing/invalid usage after that
/// point leaves the reservation in flight: budget is never freed from an
/// unvalidated or ambiguous outcome. Settlement and restart recovery read only the
/// stored receipt, never a caller-constructed usage value.
/// </summary>
public sealed class ModelExecutionService
{
    private static readonly TimeSpan MaximumDeadline = TimeSpan.FromMinutes(10);
    private const int MaximumMessages = 256;
    private const int MaximumContentLength = 1_000_000;
    private const int MaximumOutputTokens = 1_000_000;

    private readonly IAgentControlStore _agents;
    private readonly IExecutionLedgerStore _ledger;
    private readonly IModelProvider _provider;
    private readonly IProviderRouteResolver _routes;
    private readonly IProviderSecretResolver _secrets;
    private readonly IPolicyClock _clock;
    private readonly IPolicyIdGenerator _idGenerator;

    public ModelExecutionService(
        IAgentControlStore agents,
        IExecutionLedgerStore ledger,
        IModelProvider provider,
        IProviderRouteResolver routes,
        IProviderSecretResolver secrets,
        IPolicyClock clock,
        IPolicyIdGenerator idGenerator)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        _agents = agents;
        _ledger = ledger;
        _provider = provider;
        _routes = routes;
        _secrets = secrets;
        _clock = clock;
        _idGenerator = idGenerator;
    }

    /// <summary>
    /// Executes one streaming model request. Deltas are yielded as they arrive.
    /// Settlement is attempted only from a validated usage payload. The terminal
    /// event is always <see cref="ModelExecutionCompleted"/> or
    /// <see cref="ModelExecutionFailed"/>.
    /// </summary>
    public async IAsyncEnumerable<ModelExecutionEvent> ExecuteAsync(
        ModelExecutionCommand command,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var audit = new List<PolicyAuditEvent>();

        if (!IsValidCommand(command))
        {
            yield return Failed(
                ModelExecutionErrorCode.InvalidRequest,
                "The execution request is invalid.",
                audit);
            yield break;
        }

        AgentSnapshot? agent = null;
        bool agentStoreUnavailable = false;
        try
        {
            agent = await ReadAgentAsync(command.OwnerUserId, command.AgentId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (AgentControlStoreException)
        {
            agentStoreUnavailable = true;
        }

        if (agentStoreUnavailable)
        {
            yield return Failed(ModelExecutionErrorCode.StoreFailure, "The Agent store is unavailable.", audit);
            yield break;
        }

        if (agent is null)
        {
            yield return Failed(ModelExecutionErrorCode.AgentNotFound, "The Agent was not found.", audit);
            yield break;
        }

        if (agent.Status == AgentStatus.Paused)
        {
            yield return Failed(ModelExecutionErrorCode.AgentPaused, "The Agent is paused.", audit);
            yield break;
        }

        if (agent.Status == AgentStatus.Revoked)
        {
            yield return Failed(ModelExecutionErrorCode.AgentRevoked, "The Agent is revoked.", audit);
            yield break;
        }

        if (!_routes.TryResolve(agent.Model, out ModelProviderRoute? route) || route is null)
        {
            yield return Failed(
                ModelExecutionErrorCode.PricingUnavailable,
                "No trusted route and price are configured for this Agent model.",
                audit);
            yield break;
        }

        if (!route.Price.IsValid)
        {
            yield return Failed(
                ModelExecutionErrorCode.PricingUnavailable,
                "The configured model price is invalid or missing.",
                audit);
            yield break;
        }

        if (!_secrets.TryResolve(agent.Model.SecretKeyName, out ProviderCredential? credential)
            || credential is null)
        {
            yield return Failed(
                ModelExecutionErrorCode.CredentialUnavailable,
                "The host could not resolve the provider credential.",
                audit);
            yield break;
        }

        if (ContainsCredential(command.Chat, credential))
        {
            yield return Failed(
                ModelExecutionErrorCode.CredentialInPrompt,
                "The prompt contains credential material.",
                audit);
            yield break;
        }

        if (!ModelCostCalculator.TryEstimateReservation(route.Price, command.Chat, out long reservedUnits)
            || reservedUnits <= 0)
        {
            yield return Failed(
                ModelExecutionErrorCode.PricingUnavailable,
                "A positive budget reservation cannot be computed.",
                audit);
            yield break;
        }

        BudgetReservation? reservation = null;
        CapabilityBudgetPolicy? policy = null;
        string? grantId = null;
        string? attemptedReservationId = null;
        bool reservationMayBeCommitted = false;
        ModelExecutionFailure? reservationFailure = null;

        try
        {
            await using IExecutionLedgerTransaction transaction = await _ledger
                .BeginAsync(command.OwnerUserId, command.AgentId, command.Request.BudgetCategory, cancellationToken)
                .ConfigureAwait(false);

            LedgerAgentGate gate = await transaction.LockAgentAsync(cancellationToken).ConfigureAwait(false);
            if (!gate.Found)
            {
                reservationFailure = Failed(
                    ModelExecutionErrorCode.AgentNotFound,
                    "The Agent was not found.",
                    audit).Failure;
            }
            else if (gate.Status == AgentStatus.Paused)
            {
                reservationFailure = Failed(
                    ModelExecutionErrorCode.AgentPaused,
                    "The Agent is paused.",
                    audit).Failure;
            }
            else if (gate.Status == AgentStatus.Revoked)
            {
                reservationFailure = Failed(
                    ModelExecutionErrorCode.AgentRevoked,
                    "The Agent is revoked.",
                    audit).Failure;
            }
            else if (gate.Model is null || gate.Model != agent.Model)
            {
                reservationFailure = Failed(
                    ModelExecutionErrorCode.ConfigurationInvalid,
                    "The Agent model configuration changed during the request.",
                    audit).Failure;
            }
            else if (gate.LimitUnits is null)
            {
                reservationFailure = Failed(
                    ModelExecutionErrorCode.BudgetDenied,
                    "No hard budget partition exists for the requested category.",
                    audit,
                    policyError: PolicyErrorCode.BudgetPartitionNotFound).Failure;
            }
            else
            {
                BudgetLedgerState state = await transaction
                    .LoadOrCreatePartitionAsync(gate.LimitUnits.Value, cancellationToken)
                    .ConfigureAwait(false);

                policy = LoadPolicy(agent, state);
                AuthorizationResult authorization = policy.Authorize(command.Request, cancellationToken);
                audit.Add(authorization.Audit);
                if (!authorization.Allowed || authorization.Ticket is null)
                {
                    reservationFailure = Failed(
                        ModelExecutionErrorCode.PolicyDenied,
                        "The capability policy denied the request.",
                        audit,
                        policyError: authorization.ErrorCode).Failure;
                }
                else
                {
                    ReservationResult reserved = policy.Reserve(
                        authorization.Ticket,
                        BudgetAmount.FromUnits(reservedUnits),
                        command.IdempotencyKey,
                        command.Deadline + TimeSpan.FromMinutes(1),
                        cancellationToken);
                    audit.Add(reserved.Audit);
                    if (!reserved.Succeeded || reserved.Reservation is null)
                    {
                        reservationFailure = Failed(
                            ModelExecutionErrorCode.BudgetDenied,
                            "The hard budget could not be reserved.",
                            audit,
                            policyError: reserved.ErrorCode).Failure;
                    }
                    else
                    {
                        attemptedReservationId = reserved.Reservation.ReservationId;
                        ExecutionPermitResult begin = policy.BeginExecution(
                            reserved.Reservation.ReservationId,
                            cancellationToken);
                        audit.Add(begin.Audit);
                        if (!begin.Succeeded)
                        {
                            reservationFailure = Failed(
                                ModelExecutionErrorCode.BudgetDenied,
                                "Execution could not begin against the reservation.",
                                audit,
                                policyError: begin.ErrorCode).Failure;
                        }
                        else if (!policy.TryExportBudgetLedger(
                                command.OwnerUserId,
                                command.AgentId.ToString("D", CultureInfo.InvariantCulture),
                                command.Request.BudgetCategory,
                                out BudgetLedgerState? checkpoint)
                            || checkpoint is null
                            || !TryFindReservation(checkpoint, reserved.Reservation.ReservationId, out BudgetLedgerReservation? persisted))
                        {
                            reservationFailure = Failed(
                                ModelExecutionErrorCode.StoreFailure,
                                "The budget checkpoint could not be produced.",
                                audit).Failure;
                        }
                        else
                        {
                            reservationMayBeCommitted = true;
                            BudgetLedgerReservation persistedWithPrice = persisted! with
                            {
                                Price = new BudgetPriceSnapshot(
                                    route.Price.InputUnitsPerMillionTokens,
                                    route.Price.OutputUnitsPerMillionTokens),
                            };
                            LedgerReservationOutcome saved = await transaction
                                .SaveReservationAsync(checkpoint, persistedWithPrice, cancellationToken)
                                .ConfigureAwait(false);
                            if (!saved.Succeeded)
                            {
                                reservationMayBeCommitted = false;
                                reservationFailure = Failed(
                                    ModelExecutionErrorCode.StoreFailure,
                                    "The budget reservation could not be persisted.",
                                    audit,
                                    policyError: saved.Error).Failure;
                            }
                            else
                            {
                                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                                reservation = reserved.Reservation;
                                grantId = authorization.GrantId;
                            }
                        }
                    }
                }
            }

            if (reservationFailure is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (ExecutionLedgerStoreException)
        {
            reservationFailure = Failed(
                ModelExecutionErrorCode.StoreFailure,
                "The budget ledger is unavailable.",
                audit).Failure;
        }
        catch (OperationCanceledException)
        {
            reservationFailure = Failed(
                ModelExecutionErrorCode.Cancelled,
                "The execution was cancelled before the provider call.",
                audit).Failure;
        }
        catch (AgentConfigurationException)
        {
            reservationFailure = Failed(
                ModelExecutionErrorCode.ConfigurationInvalid,
                "The persisted Agent configuration is invalid.",
                audit).Failure;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            reservationFailure = Failed(
                ModelExecutionErrorCode.Unexpected,
                "The execution failed before the provider call.",
                audit).Failure;
        }

        if (reservationFailure is not null || reservation is null || policy is null)
        {
            yield return new ModelExecutionFailed(
                (reservationFailure ?? Failed(
                    ModelExecutionErrorCode.Unexpected,
                    "The execution state is incomplete.",
                    audit).Failure) with
                {
                    ReservationId = reservation?.ReservationId ?? attemptedReservationId,
                    ReservationRetained = reservationMayBeCommitted && reservation is null,
                    PolicyAudit = audit.ToArray(),
                });
            yield break;
        }

        yield return new ModelExecutionStarted(
            reservation.ReservationId,
            grantId ?? string.Empty,
            reservation.ReservedUnits,
            audit.ToArray());

        ModelUsage? usage = null;
        ModelProviderFailure? providerFailure = null;
        bool providerCompleted = false;
        bool callerCancelled = false;
        bool deadlineExceeded = false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(command.Deadline);

        IAsyncEnumerator<ModelStreamEvent> enumerator = _provider
            .StreamAsync(route, credential, command.Chat, deadline.Token)
            .GetAsyncEnumerator(deadline.Token);
        try
        {
            bool streamEnded = false;
            while (!streamEnded)
            {
                ModelStreamEvent? current = null;
                bool hasCurrent = false;
                try
                {
                    hasCurrent = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    if (hasCurrent)
                    {
                        current = enumerator.Current;
                    }
                }
                catch (OperationCanceledException)
                {
                    callerCancelled = cancellationToken.IsCancellationRequested;
                    deadlineExceeded = !callerCancelled;
                    streamEnded = true;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    providerFailure = new ModelProviderFailure(
                        ModelProviderErrorCode.Unexpected,
                        "The provider stream failed unexpectedly.");
                    streamEnded = true;
                }

                if (streamEnded)
                {
                    break;
                }

                if (!hasCurrent || current is null)
                {
                    break;
                }

                switch (current)
                {
                    case ModelTextDelta delta:
                        yield return new ModelExecutionDelta(delta.Text);
                        break;
                    case ModelSourceReported source:
                        if (ModelSourceReference.TryCreate(
                                source.Source?.Title,
                                source.Source?.Url,
                                source.Source?.Snippet,
                                out ModelSourceReference? validatedSource)
                            && validatedSource is not null)
                        {
                            yield return new ModelExecutionSource(validatedSource);
                        }

                        break;
                    case ModelUsageReported reported:
                        usage = reported.Usage;
                        break;
                    case ModelStreamCompleted:
                        providerCompleted = true;
                        break;
                    case ModelStreamFailed streamFailed:
                        providerFailure = streamFailed.Failure;
                        break;
                }

                if (providerFailure is not null)
                {
                    break;
                }
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }

        if (providerFailure is null && !providerCompleted && !callerCancelled && !deadlineExceeded)
        {
            providerFailure = new ModelProviderFailure(
                ModelProviderErrorCode.StreamInterrupted,
                "The provider stream ended without a completion event.");
        }

        if (providerFailure is not null || callerCancelled || deadlineExceeded)
        {
            ModelExecutionErrorCode code = callerCancelled
                ? ModelExecutionErrorCode.Cancelled
                : deadlineExceeded
                    ? ModelExecutionErrorCode.DeadlineExceeded
                    : ModelExecutionErrorCode.ProviderFailure;
            string message = callerCancelled
                ? "The execution was cancelled after the provider call started."
                : deadlineExceeded
                    ? "The provider deadline elapsed."
                    : "The provider call failed.";
            yield return new ModelExecutionFailed(new ModelExecutionFailure(
                code,
                message,
                ProviderError: providerFailure?.Code ?? ModelProviderErrorCode.None,
                ReservationId: reservation.ReservationId,
                ReservationRetained: true,
                PolicyAudit: audit.ToArray()));
            yield break;
        }

        if (usage is null)
        {
            yield return new ModelExecutionFailed(new ModelExecutionFailure(
                ModelExecutionErrorCode.UsageMissing,
                "The provider did not report validated usage.",
                ReservationId: reservation.ReservationId,
                ReservationRetained: true,
                PolicyAudit: audit.ToArray()));
            yield break;
        }

        if (!ModelCostCalculator.TryCompute(route.Price, usage.InputTokens, usage.OutputTokens, out long actualUnits))
        {
            yield return new ModelExecutionFailed(new ModelExecutionFailure(
                ModelExecutionErrorCode.UsageInvalid,
                "The provider usage cannot be converted to a valid cost.",
                ReservationId: reservation.ReservationId,
                ReservationRetained: true,
                PolicyAudit: audit.ToArray()));
            yield break;
        }

        if (actualUnits > reservation.ReservedUnits)
        {
            yield return new ModelExecutionFailed(new ModelExecutionFailure(
                ModelExecutionErrorCode.UsageExceedsReservation,
                "The validated usage exceeds the reservation upper bound.",
                ReservationId: reservation.ReservationId,
                ReservationRetained: true,
                PolicyAudit: audit.ToArray()));
            yield break;
        }

        ModelExecutionFailure? receiptFailure = null;
        try
        {
            await using IExecutionLedgerTransaction transaction = await _ledger
                .BeginAsync(command.OwnerUserId, command.AgentId, command.Request.BudgetCategory, cancellationToken)
                .ConfigureAwait(false);

            LedgerUsageReceiptOutcome receipt = await transaction
                .SaveUsageReceiptAsync(
                    new LedgerUsageReceipt(
                        reservation.ReservationId,
                        usage.InputTokens,
                        usage.OutputTokens,
                        actualUnits,
                        _clock.UtcNow),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!receipt.Succeeded)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                receiptFailure = Failed(
                    ModelExecutionErrorCode.SettlementFailed,
                    "The provider-validated usage receipt could not be persisted.",
                    audit,
                    policyError: receipt.Error).Failure;
            }
            else
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ExecutionLedgerStoreException)
        {
            receiptFailure = Failed(
                ModelExecutionErrorCode.StoreFailure,
                "The durable ledger is unavailable while storing the validated usage receipt.",
                audit).Failure;
        }
        catch (OperationCanceledException)
        {
            receiptFailure = Failed(
                ModelExecutionErrorCode.Cancelled,
                "Storing the validated usage receipt was cancelled.",
                audit).Failure;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            receiptFailure = Failed(
                ModelExecutionErrorCode.Unexpected,
                "Storing the validated usage receipt failed unexpectedly.",
                audit).Failure;
        }

        if (receiptFailure is not null)
        {
            yield return new ModelExecutionFailed(receiptFailure with
            {
                ReservationId = reservation.ReservationId,
                ReservationRetained = true,
                PolicyAudit = audit.ToArray(),
            });
            yield break;
        }

        BudgetSettlement? settlement = null;
        ModelExecutionFailure? settlementFailure = null;
        try
        {
            await using IExecutionLedgerTransaction transaction = await _ledger
                .BeginAsync(command.OwnerUserId, command.AgentId, command.Request.BudgetCategory, cancellationToken)
                .ConfigureAwait(false);

            LedgerUsageReceipt? storedReceipt = await transaction
                .ReadUsageReceiptAsync(reservation.ReservationId, cancellationToken)
                .ConfigureAwait(false);
            if (storedReceipt is null
                || storedReceipt.InputTokens != usage.InputTokens
                || storedReceipt.OutputTokens != usage.OutputTokens
                || storedReceipt.ActualUnits != actualUnits)
            {
                settlementFailure = Failed(
                    ModelExecutionErrorCode.SettlementFailed,
                    "The durable provider-validated usage receipt is missing or does not match.",
                    audit).Failure;
            }
            else
            {
                actualUnits = storedReceipt.ActualUnits;
                SettlementResult policySettlement = policy.Settle(
                    reservation.ReservationId,
                    BudgetAmount.FromUnits(actualUnits),
                    cancellationToken);
                audit.Add(policySettlement.Audit);
                if (!policySettlement.Succeeded)
                {
                    settlementFailure = Failed(
                        ModelExecutionErrorCode.SettlementFailed,
                        "The policy rejected the settlement.",
                        audit,
                        policyError: policySettlement.ErrorCode).Failure;
                }
                else
                {
                    LedgerSettlementOutcome ledgerSettlement = await transaction
                        .SettleAsync(reservation.ReservationId, actualUnits, cancellationToken)
                        .ConfigureAwait(false);
                    if (!ledgerSettlement.Succeeded || ledgerSettlement.Settlement is null)
                    {
                        settlementFailure = Failed(
                            ModelExecutionErrorCode.SettlementFailed,
                            "The durable ledger rejected the settlement.",
                            audit,
                            policyError: ledgerSettlement.Error).Failure;
                    }
                    else
                    {
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                        settlement = ledgerSettlement.Settlement;
                    }
                }
            }

            if (settlementFailure is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (ExecutionLedgerStoreException)
        {
            settlementFailure = Failed(
                ModelExecutionErrorCode.StoreFailure,
                "The durable ledger is unavailable during settlement.",
                audit).Failure;
        }
        catch (OperationCanceledException)
        {
            settlementFailure = Failed(
                ModelExecutionErrorCode.Cancelled,
                "The settlement was cancelled.",
                audit).Failure;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            settlementFailure = Failed(
                ModelExecutionErrorCode.Unexpected,
                "The settlement failed unexpectedly.",
                audit).Failure;
        }

        if (settlementFailure is not null || settlement is null)
        {
            yield return new ModelExecutionFailed(
                (settlementFailure ?? Failed(
                    ModelExecutionErrorCode.SettlementFailed,
                    "The settlement did not complete.",
                    audit).Failure) with
                {
                    ReservationRetained = true,
                    ReservationId = reservation.ReservationId,
                    PolicyAudit = audit.ToArray(),
                });
            yield break;
        }

        yield return new ModelExecutionCompleted(
            usage,
            actualUnits,
            settlement,
            audit.ToArray());
    }

    /// <summary>
    /// Settles an in-flight reservation recovered after a process or database
    /// restart. Settlement reads only the durable provider-validated usage receipt
    /// written by a completed execution. The caller supplies no usage; when no
    /// receipt exists, the reservation is preserved in flight and the result is a
    /// typed <see cref="ModelExecutionErrorCode.UsageReceiptMissing"/> failure.
    /// </summary>
    public async Task<ModelExecutionRecoveryResult> SettleRecoveredAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        string reservationId,
        CancellationToken cancellationToken = default)
    {
        var audit = new List<PolicyAuditEvent>();
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || !Enum.IsDefined(category)
            || !IsIdentifier(reservationId))
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.InvalidRequest,
                PolicyErrorCode.InvalidRequest,
                "The recovery request is invalid.",
                audit);
        }

        AgentSnapshot? agent;
        try
        {
            agent = await ReadAgentAsync(ownerUserId, agentId, cancellationToken).ConfigureAwait(false);
        }
        catch (AgentControlStoreException)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.StoreFailure,
                PolicyErrorCode.None,
                "The Agent store is unavailable.",
                audit);
        }

        if (agent is null)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.AgentNotFound,
                PolicyErrorCode.None,
                "The Agent was not found.",
                audit);
        }

        try
        {
            await using IExecutionLedgerTransaction transaction = await _ledger
                .BeginAsync(ownerUserId, agentId, category, cancellationToken)
                .ConfigureAwait(false);

            BudgetLedgerState? state = await transaction
                .LockReservationAsync(reservationId, cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.SettlementFailed,
                    PolicyErrorCode.ReservationNotFound,
                    "The reservation was not found.",
                    audit);
            }

            BudgetLedgerReservation? record = state.Reservations
                .FirstOrDefault(item => string.Equals(item.ReservationId, reservationId, StringComparison.Ordinal));
            if (record is null
                || (record.State != ReservationState.Active && record.State != ReservationState.Settled)
                || !record.ExecutionStarted)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.SettlementFailed,
                    PolicyErrorCode.ReservationNotActive,
                    "The reservation is not an active or settled in-flight reservation.",
                    audit);
            }

            if (record.Price is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.PricingUnavailable,
                    PolicyErrorCode.None,
                    "The reservation has no original price snapshot.",
                    audit,
                    reservationRetained: true);
            }

            var price = new ModelPrice(
                record.Price.InputUnitsPerMillionTokens,
                record.Price.OutputUnitsPerMillionTokens);
            if (!price.IsValid)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.PricingUnavailable,
                    PolicyErrorCode.None,
                    "The reservation price snapshot is invalid.",
                    audit,
                    reservationRetained: true);
            }

            LedgerUsageReceipt? receipt = await transaction
                .ReadUsageReceiptAsync(reservationId, cancellationToken)
                .ConfigureAwait(false);
            if (receipt is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.UsageReceiptMissing,
                    PolicyErrorCode.None,
                    "No durable provider-validated usage receipt exists; the reservation remains in flight.",
                    audit,
                    reservationRetained: true);
            }

            if (receipt.InputTokens < 0
                || receipt.OutputTokens < 0
                || receipt.ActualUnits < 0
                || !string.Equals(receipt.ReservationId, reservationId, StringComparison.Ordinal))
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.UsageInvalid,
                    PolicyErrorCode.None,
                    "The durable usage receipt is invalid.",
                    audit,
                    reservationRetained: true);
            }

            if (!ModelCostCalculator.TryCompute(price, receipt.InputTokens, receipt.OutputTokens, out long actualUnits)
                || actualUnits != receipt.ActualUnits)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.UsageInvalid,
                    PolicyErrorCode.None,
                    "The durable usage receipt does not reproduce a valid cost from the original price snapshot.",
                    audit,
                    reservationRetained: true);
            }

            if (actualUnits > record.ReservedUnits)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.UsageExceedsReservation,
                    PolicyErrorCode.None,
                    "The validated usage exceeds the reservation upper bound.",
                    audit,
                    reservationRetained: true);
            }

            CapabilityBudgetPolicy policy = LoadPolicy(agent, state);
            SettlementResult policySettlement = policy.Settle(
                reservationId,
                BudgetAmount.FromUnits(actualUnits),
                cancellationToken);
            audit.Add(policySettlement.Audit);
            if (!policySettlement.Succeeded)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.SettlementFailed,
                    policySettlement.ErrorCode,
                    "The policy rejected the recovered settlement.",
                    audit,
                    reservationRetained: true);
            }

            LedgerSettlementOutcome ledgerSettlement = await transaction
                .SettleAsync(reservationId, actualUnits, cancellationToken)
                .ConfigureAwait(false);
            if (!ledgerSettlement.Succeeded || ledgerSettlement.Settlement is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return RecoveryFailure(
                    ModelExecutionErrorCode.SettlementFailed,
                    ledgerSettlement.Error,
                    "The durable ledger rejected the recovered settlement.",
                    audit,
                    reservationRetained: true);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ModelExecutionRecoveryResult(
                true,
                ModelExecutionErrorCode.None,
                PolicyErrorCode.None,
                "The recovered reservation was settled from the durable usage receipt.",
                ledgerSettlement.Settlement,
                audit.ToArray());
        }
        catch (ExecutionLedgerStoreException)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.StoreFailure,
                PolicyErrorCode.None,
                "The durable ledger is unavailable.",
                audit,
                reservationRetained: true);
        }
        catch (AgentConfigurationException)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.ConfigurationInvalid,
                PolicyErrorCode.None,
                "The persisted Agent configuration is invalid.",
                audit,
                reservationRetained: true);
        }
        catch (OperationCanceledException)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.Cancelled,
                PolicyErrorCode.None,
                "The recovery settlement was cancelled.",
                audit,
                reservationRetained: true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return RecoveryFailure(
                ModelExecutionErrorCode.Unexpected,
                PolicyErrorCode.None,
                "The recovery settlement failed unexpectedly.",
                audit,
                reservationRetained: true);
        }
    }

    public Task<BudgetLedgerState?> ReadBudgetAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default) =>
        _ledger.ReadAsync(ownerUserId, agentId, category, cancellationToken);

    private async Task<AgentSnapshot?> ReadAgentAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        await using IAgentControlSession session = await _agents
            .OpenSessionAsync(cancellationToken)
            .ConfigureAwait(false);
        AgentSnapshot? agent = await session
            .ReadAgentAsync(ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false);
        await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return agent;
    }

    private CapabilityBudgetPolicy LoadPolicy(AgentSnapshot agent, BudgetLedgerState state) =>
        AgentPolicyLoader.Load(agent, state, _clock, _idGenerator);

    private static bool TryFindReservation(
        BudgetLedgerState state,
        string reservationId,
        out BudgetLedgerReservation? reservation)
    {
        reservation = state.Reservations
            .FirstOrDefault(item => string.Equals(item.ReservationId, reservationId, StringComparison.Ordinal));
        return reservation is not null;
    }

    private static bool ContainsCredential(ModelChatRequest chat, ProviderCredential credential)
    {
        string secret = credential.Reveal();
        if (secret.Length < 8)
        {
            return false;
        }

        foreach (ModelMessage message in chat.Messages)
        {
            if (message.Content is not null
                && message.Content.Contains(secret, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidCommand(ModelExecutionCommand? command)
    {
        if (command is null
            || !IsIdentifier(command.OwnerUserId)
            || command.AgentId == Guid.Empty
            || command.Request is null
            || !IsIdentifier(command.Request.RequestId)
            || !IsIdentifier(command.IdempotencyKey)
            || !string.Equals(command.Request.OwnerUserId, command.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(
                command.Request.AgentId,
                command.AgentId.ToString("D", CultureInfo.InvariantCulture),
                StringComparison.Ordinal)
            || command.Chat is null
            || command.Chat.Messages is null
            || command.Chat.Messages.Count == 0
            || command.Chat.Messages.Count > MaximumMessages
            || command.Chat.MaxOutputTokens <= 0
            || command.Chat.MaxOutputTokens > MaximumOutputTokens
            || command.Deadline <= TimeSpan.Zero
            || command.Deadline > MaximumDeadline)
        {
            return false;
        }

        foreach (ModelMessage message in command.Chat.Messages)
        {
            if (message is null
                || string.IsNullOrWhiteSpace(message.Role)
                || message.Content is null
                || message.Content.Length > MaximumContentLength
                || Encoding.UTF8.GetByteCount(message.Content) > MaximumContentLength)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return false;
            }

            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or ':' or '/' or '@'))
            {
                return false;
            }
        }

        return true;
    }

    private static ModelExecutionFailed Failed(
        ModelExecutionErrorCode code,
        string message,
        IReadOnlyList<PolicyAuditEvent> audit,
        PolicyErrorCode policyError = PolicyErrorCode.None,
        AgentControlError agentError = AgentControlError.None,
        ModelProviderErrorCode providerError = ModelProviderErrorCode.None) =>
        new(new ModelExecutionFailure(
            code,
            message,
            policyError,
            agentError,
            providerError,
            PolicyAudit: audit.ToArray()));

    private static ModelExecutionRecoveryResult RecoveryFailure(
        ModelExecutionErrorCode error,
        PolicyErrorCode policyError,
        string message,
        IReadOnlyList<PolicyAuditEvent> audit,
        bool reservationRetained = false) =>
        new(false, error, policyError, message, null, audit.ToArray(), reservationRetained);
}
