namespace Sereinwhile.Policy;

internal readonly record struct BudgetPartitionKey(
    string OwnerUserId,
    string AgentId,
    BudgetCategory Category);

internal readonly record struct ReservationIdempotencyKey(
    BudgetPartitionKey Partition,
    string Key);

internal sealed class PartitionState
{
    public PartitionState(BudgetPartitionKey key, long limitUnits, long version)
    {
        Key = key;
        LimitUnits = limitUnits;
        Version = version;
    }

    public BudgetPartitionKey Key { get; }

    public long LimitUnits { get; set; }

    public long SettledActualUnits { get; private set; }

    public long ReservedUnits { get; private set; }

    public long Version { get; set; }

    public long AvailableUnits => checked(LimitUnits - SettledActualUnits - ReservedUnits);

    public void AddReservation(long units) => ReservedUnits = checked(ReservedUnits + units);

    public void RemoveReservation(long units)
    {
        if (units < 0 || units > ReservedUnits)
        {
            throw new InvalidOperationException("A reservation removal exceeds the partition invariant.");
        }

        ReservedUnits -= units;
    }

    public void SetSettledActual(long units)
    {
        if (units < 0)
        {
            throw new InvalidOperationException("Settled actual units cannot be negative.");
        }

        SettledActualUnits = units;
    }

    public void Restore(long settledActualUnits, long reservedUnits, long version)
    {
        if (settledActualUnits < 0 || reservedUnits < 0 || version < 0)
        {
            throw new InvalidOperationException("Restored partition counters cannot be negative.");
        }

        if (settledActualUnits > LimitUnits - reservedUnits)
        {
            throw new InvalidOperationException("Restored partition counters exceed the hard limit.");
        }

        SettledActualUnits = settledActualUnits;
        ReservedUnits = reservedUnits;
        Version = version;
    }

    public BudgetSnapshot ToSnapshot() => new(
        Key.OwnerUserId,
        Key.AgentId,
        Key.Category,
        LimitUnits,
        SettledActualUnits,
        ReservedUnits,
        AvailableUnits,
        Version);
}

internal sealed class BudgetRecord
{
    public BudgetRecord(
        string reservationId,
        string authorizationTicketId,
        string grantId,
        AuthorizationRequest request,
        long reservedUnits,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        string idempotencyKey)
    {
        ReservationId = reservationId;
        AuthorizationTicketId = authorizationTicketId;
        GrantId = grantId;
        Request = request;
        ReservedUnits = reservedUnits;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        IdempotencyKey = idempotencyKey;
    }

    public string ReservationId { get; }

    public string AuthorizationTicketId { get; }

    public string GrantId { get; }

    public AuthorizationRequest Request { get; }

    public long ReservedUnits { get; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset ExpiresAt { get; }

    public string IdempotencyKey { get; }

    public ReservationState State { get; set; } = ReservationState.Active;

    public long? ActualUnits { get; set; }

    public DateTimeOffset? SettledAt { get; set; }

    public bool ExecutionStarted { get; set; }

    public DateTimeOffset? ExecutionStartedAt { get; set; }

    public string? PermitId { get; set; }

    public BudgetReservation ToSnapshot() => new(
        ReservationId,
        AuthorizationTicketId,
        GrantId,
        Request.RequestId,
        Request.OwnerUserId,
        Request.AgentId,
        Request.BudgetCategory,
        ReservedUnits,
        CreatedAt,
        ExpiresAt,
        State,
        ActualUnits,
        ExecutionStarted,
        ExecutionStartedAt,
        IdempotencyKey);
}

internal sealed record ReserveOutcome(
    PolicyErrorCode ErrorCode,
    BudgetRecord? Record,
    bool WasIdempotent);

internal sealed record SettleOutcome(
    PolicyErrorCode ErrorCode,
    BudgetRecord? Record,
    BudgetSettlement? Settlement);

internal sealed record ReleaseOutcome(
    PolicyErrorCode ErrorCode,
    BudgetRecord? Record,
    bool WasIdempotent,
    long ReleasedUnits);

internal sealed record RecoverOutcome(
    int RecoveredReservations,
    int RetainedInFlightReservations,
    long ReleasedUnits);

internal sealed record RevokeReleaseOutcome(
    int ReleasedReservations,
    int InFlightReservations,
    long ReleasedUnits);

internal sealed record ConfigureOutcome(
    PolicyErrorCode ErrorCode,
    BudgetSnapshot? Snapshot);

/// <summary>
/// In-memory budget state for one policy instance. It is not durable and is not
/// thread-safe by itself; the policy owns the single gate that serializes every
/// method together with grants, tickets and revocation.
/// </summary>
/// <remarks>
/// The book is kept as one internal aggregate so partition, reservation and
/// idempotency invariants stay in one place. Concurrency is owned by the policy.
/// </remarks>
internal sealed class BudgetBook
{
    private readonly Dictionary<BudgetPartitionKey, PartitionState> _partitions = new();
    private readonly Dictionary<string, BudgetRecord> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<ReservationIdempotencyKey, string> _idempotency = new();

