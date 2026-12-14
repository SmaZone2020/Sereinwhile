using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace Sereinwhile.Persistence;

/// <summary>
/// EF Core PostgreSQL adapter for the durable hard-budget ledger. Every
/// transaction locks the partition row before it reserves or settles, so
/// concurrent requests cannot over-reserve and a process restart reloads the
/// persisted counters instead of a fresh allocation. It never stores a credential,
/// prompt body or approval reference.
/// </summary>
public sealed class ExecutionLedgerStore : IExecutionLedgerStore
{
    private readonly DbContextOptions<AgentControlDbContext> _options;

    public ExecutionLedgerStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(connectionString)
            .Options;
    }

    public async Task<IExecutionLedgerTransaction> BeginAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidKey(ownerUserId, agentId) || !Enum.IsDefined(category))
        {
            throw new ArgumentException("A valid owner, Agent and budget category are required.", nameof(ownerUserId));
        }

        var context = new AgentControlDbContext(_options);
        var opened = false;
        try
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            IDbContextTransaction transaction = await context.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            opened = true;
            return new Transaction(context, transaction, ownerUserId, agentId, category);
        }
        catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
        {
            throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
        }
        finally
        {
            if (!opened)
            {
                await context.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async Task<BudgetLedgerState?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidKey(ownerUserId, agentId) || !Enum.IsDefined(category))
        {
            return null;
        }

        try
        {
            await using var context = new AgentControlDbContext(_options);
            BudgetPartitionRow? partition = await context.BudgetPartitions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.OwnerUserId == ownerUserId
                        && row.AgentId == agentId
                        && row.Category == category.ToString(),
                    cancellationToken)
                .ConfigureAwait(false);
            if (partition is null)
            {
                return null;
            }

            List<BudgetReservationRow> reservations = await context.BudgetReservations
                .AsNoTracking()
                .Where(row => row.OwnerUserId == ownerUserId
                    && row.AgentId == agentId
                    && row.Category == category.ToString())
                .OrderBy(row => row.ReservationId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return Map(partition, reservations);
        }
        catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
        {
            throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
        }
    }

    private static BudgetLedgerState Map(
        BudgetPartitionRow partition,
        IReadOnlyList<BudgetReservationRow> reservations)
    {
        BudgetCategory category = ParseCategory(partition.Category);
        var mapped = new List<BudgetLedgerReservation>(reservations.Count);
        foreach (BudgetReservationRow row in reservations)
        {
            mapped.Add(MapReservation(row, category));
        }

        return new BudgetLedgerState(
            partition.OwnerUserId,
            partition.AgentId.ToString("D", CultureInfo.InvariantCulture),
            category,
            partition.LimitUnits,
            partition.SettledActualUnits,
            partition.ReservedUnits,
            partition.Version,
            mapped);
    }

    private static BudgetLedgerReservation MapReservation(BudgetReservationRow row, BudgetCategory stateCategory)
    {
        BudgetCategory category = ParseCategory(row.Category);
        if (category != stateCategory)
        {
            throw new ExecutionLedgerStoreException("A persisted reservation has an inconsistent category.");
        }

        ApprovalMode approvalMode = ParseApprovalMode(row.ApprovalMode);
        ReservationState state = ParseState(row.State);
        ResourceScope scope = ParseScope(row.ScopeKind, row.ScopeId, row.ScopePath);
        var request = new AuthorizationRequest(
            row.RequestId,
            row.OwnerUserId,
            row.AgentId.ToString("D", CultureInfo.InvariantCulture),
            row.Capability,
            row.Operation,
            row.Purpose,
            scope,
            approvalMode,
            row.PolicyVersion,
            category,
            null,
            row.GrantId);
        return new BudgetLedgerReservation(
            row.ReservationId,
            row.AuthorizationTicketId,
            row.GrantId,
            request,
            row.ReservedUnits,
            row.CreatedAt,
            row.ExpiresAt,
            row.IdempotencyKey,
            state,
            row.ActualUnits,
            row.SettledAt,
            row.ExecutionStarted,
            row.ExecutionStartedAt,
            row.PermitId,
            row.InputPriceUnitsPerMillionTokens is null || row.OutputPriceUnitsPerMillionTokens is null
                ? null
                : new BudgetPriceSnapshot(
                    row.InputPriceUnitsPerMillionTokens.Value,
                    row.OutputPriceUnitsPerMillionTokens.Value));
    }

    private static bool IsValidKey(string ownerUserId, Guid agentId) =>
        !string.IsNullOrWhiteSpace(ownerUserId)
        && ownerUserId.Length <= 128
        && agentId != Guid.Empty;

    private static BudgetCategory ParseCategory(string value) =>
        Enum.TryParse(value, ignoreCase: false, out BudgetCategory category) && Enum.IsDefined(category)
            ? category
            : throw new ExecutionLedgerStoreException("A persisted budget category is invalid.");

    private static ApprovalMode ParseApprovalMode(string value) =>
        Enum.TryParse(value, ignoreCase: false, out ApprovalMode mode) && Enum.IsDefined(mode)
            ? mode
            : throw new ExecutionLedgerStoreException("A persisted approval mode is invalid.");

    private static ReservationState ParseState(string value) =>
        Enum.TryParse(value, ignoreCase: false, out ReservationState state) && Enum.IsDefined(state)
            ? state
            : throw new ExecutionLedgerStoreException("A persisted reservation state is invalid.");

    private static ResourceScope ParseScope(string kind, string? scopeId, string? path)
    {
        switch (kind)
        {
            case "global" when scopeId is null && path is null:
                return ResourceScope.Global;
            case "scope" when ResourceScope.TryForScope(scopeId, out ResourceScope? scope):
                return scope!;
            case "exact" when ResourceScope.TryExact(scopeId, path, out ResourceScope? exact):
                return exact!;
            case "prefix" when ResourceScope.TryPrefix(scopeId, path, out ResourceScope? prefix):
                return prefix!;
            default:
                throw new ExecutionLedgerStoreException("A persisted reservation scope is invalid.");
        }
    }

    private sealed record PartitionCounters(
        long LimitUnits,
        long SettledActualUnits,
        long ReservedUnits,
        long Version);

    private sealed record ReservationKey(string OwnerUserId, Guid AgentId, string Category);

    private sealed class Transaction : IExecutionLedgerTransaction
    {
        private const string LockAgentSql = """
            SELECT a.status, b.limit_units, a.model_provider, a.model_id, a.secret_key_name
            FROM sereinwhile.agent_instance AS a
            LEFT JOIN sereinwhile.agent_budget_allocation AS b
              ON b.owner_user_id = a.owner_user_id
             AND b.agent_id = a.agent_id
             AND b.category = @c
            WHERE a.owner_user_id = @o AND a.agent_id = @a
            FOR UPDATE OF a
            """;

        private const string CreatePartitionSql = """
            INSERT INTO sereinwhile.budget_partition
                (owner_user_id, agent_id, category, limit_units, settled_actual_units, reserved_units, version)
            SELECT owner_user_id, agent_id, category, limit_units, 0, 0, 1
            FROM sereinwhile.agent_budget_allocation
            WHERE owner_user_id = @o AND agent_id = @a AND category = @c
            ON CONFLICT (owner_user_id, agent_id, category) DO NOTHING
            """;

        private const string LockPartitionSql = """
            SELECT limit_units, settled_actual_units, reserved_units, version
            FROM sereinwhile.budget_partition
            WHERE owner_user_id = @o AND agent_id = @a AND category = @c
            FOR UPDATE
            """;

        private const string SelectReservationsSql = """
            SELECT reservation_id, owner_user_id, agent_id, category, authorization_ticket_id,
                   grant_id, request_id, capability, operation, purpose, scope_kind, scope_id,
                   scope_path, approval_mode, policy_version, reserved_units, actual_units, state,
                   execution_started, execution_started_at, permit_id, created_at, expires_at,
                   settled_at, idempotency_key, input_price_units_per_million_tokens,
                   output_price_units_per_million_tokens
            FROM sereinwhile.budget_reservation
            WHERE owner_user_id = @o AND agent_id = @a AND category = @c
            ORDER BY reservation_id
            """;

        private const string InsertReservationSql = """
            INSERT INTO sereinwhile.budget_reservation
                (reservation_id, owner_user_id, agent_id, category, authorization_ticket_id, grant_id,
                 request_id, capability, operation, purpose, scope_kind, scope_id, scope_path,
                 approval_mode, policy_version, reserved_units, actual_units, state, execution_started,
                 execution_started_at, permit_id, created_at, expires_at, settled_at, idempotency_key,
                 input_price_units_per_million_tokens, output_price_units_per_million_tokens)
            VALUES
                (@id, @o, @a, @c, @ticket, @grant, @request, @capability, @operation, @purpose,
                 @scopeKind, @scopeId, @scopePath, @approvalMode, @policyVersion, @reserved, @actual,
                 @state, @started, @startedAt, @permit, @created, @expires, @settled, @idempotency,
                 @inputPrice, @outputPrice)
            ON CONFLICT DO NOTHING
            """;

        private const string UpdatePartitionSql = """
            UPDATE sereinwhile.budget_partition
            SET settled_actual_units = @settled, reserved_units = @reserved, version = @version
            WHERE owner_user_id = @o AND agent_id = @a AND category = @c
            """;

        private const string SelectReservationKeySql = """
            SELECT owner_user_id, agent_id, category
            FROM sereinwhile.budget_reservation
            WHERE reservation_id = @id
            """;

        private const string LockReservationSql = """
            SELECT reservation_id, owner_user_id, agent_id, category, authorization_ticket_id,
                   grant_id, request_id, capability, operation, purpose, scope_kind, scope_id,
                   scope_path, approval_mode, policy_version, reserved_units, actual_units, state,
                   execution_started, execution_started_at, permit_id, created_at, expires_at,
                   settled_at, idempotency_key, input_price_units_per_million_tokens,
                   output_price_units_per_million_tokens
            FROM sereinwhile.budget_reservation
            WHERE reservation_id = @id
            FOR UPDATE
            """;

        private const string UpdateReservationSettledSql = """
            UPDATE sereinwhile.budget_reservation
            SET state = 'Settled', actual_units = @actual, settled_at = @settled
            WHERE reservation_id = @id
            """;

        private const string SelectUsageReceiptSql = """
            SELECT r.reservation_id, r.input_tokens, r.output_tokens, r.actual_units, r.recorded_at
            FROM sereinwhile.budget_usage_receipt AS r
            JOIN sereinwhile.budget_reservation AS b ON b.reservation_id = r.reservation_id
            WHERE r.reservation_id = @id
              AND b.owner_user_id = @o
              AND b.agent_id = @a
              AND b.category = @c
            """;

        private const string InsertUsageReceiptSql = """
            INSERT INTO sereinwhile.budget_usage_receipt
                (reservation_id, input_tokens, output_tokens, actual_units, recorded_at)
            VALUES (@id, @input, @output, @actual, @recorded)
            ON CONFLICT (reservation_id) DO NOTHING
            """;

        private readonly AgentControlDbContext _context;
        private readonly IDbContextTransaction _transaction;
        private readonly string _ownerUserId;
        private readonly Guid _agentId;
        private readonly string _category;
        private bool _completed;

        public Transaction(
            AgentControlDbContext context,
            IDbContextTransaction transaction,
            string ownerUserId,
            Guid agentId,
            BudgetCategory category)
        {
            _context = context;
            _transaction = transaction;
            _ownerUserId = ownerUserId;
            _agentId = agentId;
            _category = category.ToString();
        }

        public async Task<LedgerAgentGate> LockAgentAsync(CancellationToken cancellationToken = default)
        {
            DbCommand command = CreateCommand(LockAgentSql);
            try
            {
                AddParameter(command, "o", _ownerUserId);
                AddParameter(command, "a", _agentId);
                AddParameter(command, "c", _category);
                await using DbDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return new LedgerAgentGate(false, AgentStatus.Paused, null, null);
                }

                if (!Enum.TryParse(reader.GetString(0), ignoreCase: false, out AgentStatus status)
                    || !Enum.IsDefined(status))
                {
                    throw new ExecutionLedgerStoreException("A persisted Agent status is invalid.");
                }

                long? limit = reader.IsDBNull(1) ? null : reader.GetInt64(1);
                var model = new AgentModelConfiguration(
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4));
                return new LedgerAgentGate(true, status, limit, model);
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
            finally
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }

        public async Task<BudgetLedgerState> LoadOrCreatePartitionAsync(
            long allocationLimitUnits,
            CancellationToken cancellationToken = default)
        {
            try
            {
                DbCommand create = CreateCommand(CreatePartitionSql);
                try
                {
                    AddParameter(create, "o", _ownerUserId);
                    AddParameter(create, "a", _agentId);
                    AddParameter(create, "c", _category);
                    await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await create.DisposeAsync().ConfigureAwait(false);
                }

                PartitionCounters counters = await LockPartitionAsync(cancellationToken).ConfigureAwait(false);
                if (counters.LimitUnits != allocationLimitUnits)
                {
                    throw new ExecutionLedgerStoreException(
                        "The durable budget limit does not match the persisted allocation.");
                }

                List<BudgetReservationRow> reservations = await ReadReservationsAsync(cancellationToken)
                    .ConfigureAwait(false);
                return new BudgetLedgerState(
                    _ownerUserId,
                    _agentId.ToString("D", CultureInfo.InvariantCulture),
                    ParseCategory(_category),
                    counters.LimitUnits,
                    counters.SettledActualUnits,
                    counters.ReservedUnits,
                    counters.Version,
                    reservations.Select(row => MapReservation(row, ParseCategory(_category))).ToArray());
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task<LedgerReservationOutcome> SaveReservationAsync(
            BudgetLedgerState state,
            BudgetLedgerReservation reservation,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(reservation);
            string agentText = _agentId.ToString("D", CultureInfo.InvariantCulture);
            if (!string.Equals(state.OwnerUserId, _ownerUserId, StringComparison.Ordinal)
                || state.AgentId != agentText
                || state.Category != ParseCategory(_category)
                || reservation.ReservedUnits <= 0
                || reservation.State != ReservationState.Active
                || !reservation.ExecutionStarted
                || !string.Equals(reservation.Request.OwnerUserId, _ownerUserId, StringComparison.Ordinal)
                || !string.Equals(reservation.Request.AgentId, agentText, StringComparison.Ordinal)
                || reservation.Request.BudgetCategory != state.Category
                || reservation.Price is null
                || !state.Reservations.Any(item => string.Equals(
                    item.ReservationId,
                    reservation.ReservationId,
                    StringComparison.Ordinal)))
            {
                return new LedgerReservationOutcome(false, PolicyErrorCode.InvalidRequest, false);
            }

            long nextVersion;
            try
            {
                nextVersion = checked(state.Version + 1);
            }
            catch (OverflowException)
            {
                return new LedgerReservationOutcome(false, PolicyErrorCode.AmountOverflow, false);
            }

            try
            {
                DbCommand insert = CreateCommand(InsertReservationSql);
                try
                {
                    AuthorizationRequest request = reservation.Request;
                    AddParameter(insert, "id", reservation.ReservationId);
                    AddParameter(insert, "o", _ownerUserId);
                    AddParameter(insert, "a", _agentId);
                    AddParameter(insert, "c", _category);
                    AddParameter(insert, "ticket", reservation.AuthorizationTicketId);
                    AddParameter(insert, "grant", reservation.GrantId);
                    AddParameter(insert, "request", request.RequestId);
                    AddParameter(insert, "capability", request.Capability);
                    AddParameter(insert, "operation", request.Operation);
                    AddParameter(insert, "purpose", request.Purpose);
                    AddParameter(insert, "scopeKind", ScopeKindText(request.Scope.Kind));
                    AddParameter(insert, "scopeId", request.Scope.ScopeId);
                    AddParameter(insert, "scopePath", request.Scope.Path);
                    AddParameter(insert, "approvalMode", request.ApprovalMode.ToString());
                    AddParameter(insert, "policyVersion", request.PolicyVersion);
                    AddParameter(insert, "reserved", reservation.ReservedUnits);
                    AddParameter(insert, "actual", reservation.ActualUnits);
                    AddParameter(insert, "state", reservation.State.ToString());
                    AddParameter(insert, "started", reservation.ExecutionStarted);
                    AddParameter(insert, "startedAt", reservation.ExecutionStartedAt);
                    AddParameter(insert, "permit", reservation.PermitId);
                    AddParameter(insert, "created", reservation.CreatedAt);
                    AddParameter(insert, "expires", reservation.ExpiresAt);
                    AddParameter(insert, "settled", reservation.SettledAt);
                    AddParameter(insert, "idempotency", reservation.IdempotencyKey);
                    AddParameter(insert, "inputPrice", reservation.Price!.InputUnitsPerMillionTokens);
                    AddParameter(insert, "outputPrice", reservation.Price.OutputUnitsPerMillionTokens);
                    int inserted = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    if (inserted != 1)
                    {
                        return new LedgerReservationOutcome(false, PolicyErrorCode.IdempotencyConflict, false);
                    }
                }
                finally
                {
                    await insert.DisposeAsync().ConfigureAwait(false);
                }

                DbCommand update = CreateCommand(UpdatePartitionSql);
                try
                {
                    AddParameter(update, "settled", state.SettledActualUnits);
                    AddParameter(update, "reserved", state.ReservedUnits);
                    AddParameter(update, "version", nextVersion);
                    AddParameter(update, "o", _ownerUserId);
                    AddParameter(update, "a", _agentId);
                    AddParameter(update, "c", _category);
                    int updated = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    if (updated != 1)
                    {
                        return new LedgerReservationOutcome(false, PolicyErrorCode.IdempotencyConflict, false);
                    }
                }
                finally
                {
                    await update.DisposeAsync().ConfigureAwait(false);
                }

                return new LedgerReservationOutcome(true, PolicyErrorCode.None, false);
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task<BudgetLedgerState?> LockReservationAsync(
            string reservationId,
            CancellationToken cancellationToken = default)
        {
            ReservationKey? key = await ReadReservationKeyAsync(reservationId, cancellationToken)
                .ConfigureAwait(false);
            if (key is null)
            {
                return null;
            }

            if (!string.Equals(key.OwnerUserId, _ownerUserId, StringComparison.Ordinal)
                || key.AgentId != _agentId
                || !string.Equals(key.Category, _category, StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                PartitionCounters counters = await LockPartitionAsync(cancellationToken).ConfigureAwait(false);
                List<BudgetReservationRow> reservations = await ReadReservationsAsync(cancellationToken)
                    .ConfigureAwait(false);
                return new BudgetLedgerState(
                    _ownerUserId,
                    _agentId.ToString("D", CultureInfo.InvariantCulture),
                    ParseCategory(_category),
                    counters.LimitUnits,
                    counters.SettledActualUnits,
                    counters.ReservedUnits,
                    counters.Version,
                    reservations.Select(row => MapReservation(row, ParseCategory(_category))).ToArray());
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task<LedgerUsageReceipt?> ReadUsageReceiptAsync(
            string reservationId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(reservationId) || reservationId.Length > 128)
            {
                return null;
            }

            try
            {
                DbCommand command = CreateCommand(SelectUsageReceiptSql);
                try
                {
                    AddParameter(command, "id", reservationId);
                    AddParameter(command, "o", _ownerUserId);
                    AddParameter(command, "a", _agentId);
                    AddParameter(command, "c", _category);
                    await using DbDataReader reader = await command
                        .ExecuteReaderAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return null;
                    }

                    return new LedgerUsageReceipt(
                        reader.GetString(0),
                        reader.GetInt32(1),
                        reader.GetInt32(2),
                        reader.GetInt64(3),
                        reader.GetFieldValue<DateTimeOffset>(4));
                }
                finally
                {
                    await command.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task<LedgerUsageReceiptOutcome> SaveUsageReceiptAsync(
            LedgerUsageReceipt receipt,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(receipt);
            if (string.IsNullOrWhiteSpace(receipt.ReservationId)
                || receipt.ReservationId.Length > 128
                || receipt.InputTokens < 0
                || receipt.OutputTokens < 0
                || receipt.ActualUnits < 0)
            {
                return new LedgerUsageReceiptOutcome(false, PolicyErrorCode.InvalidRequest, false);
            }

            try
            {
                BudgetReservationRow? reservation = await LockReservationRowAsync(
                    receipt.ReservationId,
                    cancellationToken).ConfigureAwait(false);
                if (reservation is null
                    || !string.Equals(reservation.OwnerUserId, _ownerUserId, StringComparison.Ordinal)
                    || reservation.AgentId != _agentId
                    || !string.Equals(reservation.Category, _category, StringComparison.Ordinal))
                {
                    return new LedgerUsageReceiptOutcome(false, PolicyErrorCode.ReservationNotFound, false);
                }

                if (!reservation.ExecutionStarted)
                {
                    return new LedgerUsageReceiptOutcome(false, PolicyErrorCode.ExecutionNotStarted, false);
                }

                LedgerUsageReceipt? existing = await ReadUsageReceiptAsync(
                    receipt.ReservationId,
                    cancellationToken).ConfigureAwait(false);
                if (existing is not null)
                {
                    return Matches(existing, receipt)
                        ? new LedgerUsageReceiptOutcome(true, PolicyErrorCode.None, true)
                        : new LedgerUsageReceiptOutcome(false, PolicyErrorCode.SettlementConflict, false);
                }

                DbCommand insert = CreateCommand(InsertUsageReceiptSql);
                try
                {
                    AddParameter(insert, "id", receipt.ReservationId);
                    AddParameter(insert, "input", receipt.InputTokens);
                    AddParameter(insert, "output", receipt.OutputTokens);
                    AddParameter(insert, "actual", receipt.ActualUnits);
                    AddParameter(insert, "recorded", receipt.RecordedAt);
                    int inserted = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    if (inserted != 1)
                    {
                        existing = await ReadUsageReceiptAsync(receipt.ReservationId, cancellationToken)
                            .ConfigureAwait(false);
                        return existing is not null && Matches(existing, receipt)
                            ? new LedgerUsageReceiptOutcome(true, PolicyErrorCode.None, true)
                            : new LedgerUsageReceiptOutcome(false, PolicyErrorCode.SettlementConflict, false);
                    }
                }
                finally
                {
                    await insert.DisposeAsync().ConfigureAwait(false);
                }

                return new LedgerUsageReceiptOutcome(true, PolicyErrorCode.None, false);
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task<LedgerSettlementOutcome> SettleAsync(
            string reservationId,
            long actualUnits,
            CancellationToken cancellationToken = default)
        {
            if (actualUnits < 0)
            {
                return new LedgerSettlementOutcome(false, PolicyErrorCode.InvalidRequest, null, false);
            }

            ReservationKey? key = await ReadReservationKeyAsync(reservationId, cancellationToken)
                .ConfigureAwait(false);
            if (key is null)
            {
                return new LedgerSettlementOutcome(false, PolicyErrorCode.ReservationNotFound, null, false);
            }

            if (!string.Equals(key.OwnerUserId, _ownerUserId, StringComparison.Ordinal)
                || key.AgentId != _agentId
                || !string.Equals(key.Category, _category, StringComparison.Ordinal))
            {
                return new LedgerSettlementOutcome(false, PolicyErrorCode.ReservationNotFound, null, false);
            }

            try
            {
                PartitionCounters counters = await LockPartitionAsync(cancellationToken).ConfigureAwait(false);
                BudgetReservationRow? reservation = await LockReservationRowAsync(reservationId, cancellationToken)
                    .ConfigureAwait(false);
                if (reservation is null)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.ReservationNotFound, null, false);
                }

                ReservationState state = ParseState(reservation.State);
                if (state == ReservationState.Settled)
                {
                    if (reservation.ActualUnits == actualUnits)
                    {
                        return new LedgerSettlementOutcome(
                            true,
                            PolicyErrorCode.None,
                            BuildSettlement(
                                reservationId,
                                reservation.ReservedUnits,
                                actualUnits,
                                reservation.SettledAt ?? DateTimeOffset.UtcNow,
                                wasIdempotent: true),
                            true);
                    }

                    return new LedgerSettlementOutcome(false, PolicyErrorCode.SettlementConflict, null, false);
                }

                if (state == ReservationState.Released)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.ReservationNotActive, null, false);
                }

                if (state == ReservationState.Expired)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.ReservationExpired, null, false);
                }

                if (!reservation.ExecutionStarted)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.ExecutionNotStarted, null, false);
                }

                long nextSettled;
                long nextReserved;
                long nextVersion;
                try
                {
                    nextSettled = checked(counters.SettledActualUnits + actualUnits);
                    nextReserved = checked(counters.ReservedUnits - reservation.ReservedUnits);
                    nextVersion = checked(counters.Version + 1);
                }
                catch (OverflowException)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.AmountOverflow, null, false);
                }

                if (nextReserved < 0
                    || nextSettled > counters.LimitUnits - nextReserved)
                {
                    return new LedgerSettlementOutcome(false, PolicyErrorCode.BudgetInsufficient, null, false);
                }

                DateTimeOffset settledAt = DateTimeOffset.UtcNow;
                DbCommand updatePartition = CreateCommand(UpdatePartitionSql);
                try
                {
                    AddParameter(updatePartition, "settled", nextSettled);
                    AddParameter(updatePartition, "reserved", nextReserved);
                    AddParameter(updatePartition, "version", nextVersion);
                    AddParameter(updatePartition, "o", _ownerUserId);
                    AddParameter(updatePartition, "a", _agentId);
                    AddParameter(updatePartition, "c", _category);
                    await updatePartition.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await updatePartition.DisposeAsync().ConfigureAwait(false);
                }

                DbCommand updateReservation = CreateCommand(UpdateReservationSettledSql);
                try
                {
                    AddParameter(updateReservation, "actual", actualUnits);
                    AddParameter(updateReservation, "settled", settledAt);
                    AddParameter(updateReservation, "id", reservationId);
                    await updateReservation.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await updateReservation.DisposeAsync().ConfigureAwait(false);
                }

                return new LedgerSettlementOutcome(
                    true,
                    PolicyErrorCode.None,
                    BuildSettlement(
                        reservationId,
                        reservation.ReservedUnits,
                        actualUnits,
                        settledAt,
                        wasIdempotent: false),
                    false);
            }
            catch (Exception exception) when (AgentControlStore.IsStoreUnavailable(exception))
            {
                throw new ExecutionLedgerStoreException("The budget ledger is unavailable.", exception);
            }
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (_completed)
            {
                return;
            }

            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            _completed = true;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_completed)
                {
                    await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                await _transaction.DisposeAsync().ConfigureAwait(false);
                await _context.DisposeAsync().ConfigureAwait(false);
            }
        }

        private async Task<PartitionCounters> LockPartitionAsync(CancellationToken cancellationToken)
        {
            DbCommand command = CreateCommand(LockPartitionSql);
            try
            {
                AddParameter(command, "o", _ownerUserId);
                AddParameter(command, "a", _agentId);
                AddParameter(command, "c", _category);
                await using DbDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new ExecutionLedgerStoreException("The budget partition is missing.");
                }

                return new PartitionCounters(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3));
            }
            finally
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }

        private async Task<List<BudgetReservationRow>> ReadReservationsAsync(CancellationToken cancellationToken)
        {
            DbCommand command = CreateCommand(SelectReservationsSql);
            try
            {
                AddParameter(command, "o", _ownerUserId);
                AddParameter(command, "a", _agentId);
                AddParameter(command, "c", _category);
                await using DbDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                var rows = new List<BudgetReservationRow>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(ReadReservationRow(reader));
                }

                return rows;
            }
            finally
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }

        private async Task<ReservationKey?> ReadReservationKeyAsync(
            string reservationId,
            CancellationToken cancellationToken)
        {
            DbCommand command = CreateCommand(SelectReservationKeySql);
            try
            {
                AddParameter(command, "id", reservationId);
                await using DbDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                return new ReservationKey(
                    reader.GetString(0),
                    reader.GetGuid(1),
                    reader.GetString(2));
            }
            finally
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }

        private async Task<BudgetReservationRow?> LockReservationRowAsync(
            string reservationId,
            CancellationToken cancellationToken)
        {
            DbCommand command = CreateCommand(LockReservationSql);
            try
            {
                AddParameter(command, "id", reservationId);
                await using DbDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    ? ReadReservationRow(reader)
                    : null;
            }
            finally
            {
                await command.DisposeAsync().ConfigureAwait(false);
            }
        }

        private DbCommand CreateCommand(string sql)
        {
            DbCommand command = _context.Database.GetDbConnection().CreateCommand();
            command.Transaction = _transaction.GetDbTransaction();
            command.CommandText = sql;
            command.CommandTimeout = 30;
            return command;
        }

        private static void AddParameter(DbCommand command, string name, object? value)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        private static BudgetReservationRow ReadReservationRow(DbDataReader reader) => new()
        {
            ReservationId = reader.GetString(0),
            OwnerUserId = reader.GetString(1),
            AgentId = reader.GetGuid(2),
            Category = reader.GetString(3),
            AuthorizationTicketId = reader.GetString(4),
            GrantId = reader.GetString(5),
            RequestId = reader.GetString(6),
            Capability = reader.GetString(7),
            Operation = reader.GetString(8),
            Purpose = reader.GetString(9),
            ScopeKind = reader.GetString(10),
            ScopeId = reader.IsDBNull(11) ? null : reader.GetString(11),
            ScopePath = reader.IsDBNull(12) ? null : reader.GetString(12),
            ApprovalMode = reader.GetString(13),
            PolicyVersion = reader.GetInt32(14),
            ReservedUnits = reader.GetInt64(15),
            ActualUnits = reader.IsDBNull(16) ? null : reader.GetInt64(16),
            State = reader.GetString(17),
            ExecutionStarted = reader.GetBoolean(18),
            ExecutionStartedAt = reader.IsDBNull(19)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(19),
            PermitId = reader.IsDBNull(20) ? null : reader.GetString(20),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(21),
            ExpiresAt = reader.GetFieldValue<DateTimeOffset>(22),
            SettledAt = reader.IsDBNull(23)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(23),
            IdempotencyKey = reader.GetString(24),
            InputPriceUnitsPerMillionTokens = reader.IsDBNull(25) ? null : reader.GetInt64(25),
            OutputPriceUnitsPerMillionTokens = reader.IsDBNull(26) ? null : reader.GetInt64(26),
        };

        private static BudgetSettlement BuildSettlement(
            string reservationId,
            long reservedUnits,
            long actualUnits,
            DateTimeOffset settledAt,
            bool wasIdempotent) => new(
                reservationId,
                reservedUnits,
                actualUnits,
                reservedUnits > actualUnits ? reservedUnits - actualUnits : 0,
                actualUnits > reservedUnits ? actualUnits - reservedUnits : 0,
                wasIdempotent,
                settledAt);

        private static bool Matches(LedgerUsageReceipt stored, LedgerUsageReceipt candidate) =>
            string.Equals(stored.ReservationId, candidate.ReservationId, StringComparison.Ordinal)
            && stored.InputTokens == candidate.InputTokens
            && stored.OutputTokens == candidate.OutputTokens
            && stored.ActualUnits == candidate.ActualUnits;

        private static string ScopeKindText(ResourceScopeKind kind) => kind switch
        {
            ResourceScopeKind.Global => "global",
            ResourceScopeKind.Scope => "scope",
            ResourceScopeKind.Exact => "exact",
            ResourceScopeKind.Prefix => "prefix",
            _ => throw new ExecutionLedgerStoreException("An unsupported resource scope kind was supplied."),
        };
    }
}
