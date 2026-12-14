using Npgsql;

namespace Sereinwhile.Outbox;

/// <summary>
/// Transactional outbox consumer over the SW-0008 PostgreSQL schema. A batch
/// locks unprocessed events with SKIP LOCKED, invokes the local handler, writes
/// one receipt and its effects, then marks the outbox rows processed in the same
/// transaction. A handler must not make an un-retractable external call without
/// its own idempotency key.
/// </summary>
public sealed class PostgresOutboxConsumer
{
    private readonly string _connectionString;
    private readonly string _consumerId;

    public PostgresOutboxConsumer(string connectionString, string consumerId)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        if (!IsIdentifier(consumerId))
        {
            throw new ArgumentException("A bounded consumer id is required.", nameof(consumerId));
        }

        _connectionString = connectionString;
        _consumerId = consumerId;
    }

    public async ValueTask<OutboxBatchResult> ConsumeBatchAsync(
        int batchSize,
        DateTimeOffset now,
        IOutboxHandler handler,
        CancellationToken cancellationToken)
    {
        if (batchSize <= 0 || batchSize > 1000 || now == default || handler is null)
        {
            return new OutboxBatchResult(OutboxError.InvalidRequest, 0, 0, 0);
        }

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            var events = new List<OutboxEnvelope>(batchSize);
            await using (NpgsqlCommand select = Command(
                connection,
                transaction,
                "SELECT tenant_id, event_id, event_type, payload::text, occurred_at "
                + "FROM sereinwhile.outbox WHERE processed = false "
                + "ORDER BY occurred_at, event_id FOR UPDATE SKIP LOCKED LIMIT @batch",
                ("batch", batchSize)))
            {
                await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    events.Add(new OutboxEnvelope(
                        reader.GetGuid(0),
                        reader.GetGuid(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetFieldValue<DateTimeOffset>(4)));
                }
            }

            if (events.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new OutboxBatchResult(OutboxError.None, 0, 0, 0);
            }

            int processed = 0;
            int skipped = 0;
            foreach (OutboxEnvelope envelope in events)
            {
                bool hasReceipt;
                await using (NpgsqlCommand receipt = Command(
                    connection,
                    transaction,
                    "SELECT 1 FROM sereinwhile.consumer_receipt "
                    + "WHERE tenant_id = @tenant AND event_id = @event AND consumer_id = @consumer",
                    ("tenant", envelope.TenantId),
                    ("event", envelope.EventId),
                    ("consumer", _consumerId)))
                {
                    hasReceipt = await receipt.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
                }

                if (hasReceipt)
                {
                    await MarkProcessedAsync(connection, transaction, envelope, now, cancellationToken)
                        .ConfigureAwait(false);
                    skipped++;
                    continue;
                }

                IReadOnlyList<string> effectKeys;
                try
                {
                    effectKeys = await handler.HandleAsync(envelope, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (NpgsqlException)
                {
                    throw;
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new OutboxBatchResult(OutboxError.HandlerFailed, events.Count, 0, 0);
                }

                if (!ValidateEffects(effectKeys))
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new OutboxBatchResult(OutboxError.HandlerFailed, events.Count, 0, 0);
                }

                foreach (string effectKey in effectKeys.Distinct(StringComparer.Ordinal))
                {
                    await using NpgsqlCommand effect = Command(
                        connection,
                        transaction,
                        "INSERT INTO sereinwhile.projection_effect "
                        + "(tenant_id, event_id, consumer_id, effect_key, applied_at) "
                        + "VALUES (@tenant, @event, @consumer, @effect, @now) "
                        + "ON CONFLICT (tenant_id, event_id, consumer_id, effect_key) DO NOTHING",
                        ("tenant", envelope.TenantId),
                        ("event", envelope.EventId),
                        ("consumer", _consumerId),
                        ("effect", effectKey),
                        ("now", now));
                    await effect.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                int inserted;
                await using (NpgsqlCommand receipt = Command(
                    connection,
                    transaction,
                    "INSERT INTO sereinwhile.consumer_receipt "
                    + "(tenant_id, event_id, consumer_id, received_at) "
                    + "VALUES (@tenant, @event, @consumer, @now) "
                    + "ON CONFLICT (tenant_id, event_id, consumer_id) DO NOTHING",
                    ("tenant", envelope.TenantId),
                    ("event", envelope.EventId),
                    ("consumer", _consumerId),
                    ("now", now)))
                {
                    inserted = await receipt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await MarkProcessedAsync(connection, transaction, envelope, now, cancellationToken)
                    .ConfigureAwait(false);
                if (inserted == 0)
                {
                    skipped++;
                }
                else
                {
                    processed++;
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new OutboxBatchResult(OutboxError.None, events.Count, processed, skipped);
        }
        catch (NpgsqlException)
        {
            return new OutboxBatchResult(OutboxError.StoreFailure, 0, 0, 0);
        }
    }

    public async ValueTask<OutboxStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            int processed = await CountAsync(
                    connection,
                    "SELECT count(*) FROM sereinwhile.outbox WHERE processed = true",
                    cancellationToken)
                .ConfigureAwait(false);
            int pending = await CountAsync(
                    connection,
                    "SELECT count(*) FROM sereinwhile.outbox WHERE processed = false",
                    cancellationToken)
                .ConfigureAwait(false);
            int receipts = await CountAsync(
                    connection,
                    "SELECT count(*) FROM sereinwhile.consumer_receipt",
                    cancellationToken)
                .ConfigureAwait(false);
            int effects = await CountAsync(
                    connection,
                    "SELECT count(*) FROM sereinwhile.projection_effect",
                    cancellationToken)
                .ConfigureAwait(false);
            return new OutboxStats(pending, processed, receipts, effects);
        }
        catch (NpgsqlException)
        {
            return new OutboxStats(-1, -1, -1, -1);
        }
    }

    private static async ValueTask<int> CountAsync(
        NpgsqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is long count ? checked((int)count) : 0;
    }

    private async ValueTask MarkProcessedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        OutboxEnvelope envelope,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand update = Command(
            connection,
            transaction,
            "UPDATE sereinwhile.outbox SET processed = true, processed_at = @now "
            + "WHERE tenant_id = @tenant AND event_id = @event AND processed = false",
            ("tenant", envelope.TenantId),
            ("event", envelope.EventId),
            ("now", now));
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static bool ValidateEffects(IReadOnlyList<string>? effects)
    {
        if (effects is null || effects.Count > 100)
        {
            return false;
        }

        return effects.All(effect => IsIdentifier(effect));
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