    public bool TryAddPartition(BudgetPartitionKey key, long limitUnits)
    {
        var partition = new PartitionState(key, limitUnits, version: 1);
        return _partitions.TryAdd(key, partition);
    }

    public bool TryGetPartition(BudgetPartitionKey key, out PartitionState? partition) =>
        _partitions.TryGetValue(key, out partition);

    public bool TryGetRecord(string reservationId, out BudgetRecord? record) =>
        _records.TryGetValue(reservationId, out record);

    public BudgetSnapshot? GetSnapshot(BudgetPartitionKey key) =>
        _partitions.TryGetValue(key, out PartitionState? partition)
            ? partition.ToSnapshot()
            : null;

    public ReserveOutcome? FindIdempotent(
        BudgetPartitionKey key,
        string idempotencyKey,
        string authorizationTicketId,
        long reservedUnits,
        DateTimeOffset now)
    {
        var mapping = new ReservationIdempotencyKey(key, idempotencyKey);
        if (!_idempotency.TryGetValue(mapping, out string? reservationId))
        {
            return null;
        }

        if (!_records.TryGetValue(reservationId, out BudgetRecord? record))
        {
            _idempotency.Remove(mapping);
            return null;
        }

        if (!string.Equals(record.AuthorizationTicketId, authorizationTicketId, StringComparison.Ordinal)
            || record.ReservedUnits != reservedUnits)
        {
            return new ReserveOutcome(PolicyErrorCode.IdempotencyConflict, record, WasIdempotent: true);
        }

        if (record.State == ReservationState.Active
            && !record.ExecutionStarted
            && record.ExpiresAt <= now)
        {
            MarkExpired(record);
            return new ReserveOutcome(PolicyErrorCode.ReservationExpired, record, WasIdempotent: true);
        }

        return record.State switch
        {
            ReservationState.Active => new ReserveOutcome(PolicyErrorCode.None, record, WasIdempotent: true),
            ReservationState.Expired => new ReserveOutcome(PolicyErrorCode.ReservationExpired, record, WasIdempotent: true),
            _ => new ReserveOutcome(PolicyErrorCode.ReservationNotActive, record, WasIdempotent: true),
        };
    }

    public ReserveOutcome Reserve(
        PartitionState partition,
        string reservationId,
        string authorizationTicketId,
        string grantId,
        AuthorizationRequest request,
        long reservedUnits,
        DateTimeOffset expiresAt,
        string idempotencyKey,
        DateTimeOffset now)
    {
        if (reservedUnits <= 0)
        {
            return new ReserveOutcome(PolicyErrorCode.AmountMustBePositive, null, WasIdempotent: false);
        }

        ReserveOutcome? existing = FindIdempotent(
            partition.Key,
            idempotencyKey,
            authorizationTicketId,
            reservedUnits,
            now);
        if (existing is not null)
        {
            return existing;
        }

        var idempotencyMapping = new ReservationIdempotencyKey(partition.Key, idempotencyKey);
        if (_records.ContainsKey(reservationId) || _idempotency.ContainsKey(idempotencyMapping))
        {
            return new ReserveOutcome(PolicyErrorCode.IdentifierConflict, null, WasIdempotent: false);
        }

        ReclaimExpiredNotStarted(partition, now);

        if (reservedUnits > partition.AvailableUnits)
        {
            return new ReserveOutcome(PolicyErrorCode.BudgetInsufficient, null, WasIdempotent: false);
        }

        var record = new BudgetRecord(
            reservationId,
            authorizationTicketId,
            grantId,
            request,
            reservedUnits,
            now,
            expiresAt,
            idempotencyKey);
        partition.AddReservation(reservedUnits);
        _records.Add(reservationId, record);
        _idempotency.Add(idempotencyMapping, reservationId);
        return new ReserveOutcome(PolicyErrorCode.None, record, WasIdempotent: false);
    }

