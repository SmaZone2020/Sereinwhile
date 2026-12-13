using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Memory.Postgres;

/// <summary>
/// PostgreSQL-backed memory store over the SW-0016 schema. The caller applies
/// the schema; this adapter performs no migration. Writes use a transaction and
/// a per-scope advisory lock to serialize conflict checks.
/// </summary>
public sealed class PostgresMemoryStore : IMemoryStore, IAsyncDisposable
{
    private const string FactSelect = """
        SELECT f.owner_user_id, f.agent_id, f.memory_id, f.subject, f.predicate, f.value,
               f.valid_from, f.valid_until, f.source_id, f.source_kind, f.source_reference,
               f.source_observed_at, f.source_confidence, f.status, f.excluded_until,
               f.version, f.created_at, f.updated_at,
               ARRAY(
                   SELECT d.derived_from
                   FROM sereinwhile.memory_derived_from d
                   WHERE d.owner_user_id = f.owner_user_id
                     AND d.agent_id = f.agent_id
                     AND d.memory_id = f.memory_id
                   ORDER BY d.derived_from
               ) AS derived_from
        FROM sereinwhile.memory_fact f
        """;

    private readonly NpgsqlDataSource _dataSource;

    public PostgresMemoryStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<MemoryWriteResult> RememberAsync(
        MemoryCandidate candidate,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateCandidate(candidate) || now == default)
        {
            return new MemoryWriteResult(MemoryError.InvalidRequest, null, null);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        await AcquireScopeLockAsync(connection, transaction, candidate, cancellationToken).ConfigureAwait(false);

        MemoryFact? existing = await ReadAsync(
            connection,
            transaction,
            candidate.OwnerUserId,
            candidate.AgentId,
            candidate.MemoryId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MemoryWriteResult(MemoryError.Duplicate, existing, null);
        }

        MemoryFact? conflict = await FindConflictAsync(connection, transaction, candidate, cancellationToken)
            .ConfigureAwait(false);
        if (conflict is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MemoryWriteResult(MemoryError.Conflict, null, conflict);
        }

        await InsertAsync(connection, transaction, candidate, now, cancellationToken).ConfigureAwait(false);
        MemoryFact stored = await ReadAsync(
            connection,
            transaction,
            candidate.OwnerUserId,
            candidate.AgentId,
            candidate.MemoryId,
            cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The inserted memory fact was not found.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryWriteResult(MemoryError.None, stored, null);
    }

    public async ValueTask<IReadOnlyList<MemoryFact>> RecallAsync(
        string ownerUserId,
        Guid agentId,
        DateTimeOffset at,
        string? subject,
        string? predicate,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || at == default
            || (subject is not null && !IsBoundedText(subject, 256))
            || (predicate is not null && !IsBoundedText(predicate, 256)))
        {
            return Array.Empty<MemoryFact>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            {FactSelect}
            WHERE f.owner_user_id = @owner AND f.agent_id = @agent
              AND f.status = 'Active'
              AND f.valid_from <= @at
              AND (f.valid_until IS NULL OR f.valid_until > @at)
              AND (f.excluded_until IS NULL OR f.excluded_until <= @at)
              AND (@subject IS NULL OR f.subject = @subject)
              AND (@predicate IS NULL OR f.predicate = @predicate)
            ORDER BY f.valid_from, f.memory_id
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        AddTimestamp(command, "at", at);
        command.Parameters.Add(new NpgsqlParameter("subject", NpgsqlDbType.Text) { Value = (object?)subject ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("predicate", NpgsqlDbType.Text) { Value = (object?)predicate ?? DBNull.Value });

        var facts = new List<MemoryFact>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            facts.Add(Map(reader));
        }

        return facts;
    }

    public async ValueTask<MemoryActionResult> ExcludeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset until,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || memoryId == Guid.Empty
            || until <= now
            || now == default)
        {
            return new MemoryActionResult(MemoryError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.memory_fact
            SET excluded_until = @until, version = version + 1, updated_at = @now
            WHERE owner_user_id = @owner AND agent_id = @agent AND memory_id = @id
              AND status <> 'Deleted'
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("id", memoryId);
        AddTimestamp(command, "until", until);
        AddTimestamp(command, "now", now);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new MemoryActionResult(MemoryError.NotFound)
            : new MemoryActionResult(MemoryError.None, affected);
    }

    public async ValueTask<MemoryActionResult> DeleteAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty || now == default)
        {
            return new MemoryActionResult(MemoryError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            WITH RECURSIVE doomed AS (
                SELECT owner_user_id, agent_id, memory_id
                FROM sereinwhile.memory_fact
                WHERE owner_user_id = @owner AND agent_id = @agent AND memory_id = @id
                UNION
                SELECT d.owner_user_id, d.agent_id, d.memory_id
                FROM sereinwhile.memory_derived_from d
                JOIN doomed current
                  ON current.memory_id = d.derived_from
                 AND current.owner_user_id = d.owner_user_id
                 AND current.agent_id = d.agent_id
            )
            UPDATE sereinwhile.memory_fact f
            SET status = 'Deleted', excluded_until = NULL,
                version = f.version + 1, updated_at = @now
            FROM doomed
            WHERE f.owner_user_id = doomed.owner_user_id
              AND f.agent_id = doomed.agent_id
              AND f.memory_id = doomed.memory_id
              AND f.status <> 'Deleted'
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("id", memoryId);
        AddTimestamp(command, "now", now);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new MemoryActionResult(MemoryError.NotFound)
            : new MemoryActionResult(MemoryError.None, affected);
    }

    public async ValueTask<MemoryActionResult> SupersedeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty || now == default)
        {
            return new MemoryActionResult(MemoryError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.memory_fact
            SET status = 'Superseded',
                valid_until = CASE
                    WHEN valid_until IS NULL OR valid_until > @now THEN @now
                    ELSE valid_until
                END,
                excluded_until = NULL,
                version = version + 1,
                updated_at = @now
            WHERE owner_user_id = @owner AND agent_id = @agent AND memory_id = @id
              AND status <> 'Deleted'
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("id", memoryId);
        AddTimestamp(command, "now", now);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new MemoryActionResult(MemoryError.NotFound)
            : new MemoryActionResult(MemoryError.None, affected);
    }

    public async ValueTask<IReadOnlyList<MemoryFact>> ListAllAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!MemoryValidation.IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return Array.Empty<MemoryFact>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"{FactSelect} WHERE f.owner_user_id = @owner AND f.agent_id = @agent ORDER BY f.valid_from, f.memory_id",
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        var facts = new List<MemoryFact>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            facts.Add(Map(reader));
        }

