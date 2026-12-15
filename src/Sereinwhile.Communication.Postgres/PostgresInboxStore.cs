using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Communication.Postgres;

/// <summary>
/// PostgreSQL-backed owner/Agent-scoped proactive Inbox over the SW-0048 schema.
/// It records bounded proactive messages and their read lifecycle; callers supply
/// the message content and never receive credentials or unvalidated payloads.
/// </summary>
public sealed class PostgresInboxStore : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    public PostgresInboxStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<InboxResult> SubmitAsync(
        ProactiveMessage message,
        CancellationToken cancellationToken)
    {
        if (message is null || !InboxService.ValidateMessage(message))
        {
            return new InboxResult(CommunicationError.InvalidRequest, null);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        InboxItem? existing = await FindByKeyAsync(
            connection,
            transaction,
            message.OwnerUserId,
            message.AgentId,
            message.MessageId,
            dedupeKey: null,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.Duplicate, existing);
        }

        existing = await FindByKeyAsync(
            connection,
            transaction,
            message.OwnerUserId,
            message.AgentId,
            messageId: null,
            message.DedupeKey,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.Duplicate, existing);
        }

        var item = new InboxItem(message, InboxStatus.Queued, null, message.CreatedAt, null);
        await InsertAsync(connection, transaction, item, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new InboxResult(CommunicationError.None, item);
    }

    /// <summary>
    /// Persists a locally visible proactive message as delivered with an inbox
    /// receipt. The local Inbox is an explicit channel; no window is focused.
    /// </summary>
    public async ValueTask<InboxResult> PublishLocalAsync(
        ProactiveMessage message,
        string channel,
        string policyVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (message is null
            || !InboxService.ValidateMessage(message)
            || string.IsNullOrWhiteSpace(channel)
            || channel.Length > 64
            || string.IsNullOrWhiteSpace(policyVersion)
            || policyVersion.Length > 128
            || now == default)
        {
            return new InboxResult(CommunicationError.InvalidRequest, null);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        InboxItem? existing = await FindByKeyAsync(
            connection,
            transaction,
            message.OwnerUserId,
            message.AgentId,
            message.MessageId,
            dedupeKey: null,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.Duplicate, existing);
        }

        existing = await FindByKeyAsync(
            connection,
            transaction,
            message.OwnerUserId,
            message.AgentId,
            messageId: null,
            message.DedupeKey,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.Duplicate, existing);
        }

        var receipt = new DeliveryReceipt(
            message.MessageId,
            channel,
            policyVersion,
            DeliveryStatus.Delivered,
            now,
            Attempts: 1,
            Reason: null);
        var item = new InboxItem(message, InboxStatus.Delivered, null, now, receipt);
        await InsertAsync(connection, transaction, item, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new InboxResult(CommunicationError.None, item);
    }

    public async ValueTask<IReadOnlyList<InboxItem>> ListAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken,
        int limit = 200)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || limit is < 1 or > 500)
        {
            return Array.Empty<InboxItem>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT message_json::text, status, reason, updated_at, receipt_json::text
            FROM sereinwhile.inbox_item
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY created_at, message_id
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", limit);
        var items = new List<InboxItem>();
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    public async ValueTask<InboxResult> MarkReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid messageId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || messageId == Guid.Empty || now == default)
        {
            return new InboxResult(CommunicationError.InvalidRequest, null);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        InboxItem? item = await ReadForUpdateAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            messageId,
            cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.NotFound, null);
        }

        if (item.Status != InboxStatus.Delivered)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new InboxResult(CommunicationError.NotDelivered, item);
        }

        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.inbox_item
            SET status = 'Read', updated_at = @updatedAt
            WHERE owner_user_id = @owner AND agent_id = @agent AND message_id = @id
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            update.Parameters.AddWithValue("id", messageId);
            AddTimestamp(update, "updatedAt", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new InboxResult(
            CommunicationError.None,
            item with { Status = InboxStatus.Read, UpdatedAt = now });
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task InsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        InboxItem item,
        CancellationToken cancellationToken)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.inbox_item (
                owner_user_id, agent_id, message_id, dedupe_key, kind, created_at,
                status, reason, updated_at, message_json, receipt_json)
            VALUES (
                @owner, @agent, @message, @dedupe, @kind, @createdAt,
                @status, @reason, @updatedAt, @messageJson, @receiptJson)
            """,
            connection,
            transaction);
        insert.Parameters.AddWithValue("owner", item.Message.OwnerUserId);
        insert.Parameters.AddWithValue("agent", item.Message.AgentId);
        insert.Parameters.AddWithValue("message", item.Message.MessageId);
        insert.Parameters.AddWithValue("dedupe", item.Message.DedupeKey);
        insert.Parameters.AddWithValue("kind", item.Message.Kind.ToString());
        AddTimestamp(insert, "createdAt", item.Message.CreatedAt);
        insert.Parameters.AddWithValue("status", item.Status.ToString());
        insert.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text)
        {
            Value = (object?)item.Reason ?? DBNull.Value,
        });
        AddTimestamp(insert, "updatedAt", item.UpdatedAt);
        insert.Parameters.Add(new NpgsqlParameter("messageJson", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(item.Message, JsonOptions),
        });
        insert.Parameters.Add(new NpgsqlParameter("receiptJson", NpgsqlDbType.Jsonb)
        {
            Value = item.Receipt is null
                ? DBNull.Value
                : JsonSerializer.Serialize(item.Receipt, JsonOptions),
        });
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<InboxItem?> FindByKeyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        Guid? messageId,
        string? dedupeKey,
        CancellationToken cancellationToken)
    {
        string column = messageId is not null ? "message_id" : "dedupe_key";
        await using var select = new NpgsqlCommand(
            $"""
            SELECT message_json::text, status, reason, updated_at, receipt_json::text
            FROM sereinwhile.inbox_item
            WHERE owner_user_id = @owner AND agent_id = @agent AND {column} = @key
            LIMIT 1
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        if (messageId is not null)
        {
            select.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Uuid) { Value = messageId.Value });
        }
        else
        {
            select.Parameters.AddWithValue("key", dedupeKey!);
        }

        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    private static async Task<InboxItem?> ReadForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            """
            SELECT message_json::text, status, reason, updated_at, receipt_json::text
            FROM sereinwhile.inbox_item
            WHERE owner_user_id = @owner AND agent_id = @agent AND message_id = @message
            FOR UPDATE
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("message", messageId);
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    private static InboxItem ReadItem(NpgsqlDataReader reader)
    {
        ProactiveMessage message = JsonSerializer.Deserialize<ProactiveMessage>(reader.GetString(0), JsonOptions)
            ?? throw new InvalidOperationException("The stored inbox message is invalid.");
        if (!Enum.TryParse(reader.GetString(1), ignoreCase: false, out InboxStatus status)
            || !Enum.IsDefined(status))
        {
            throw new InvalidOperationException("The stored inbox status is invalid.");
        }

        string? reason = reader.IsDBNull(2) ? null : reader.GetString(2);
        DateTimeOffset updatedAt = reader.GetFieldValue<DateTimeOffset>(3);
        DeliveryReceipt? receipt = reader.IsDBNull(4)
            ? null
            : JsonSerializer.Deserialize<DeliveryReceipt>(reader.GetString(4), JsonOptions)
                ?? throw new InvalidOperationException("The stored inbox receipt is invalid.");
        return new InboxItem(message, status, reason, updatedAt, receipt);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