    public SettleOutcome Settle(string reservationId, long actualUnits, DateTimeOffset now)
    {
        if (actualUnits < 0)
        {
            return new SettleOutcome(PolicyErrorCode.InvalidRequest, null, null);
        }

        if (!_records.TryGetValue(reservationId, out BudgetRecord? record))
        {
            return new SettleOutcome(PolicyErrorCode.ReservationNotFound, null, null);
        }

        if (record.State == ReservationState.Settled)
        {
            if (record.ActualUnits == actualUnits)
            {
                var settlement = BuildSettlement(record, record.SettledAt ?? now, wasIdempotent: true);
                return new SettleOutcome(PolicyErrorCode.None, record, settlement);
            }

            return new SettleOutcome(PolicyErrorCode.SettlementConflict, record, null);
        }

        if (record.State == ReservationState.Released)
        {
            return new SettleOutcome(PolicyErrorCode.ReservationNotActive, record, null);
        }

        if (record.State == ReservationState.Expired)
        {
            return new SettleOutcome(PolicyErrorCode.ReservationExpired, record, null);
        }

        if (!record.ExecutionStarted)
        {
            if (record.ExpiresAt <= now)
            {
                MarkExpired(record);
                return new SettleOutcome(PolicyErrorCode.ReservationExpired, record, null);
            }

            return new SettleOutcome(PolicyErrorCode.ExecutionNotStarted, record, null);
        }

        PartitionState partition = GetPartition(record);
        long additionalUnits = actualUnits > record.ReservedUnits
            ? actualUnits - record.ReservedUnits
            : 0;
        if (additionalUnits > partition.AvailableUnits)
        {
            return new SettleOutcome(PolicyErrorCode.BudgetInsufficient, record, null);
        }

        long nextSettledActual;
        try
        {
            nextSettledActual = checked(partition.SettledActualUnits + actualUnits);
        }
        catch (OverflowException)
        {
            return new SettleOutcome(PolicyErrorCode.AmountOverflow, record, null);
        }

        partition.RemoveReservation(record.ReservedUnits);
        partition.SetSettledActual(nextSettledActual);
        record.State = ReservationState.Settled;
        record.ActualUnits = actualUnits;
        record.SettledAt = now;
        return new SettleOutcome(
            PolicyErrorCode.None,
            record,
            BuildSettlement(record, now, wasIdempotent: false));
    }

    public ReleaseOutcome Release(string reservationId, DateTimeOffset now)
    {
        if (!_records.TryGetValue(reservationId, out BudgetRecord? record))
        {
            return new ReleaseOutcome(PolicyErrorCode.ReservationNotFound, null, WasIdempotent: false, 0);
        }

        if (record.State == ReservationState.Released)
        {
            return new ReleaseOutcome(PolicyErrorCode.None, record, WasIdempotent: true, 0);
        }

        if (record.State == ReservationState.Settled)
        {
            return new ReleaseOutcome(PolicyErrorCode.ReservationNotActive, record, WasIdempotent: false, 0);
        }

        if (record.State == ReservationState.Expired)
        {
            return new ReleaseOutcome(PolicyErrorCode.ReservationExpired, record, WasIdempotent: false, 0);
        }

        if (record.ExecutionStarted)
        {
            return new ReleaseOutcome(PolicyErrorCode.ReservationInFlight, record, WasIdempotent: false, 0);
        }

        if (record.ExpiresAt <= now)
        {
            MarkExpired(record);
            return new ReleaseOutcome(PolicyErrorCode.ReservationExpired, record, WasIdempotent: false, 0);
        }

        long releasedUnits = record.ReservedUnits;
        ReleaseRecord(record, ReservationState.Released);
        return new ReleaseOutcome(PolicyErrorCode.None, record, WasIdempotent: false, releasedUnits);
    }