        return facts;
    }

    public async ValueTask<MemoryFact?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || memoryId == Guid.Empty)
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await ReadAsync(connection, null, ownerUserId, agentId, memoryId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _dataSource.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task<MemoryFact?> ReadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"{FactSelect} WHERE f.owner_user_id = @owner AND f.agent_id = @agent AND f.memory_id = @id",
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("id", memoryId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task<MemoryFact?> FindConflictAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MemoryCandidate candidate,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            {FactSelect}
            WHERE f.owner_user_id = @owner AND f.agent_id = @agent
              AND f.subject = @subject AND f.predicate = @predicate
              AND f.status = 'Active' AND f.value <> @value
              AND f.valid_from < COALESCE(@validUntil, 'infinity'::timestamptz)
              AND (f.valid_until IS NULL OR f.valid_until > @validFrom)
            ORDER BY f.valid_from, f.memory_id
            LIMIT 1
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", candidate.OwnerUserId);
        command.Parameters.AddWithValue("agent", candidate.AgentId);
        command.Parameters.AddWithValue("subject", candidate.Subject);
        command.Parameters.AddWithValue("predicate", candidate.Predicate);
        command.Parameters.AddWithValue("value", candidate.Value);
        AddTimestamp(command, "validFrom", candidate.ValidFrom);
        AddTimestamp(command, "validUntil", candidate.ValidUntil);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task InsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MemoryCandidate candidate,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.memory_fact (
                owner_user_id, agent_id, memory_id, subject, predicate, value,
                valid_from, valid_until, source_id, source_kind, source_reference,
                source_observed_at, source_confidence, status, excluded_until,
                version, created_at, updated_at)
            VALUES (
                @owner, @agent, @id, @subject, @predicate, @value,
                @validFrom, @validUntil, @sourceId, @sourceKind, @sourceRef,
                @observedAt, @confidence, 'Active', NULL, 1, @now, @now)
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", candidate.OwnerUserId);
            command.Parameters.AddWithValue("agent", candidate.AgentId);
            command.Parameters.AddWithValue("id", candidate.MemoryId);
            command.Parameters.AddWithValue("subject", candidate.Subject);
            command.Parameters.AddWithValue("predicate", candidate.Predicate);
            command.Parameters.AddWithValue("value", candidate.Value);
            AddTimestamp(command, "validFrom", candidate.ValidFrom);
            AddTimestamp(command, "validUntil", candidate.ValidUntil);
            command.Parameters.AddWithValue("sourceId", candidate.Source.SourceId);
            command.Parameters.AddWithValue("sourceKind", candidate.Source.Kind);
            command.Parameters.AddWithValue("sourceRef", candidate.Source.Reference);
            AddTimestamp(command, "observedAt", candidate.Source.ObservedAt);
            command.Parameters.AddWithValue("confidence", candidate.Source.Confidence);
            AddTimestamp(command, "now", now);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (Guid derived in candidate.DerivedFrom ?? Array.Empty<Guid>())
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.memory_derived_from (owner_user_id, agent_id, memory_id, derived_from)
                VALUES (@owner, @agent, @id, @derived)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("owner", candidate.OwnerUserId);
            command.Parameters.AddWithValue("agent", candidate.AgentId);
            command.Parameters.AddWithValue("id", candidate.MemoryId);
            command.Parameters.AddWithValue("derived", derived);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task AcquireScopeLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MemoryCandidate candidate,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            connection,
            transaction);
        command.Parameters.AddWithValue(
            "key",
            $"{candidate.OwnerUserId}|{candidate.AgentId:N}|{candidate.Subject}|{candidate.Predicate}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static MemoryFact Map(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(2),
            reader.GetString(0),
            reader.GetGuid(1),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            ToOffset(reader.GetDateTime(6)),
            reader.IsDBNull(7) ? null : ToOffset(reader.GetDateTime(7)),
            new MemorySource(
                reader.GetString(8),
                reader.GetString(9),
                reader.GetString(10),
                ToOffset(reader.GetDateTime(11)),
                reader.GetDouble(12)),
            Enum.Parse<MemoryStatus>(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ToOffset(reader.GetDateTime(14)),
            reader.GetInt64(15),
            ToOffset(reader.GetDateTime(16)),
            ToOffset(reader.GetDateTime(17)),
            reader.GetFieldValue<Guid[]>(18));

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private static bool ValidateCandidate(MemoryCandidate candidate) =>
        candidate is not null
        && candidate.MemoryId != Guid.Empty
        && IsIdentifier(candidate.OwnerUserId)
        && candidate.AgentId != Guid.Empty
        && IsBoundedText(candidate.Subject, 256)
        && IsBoundedText(candidate.Predicate, 256)
        && IsBoundedText(candidate.Value, 4_096)
        && candidate.ValidFrom != default
        && (candidate.ValidUntil is null || candidate.ValidUntil > candidate.ValidFrom)
        && candidate.Source is not null
        && IsBoundedText(candidate.Source.SourceId, 128)
        && IsBoundedText(candidate.Source.Kind, 128)
        && IsBoundedText(candidate.Source.Reference, 512)
        && candidate.Source.ObservedAt != default
        && double.IsFinite(candidate.Source.Confidence)
        && candidate.Source.Confidence is >= 0 and <= 1
        && (candidate.DerivedFrom is null
            || (candidate.DerivedFrom.Count <= 32
                && candidate.DerivedFrom.All(id => id != Guid.Empty)
                && candidate.DerivedFrom.Distinct().Count() == candidate.DerivedFrom.Count));

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static bool IsBoundedText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
}
