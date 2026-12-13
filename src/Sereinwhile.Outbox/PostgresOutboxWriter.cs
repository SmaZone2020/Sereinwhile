using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Outbox;

public enum OutboxWriteError
{
    None = 0,
    InvalidRequest,
    Duplicate,
    StoreFailure,
}

public sealed record OutboxWriteResult(
    OutboxWriteError Error,
    OutboxEnvelope? Event,
    string? Detail = null);

/// <summary>
/// Writes one event to the durable outbox. The insert is idempotent by event id;
/// a repeated id returns the existing envelope. The writer does not invent a
/// payload, select a tenant from input, log the payload or execute a handler.
/// </summary>
public sealed class PostgresOutboxWriter
{
    private const int MaxPayloadLength = 1_048_576;
    private readonly string _connectionString;

    public PostgresOutboxWriter(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async ValueTask<OutboxWriteResult> WriteAsync(
        OutboxEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        if (envelope is null
            || envelope.TenantId == Guid.Empty
            || envelope.EventId == Guid.Empty
            || envelope.OccurredAt == default
            || !IsEventType(envelope.EventType)
            || string.IsNullOrWhiteSpace(envelope.Payload)
            || envelope.Payload.Length > MaxPayloadLength
            || !IsJson(envelope.Payload))
        {
            return new OutboxWriteResult(OutboxWriteError.InvalidRequest, null);
        }

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // shortcut: this insert commits its own transaction; a state change
            // must add its outbox row in the same caller transaction, which is
            // not exposed until a state writer needs it.
            await using NpgsqlCommand insert = Command(
                connection,
                "INSERT INTO sereinwhile.outbox "
                + "(tenant_id, event_id, event_type, payload, occurred_at, processed) "
                + "VALUES (@tenant, @event, @type, @payload, @at, false) "
                + "ON CONFLICT (event_id) DO NOTHING "
                + "RETURNING tenant_id, event_id, event_type, payload::text, occurred_at",
                envelope);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new OutboxWriteResult(OutboxWriteError.None, ReadEnvelope(reader));
            }
        }
        catch (NpgsqlException)
        {
            return new OutboxWriteResult(
                OutboxWriteError.StoreFailure,
                null,
                "the outbox store is unavailable");
        }

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlCommand select = new(
                "SELECT tenant_id, event_id, event_type, payload::text, occurred_at "
                + "FROM sereinwhile.outbox WHERE event_id = @event",
                connection);
            select.Parameters.AddWithValue("event", NpgsqlDbType.Uuid, envelope.EventId);
            await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? new OutboxWriteResult(OutboxWriteError.Duplicate, ReadEnvelope(reader))
                : new OutboxWriteResult(OutboxWriteError.StoreFailure, null, "the outbox write was lost");
        }
        catch (NpgsqlException)
        {
            return new OutboxWriteResult(
                OutboxWriteError.StoreFailure,
                null,
                "the outbox store is unavailable");
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, OutboxEnvelope envelope)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", NpgsqlDbType.Uuid, envelope.TenantId);
        command.Parameters.AddWithValue("event", NpgsqlDbType.Uuid, envelope.EventId);
        command.Parameters.AddWithValue("type", NpgsqlDbType.Text, envelope.EventType);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, envelope.Payload);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, envelope.OccurredAt);
        return command;
    }

    private static OutboxEnvelope ReadEnvelope(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4));

    private static bool IsEventType(string? eventType)
    {
        if (string.IsNullOrWhiteSpace(eventType) || eventType.Length > 128)
        {
            return false;
        }

        foreach (char character in eventType)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or ':' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJson(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                payload,
                new JsonDocumentOptions { MaxDepth = 32 });
            return document.RootElement.ValueKind != JsonValueKind.Undefined;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