    public bool ReleaseBeforeExecution(BudgetRecord record)
    {
        if (record.State != ReservationState.Active || record.ExecutionStarted)
        {
            return false;
        }

        ReleaseRecord(record, ReservationState.Released);
        return true;
    }

    public void MarkExecutionStarted(BudgetRecord record, DateTimeOffset now, string permitId)
    {
        if (record.State != ReservationState.Active || record.ExecutionStarted)
        {
            throw new InvalidOperationException("Only an active, not-yet-started reservation can begin execution.");
        }

        record.ExecutionStarted = true;
        record.ExecutionStartedAt = now;
        record.PermitId = permitId;
    }

    public RecoverOutcome RecoverExpired(DateTimeOffset now)
    {
        int recovered = 0;
        int retained = 0;
        long released = 0;
        foreach (BudgetRecord record in _records.Values)
        {
            if (record.State != ReservationState.Active || record.ExpiresAt > now)
            {
                continue;
            }

            if (record.ExecutionStarted)
            {
                retained++;
                continue;
            }

            released = SaturatingAdd(released, record.ReservedUnits);
            MarkExpired(record);
            recovered++;
        }

        return new RecoverOutcome(recovered, retained, released);
    }

    public RevokeReleaseOutcome ReleaseActiveForGrant(string grantId)
    {
        int released = 0;
        int inFlight = 0;
        long units = 0;
        foreach (BudgetRecord record in _records.Values)
        {
            if (record.State != ReservationState.Active
                || !string.Equals(record.GrantId, grantId, StringComparison.Ordinal))
            {
                continue;
            }

            if (record.ExecutionStarted)
            {
                inFlight++;
                continue;
            }

            units = SaturatingAdd(units, record.ReservedUnits);
            ReleaseRecord(record, ReservationState.Released);
            released++;
        }

        return new RevokeReleaseOutcome(released, inFlight, units);
    }

    public ConfigureOutcome Configure(
        BudgetPartitionKey key,
        long limitUnits,
        long expectedVersion)
    {
        if (_partitions.TryGetValue(key, out PartitionState? partition))
        {
            if (partition.Version != expectedVersion)
            {
                return new ConfigureOutcome(PolicyErrorCode.BudgetVersionMismatch, partition.ToSnapshot());
            }

            long committed = checked(partition.SettledActualUnits + partition.ReservedUnits);
            if (limitUnits < committed)
            {
                return new ConfigureOutcome(PolicyErrorCode.BudgetLimitBelowCommitted, partition.ToSnapshot());
            }

            // Resolve the fallible version before mutating the limit so a
            // version overflow cannot leave a partially updated partition.
            long nextVersion = checked(partition.Version + 1);
            partition.LimitUnits = limitUnits;
            partition.Version = nextVersion;
            return new ConfigureOutcome(PolicyErrorCode.None, partition.ToSnapshot());
        }

        if (expectedVersion != 0)
        {
            return new ConfigureOutcome(PolicyErrorCode.BudgetVersionMismatch, null);
        }

        var created = new PartitionState(key, limitUnits, version: 1);
        _partitions.Add(key, created);
        return new ConfigureOutcome(PolicyErrorCode.None, created.ToSnapshot());
    }

    /// <summary>
    /// Restores the counters of an existing partition. The caller has already
    /// validated the durable snapshot and the allocation limit.
    /// </summary>
    public void RestorePartition(
        PartitionState partition,
        long settledActualUnits,
        long reservedUnits,
        long version) =>
        partition.Restore(settledActualUnits, reservedUnits, version);

    /// <summary>
    /// Restores one reservation and its idempotency binding. The caller has
    /// validated that the reservation belongs to the partition and that active
    /// reservations sum to the restored reserved units.
    /// </summary>
    public bool TryRestoreRecord(BudgetRecord record)
    {
        var partitionKey = new BudgetPartitionKey(
            record.Request.OwnerUserId,
            record.Request.AgentId,
            record.Request.BudgetCategory);
        var idempotencyKey = new ReservationIdempotencyKey(partitionKey, record.IdempotencyKey);
        if (_records.ContainsKey(record.ReservationId) || _idempotency.ContainsKey(idempotencyKey))
        {
            return false;
        }

        _records.Add(record.ReservationId, record);
        _idempotency.Add(idempotencyKey, record.ReservationId);
        return true;
    }

    /// <summary>
    /// Exports one partition and its reservations for durable persistence. The
    /// approval reference is deliberately omitted.
    /// </summary>
    public BudgetLedgerState Export(BudgetPartitionKey key, PartitionState partition)
    {
        var reservations = new List<BudgetLedgerReservation>();
        foreach (BudgetRecord record in _records.Values)
        {
            if (!string.Equals(record.Request.OwnerUserId, key.OwnerUserId, StringComparison.Ordinal)
                || !string.Equals(record.Request.AgentId, key.AgentId, StringComparison.Ordinal)
                || record.Request.BudgetCategory != key.Category)
            {
                continue;
            }

            reservations.Add(new BudgetLedgerReservation(
                record.ReservationId,
                record.AuthorizationTicketId,
                record.GrantId,
                record.Request with { ApprovalReference = null },
                record.ReservedUnits,
                record.CreatedAt,
                record.ExpiresAt,
                record.IdempotencyKey,
                record.State,
                record.ActualUnits,
                record.SettledAt,
                record.ExecutionStarted,
                record.ExecutionStartedAt,
                record.PermitId));
        }

        reservations.Sort((left, right) => string.CompareOrdinal(left.ReservationId, right.ReservationId));
        return new BudgetLedgerState(
            key.OwnerUserId,
            key.AgentId,
            key.Category,
            partition.LimitUnits,
            partition.SettledActualUnits,
            partition.ReservedUnits,
            partition.Version,
            reservations);
    }

    private void ReclaimExpiredNotStarted(PartitionState partition, DateTimeOffset now)
    {
        foreach (BudgetRecord record in _records.Values)
        {
            if (record.State != ReservationState.Active
                || record.ExecutionStarted
                || record.ExpiresAt > now
                || record.Request.BudgetCategory != partition.Key.Category
                || !string.Equals(record.Request.OwnerUserId, partition.Key.OwnerUserId, StringComparison.Ordinal)
                || !string.Equals(record.Request.AgentId, partition.Key.AgentId, StringComparison.Ordinal))
            {
                continue;
            }

            MarkExpired(record);
        }
    }

    private PartitionState GetPartition(BudgetRecord record)
    {
        var key = new BudgetPartitionKey(
            record.Request.OwnerUserId,
            record.Request.AgentId,
            record.Request.BudgetCategory);
        if (!_partitions.TryGetValue(key, out PartitionState? partition))
        {
            throw new InvalidOperationException("A reservation references a missing budget partition.");
        }

        return partition;
    }

    private void MarkExpired(BudgetRecord record)
    {
        if (record.State != ReservationState.Active)
        {
            return;
        }

        if (record.ExecutionStarted)
        {
            throw new InvalidOperationException("An in-flight reservation cannot be expired or released automatically.");
        }

        ReleaseRecord(record, ReservationState.Expired);
    }

    private void ReleaseRecord(BudgetRecord record, ReservationState state)
    {
        GetPartition(record).RemoveReservation(record.ReservedUnits);
        record.State = state;
    }

    private static BudgetSettlement BuildSettlement(
        BudgetRecord record,
        DateTimeOffset settledAt,
        bool wasIdempotent) => new(
            record.ReservationId,
            record.ReservedUnits,
            record.ActualUnits ?? 0,
            record.ReservedUnits > (record.ActualUnits ?? 0)
                ? record.ReservedUnits - (record.ActualUnits ?? 0)
                : 0,
            (record.ActualUnits ?? 0) > record.ReservedUnits
                ? (record.ActualUnits ?? 0) - record.ReservedUnits
                : 0,
            wasIdempotent,
            settledAt);

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;
}
