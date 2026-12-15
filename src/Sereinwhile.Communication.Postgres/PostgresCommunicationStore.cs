using System.Data;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.Communication;

namespace Sereinwhile.Communication.Postgres;

public sealed record StoredCommunicationPolicy(
    CommunicationPolicy Policy,
    long Version,
    DateTimeOffset? UpdatedAt);

public enum CommunicationPolicySaveError
{
    None = 0,
    InvalidRequest,
    VersionConflict,
    StoreFailure,
}

public sealed record CommunicationPolicySaveResult(
    CommunicationPolicySaveError Error,
    StoredCommunicationPolicy? Stored = null);

public sealed record CommunicationEvaluationRecord(
    Guid EvaluationId,
    Guid MessageId,
    string DedupeKey,
    CommunicationDecision Decision,
    double Value,
    string Reason,
    DateTimeOffset? DeferUntil,
    long PolicyVersion,
    DateTimeOffset EvaluatedAt);

public sealed record CommunicationNotificationRecord(
    Guid NotificationId,
    Guid MessageId,
    string DedupeKey,
    string Channel,
    long PolicyVersion,
    InboxItemKind Kind,
    string Title,
    string Body,
    IReadOnlyList<string> EvidenceRefs,
    string? Topic,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    DeliveryReceipt Receipt);

public enum LocalDeliveryOutcome
{
    Delivered = 0,
    Duplicate,
}

public sealed record CommunicationLocalDeliveryResult(
    LocalDeliveryOutcome Outcome,
    CommunicationEvaluationRecord? Evaluation = null,
    CommunicationNotificationRecord? Notification = null);

public enum NotificationReadError
{
    None = 0,
    InvalidRequest,
    NotFound,
}

public sealed record NotificationReadResult(
    NotificationReadError Error,
    CommunicationNotificationRecord? Notification = null);

/// <summary>
/// PostgreSQL-backed communication policy, durable evaluation/receipt records and
/// the explicit local in-app notification channel. It never opens a window, steals
/// focus or performs an external network call.
/// </summary>
public sealed class PostgresCommunicationStore : IAsyncDisposable
{
    private const int MaximumMessageJsonBytes = 32_768;
    private const int MaximumHistoryReceipts = 500;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    public PostgresCommunicationStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<StoredCommunicationPolicy> GetPolicyAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT proactive_enabled, time_zone, quiet_start, quiet_end, daily_limit,
                   minimum_interval_minutes, minimum_value, allowed_channels::text,
                   muted_topics::text, version, updated_at
            FROM sereinwhile.communication_policy
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            CommunicationPolicy fallback = CommunicationPolicyDefaults.Default;
            return new StoredCommunicationPolicy(
                fallback with
                {
                    AllowedChannels = fallback.AllowedChannels.ToArray(),
                    MutedTopics = fallback.MutedTopics.ToArray(),
                },
                Version: 0,
                UpdatedAt: null);
        }

        bool enabled = reader.GetBoolean(0);
        string timeZoneId = reader.GetString(1);
        string? quietStart = reader.IsDBNull(2) ? null : reader.GetString(2);
        string? quietEnd = reader.IsDBNull(3) ? null : reader.GetString(3);
        int dailyLimit = reader.GetInt32(4);
        int intervalMinutes = reader.GetInt32(5);
        double minimumValue = reader.GetDouble(6);
        IReadOnlyList<string> channels = ReadStringList(reader.GetString(7), "allowed channels");
        IReadOnlyList<string> mutedTopics = ReadStringList(reader.GetString(8), "muted topics");
        long version = reader.GetInt64(9);
        DateTimeOffset updatedAt = reader.GetFieldValue<DateTimeOffset>(10);

        TimeZoneInfo timeZone;
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException("The stored communication policy time zone is invalid.", exception);
        }

        QuietHours? quiet = null;
        if (quietStart is not null && quietEnd is not null)
        {
            if (!TryParseTime(quietStart, out TimeOnly start) || !TryParseTime(quietEnd, out TimeOnly end))
            {
                throw new InvalidOperationException("The stored communication policy quiet hours are invalid.");
            }

            quiet = new QuietHours(start, end);
        }

        var policy = new CommunicationPolicy(
            version.ToString(CultureInfo.InvariantCulture),
            enabled,
            timeZone,
            quiet,
            dailyLimit,
            TimeSpan.FromMinutes(intervalMinutes),
            minimumValue,
            channels,
            mutedTopics);
        return new StoredCommunicationPolicy(policy, version, updatedAt);
    }

    public async ValueTask<CommunicationPolicySaveResult> SavePolicyAsync(
        string ownerUserId,
        Guid agentId,
        long expectedVersion,
        CommunicationPolicy policy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || expectedVersion < 0
            || policy is null
            || !InboxService.ValidatePolicy(policy)
            || now == default)
        {
            return new CommunicationPolicySaveResult(CommunicationPolicySaveError.InvalidRequest);
        }

        string timeZoneId = policy.TimeZone.Id;
        if (timeZoneId.Length > 128 || timeZoneId.Any(char.IsControl))
        {
            return new CommunicationPolicySaveResult(CommunicationPolicySaveError.InvalidRequest);
        }

        int intervalMinutes = checked((int)Math.Round(policy.MinimumInterval.TotalMinutes));
        string? quietStart = policy.QuietHours?.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        string? quietEnd = policy.QuietHours?.End.ToString("HH:mm", CultureInfo.InvariantCulture);
        try
        {
            await using NpgsqlConnection connection = await _dataSource
                .OpenConnectionAsync(cancellationToken)
                .ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);
            long version;
            if (expectedVersion == 0)
            {
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.communication_policy (
                        owner_user_id, agent_id, proactive_enabled, time_zone,
                        quiet_start, quiet_end, daily_limit, minimum_interval_minutes,
                        minimum_value, allowed_channels, muted_topics, version,
                        created_at, updated_at)
                    VALUES (@owner, @agent, @enabled, @timeZone,
                            @quietStart, @quietEnd, @dailyLimit, @interval,
                            @minimumValue, @channels, @muted, 1, @now, @now)
                    ON CONFLICT (owner_user_id, agent_id) DO NOTHING
                    """,
                    connection,
                    transaction);
                AddPolicyParameters(insert, ownerUserId, agentId, policy);
                AddText(insert, "timeZone", timeZoneId);
                AddNullableText(insert, "quietStart", quietStart);
                AddNullableText(insert, "quietEnd", quietEnd);
                AddTimestamp(insert, "now", now);
                int inserted = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (inserted == 0)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return new CommunicationPolicySaveResult(CommunicationPolicySaveError.VersionConflict);
                }

                version = 1;
            }
            else
            {
                await using var update = new NpgsqlCommand(
                    """
                    UPDATE sereinwhile.communication_policy
                    SET proactive_enabled = @enabled,
                        time_zone = @timeZone,
                        quiet_start = @quietStart,
                        quiet_end = @quietEnd,
                        daily_limit = @dailyLimit,
                        minimum_interval_minutes = @interval,
                        minimum_value = @minimumValue,
                        allowed_channels = @channels,
                        muted_topics = @muted,
                        version = version + 1,
                        updated_at = @now
                    WHERE owner_user_id = @owner AND agent_id = @agent AND version = @expectedVersion
                    """,
                    connection,
                    transaction);
                AddPolicyParameters(update, ownerUserId, agentId, policy);
                AddText(update, "timeZone", timeZoneId);
                AddNullableText(update, "quietStart", quietStart);
                AddNullableText(update, "quietEnd", quietEnd);
                AddTimestamp(update, "now", now);
                update.Parameters.AddWithValue("expectedVersion", expectedVersion);
                int affected = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (affected == 0)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return new CommunicationPolicySaveResult(CommunicationPolicySaveError.VersionConflict);
                }

                version = expectedVersion + 1;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            CommunicationPolicy stored = policy with
            {
                PolicyVersion = version.ToString(CultureInfo.InvariantCulture),
                AllowedChannels = policy.AllowedChannels.ToArray(),
                MutedTopics = policy.MutedTopics.ToArray(),
            };
            return new CommunicationPolicySaveResult(
                CommunicationPolicySaveError.None,
                new StoredCommunicationPolicy(stored, version, now));
        }
        catch (NpgsqlException)
        {
            return new CommunicationPolicySaveResult(CommunicationPolicySaveError.StoreFailure);
        }
    }

    public async ValueTask<IReadOnlyList<DeliveryReceipt>> ListDeliveredReceiptsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT message_id, channel, policy_version, status, at, attempts, reason
            FROM sereinwhile.communication_receipt
            WHERE owner_user_id = @owner AND agent_id = @agent AND status = 'Delivered'
            ORDER BY at DESC, receipt_id DESC
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", MaximumHistoryReceipts);
        var receipts = new List<DeliveryReceipt>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            receipts.Add(ReadReceipt(reader.GetGuid(0), reader, 0));
        }

        return receipts;
    }

    public async ValueTask<bool> HasPriorAcceptedAsync(
        string ownerUserId,
        Guid agentId,
        Guid messageId,
        string dedupeKey,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM sereinwhile.local_notification
                WHERE owner_user_id = @owner AND agent_id = @agent
                  AND (message_id = @message OR dedupe_key = @dedupe))
            OR EXISTS (
                SELECT 1 FROM sereinwhile.communication_receipt
                WHERE owner_user_id = @owner AND agent_id = @agent
                  AND message_id = @message AND status = 'Delivered')
            OR EXISTS (
                SELECT 1 FROM sereinwhile.communication_evaluation
                WHERE owner_user_id = @owner AND agent_id = @agent
                  AND (message_id = @message OR dedupe_key = @dedupe)
                  AND decision IN ('Send', 'Digest', 'Inbox'))
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("message", messageId);
        select.Parameters.AddWithValue("dedupe", dedupeKey);
        object? result = await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is true;
    }

    public async ValueTask<CommunicationEvaluationRecord> InsertEvaluationAsync(
        string ownerUserId,
        Guid agentId,
        ProactiveMessage message,
        CommunicationResult result,
        long policyVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(result);
        ValidateKey(ownerUserId, agentId);
        Guid evaluationId = Guid.NewGuid();
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.communication_evaluation (
                owner_user_id, agent_id, evaluation_id, message_id, dedupe_key,
                decision, value, reason, defer_until, policy_version, message_json,
                evaluated_at)
            VALUES (
                @owner, @agent, @evaluation, @message, @dedupe,
                @decision, @value, @reason, @deferUntil, @policyVersion, @messageJson,
                @evaluatedAt)
            """,
            connection);
        AddEvaluationParameters(insert, ownerUserId, agentId, evaluationId, message, result, policyVersion, now);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return new CommunicationEvaluationRecord(
            evaluationId,
            message.MessageId,
            message.DedupeKey,
            result.Decision,
            result.Value,
            result.Reason,
            result.DeferUntil,
            policyVersion,
            now);
    }

    public async ValueTask<CommunicationLocalDeliveryResult> DeliverLocalAsync(
        string ownerUserId,
        Guid agentId,
        ProactiveMessage message,
        double value,
        long policyVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ValidateKey(ownerUserId, agentId);
        Guid evaluationId = Guid.NewGuid();
        Guid receiptId = Guid.NewGuid();
        Guid notificationId = Guid.NewGuid();
        var evaluationResult = new CommunicationResult(CommunicationDecision.Send, value, "eligible");
        try
        {
            await using NpgsqlConnection connection = await _dataSource
                .OpenConnectionAsync(cancellationToken)
                .ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);
            await using (var evaluation = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.communication_evaluation (
                    owner_user_id, agent_id, evaluation_id, message_id, dedupe_key,
                    decision, value, reason, defer_until, policy_version, message_json,
                    evaluated_at)
                VALUES (
                    @owner, @agent, @evaluation, @message, @dedupe,
                    @decision, @value, @reason, @deferUntil, @policyVersion, @messageJson,
                    @evaluatedAt)
                """,
                connection,
                transaction))
            {
                AddEvaluationParameters(evaluation, ownerUserId, agentId, evaluationId, message, evaluationResult, policyVersion, now);
                await evaluation.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var receipt = new DeliveryReceipt(
                message.MessageId,
                CommunicationPolicyDefaults.LocalInboxChannel,
                policyVersion.ToString(CultureInfo.InvariantCulture),
                DeliveryStatus.Delivered,
                now,
                Attempts: 1,
                Reason: null);
            var notification = new CommunicationNotificationRecord(
                notificationId,
                message.MessageId,
                message.DedupeKey,
                CommunicationPolicyDefaults.LocalInboxChannel,
                policyVersion,
                message.Kind,
                message.Title,
                message.Body,
                message.EvidenceRefs.ToArray(),
                message.Topic,
                "Delivered",
                now,
                null,
                receipt);
            await InsertReceiptAsync(connection, transaction, ownerUserId, agentId, receiptId, receipt, cancellationToken)
                .ConfigureAwait(false);
            await using (var insertNotification = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.local_notification (
                    owner_user_id, agent_id, notification_id, message_id, dedupe_key,
                    receipt_id, channel, policy_version, kind, title, body,
                    evidence_refs, topic, status, created_at, read_at)
                VALUES (
                    @owner, @agent, @notification, @message, @dedupe,
                    @receipt, @channel, @policyVersion, @kind, @title, @body,
                    @evidence, @topic, 'Delivered', @createdAt, NULL)
                """,
                connection,
                transaction))
            {
                insertNotification.Parameters.AddWithValue("owner", ownerUserId);
                insertNotification.Parameters.AddWithValue("agent", agentId);
                insertNotification.Parameters.AddWithValue("notification", notificationId);
                insertNotification.Parameters.AddWithValue("message", message.MessageId);
                insertNotification.Parameters.AddWithValue("dedupe", message.DedupeKey);
                insertNotification.Parameters.AddWithValue("receipt", receiptId);
                insertNotification.Parameters.AddWithValue("channel", receipt.Channel);
                insertNotification.Parameters.AddWithValue("policyVersion", policyVersion);
                insertNotification.Parameters.AddWithValue("kind", message.Kind.ToString());
                insertNotification.Parameters.AddWithValue("title", message.Title);
                insertNotification.Parameters.AddWithValue("body", message.Body);
                insertNotification.Parameters.Add(new NpgsqlParameter("evidence", NpgsqlDbType.Jsonb)
                {
                    Value = JsonSerializer.Serialize(message.EvidenceRefs, JsonOptions),
                });
                insertNotification.Parameters.Add(new NpgsqlParameter("topic", NpgsqlDbType.Text)
                {
                    Value = message.Topic is null ? DBNull.Value : message.Topic,
                });
                AddTimestamp(insertNotification, "createdAt", now);
                await insertNotification.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CommunicationLocalDeliveryResult(
                LocalDeliveryOutcome.Delivered,
                new CommunicationEvaluationRecord(
                    evaluationId,
                    message.MessageId,
                    message.DedupeKey,
                    CommunicationDecision.Send,
                    value,
                    "eligible",
                    null,
                    policyVersion,
                    now),
                notification);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new CommunicationLocalDeliveryResult(LocalDeliveryOutcome.Duplicate);
        }
    }

    public async ValueTask<IReadOnlyList<CommunicationNotificationRecord>> ListNotificationsAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        int bounded = Math.Clamp(limit, 1, 100);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await ReadNotificationsAsync(
            connection,
            transaction: null,
            ownerUserId,
            agentId,
            notificationId: null,
            bounded,
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<NotificationReadResult> MarkNotificationReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid notificationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || notificationId == Guid.Empty
            || now == default)
        {
            return new NotificationReadResult(NotificationReadError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.local_notification
            SET status = 'Read', read_at = COALESCE(read_at, @now)
            WHERE owner_user_id = @owner AND agent_id = @agent AND notification_id = @notification
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            update.Parameters.AddWithValue("notification", notificationId);
            AddTimestamp(update, "now", now);
            int affected = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new NotificationReadResult(NotificationReadError.NotFound);
            }
        }

        IReadOnlyList<CommunicationNotificationRecord> items = await ReadNotificationsAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            notificationId,
            limit: 1,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return items.Count == 0
            ? new NotificationReadResult(NotificationReadError.NotFound)
            : new NotificationReadResult(NotificationReadError.None, items[0]);
    }

    public async ValueTask<IReadOnlyList<CommunicationEvaluationRecord>> ListEvaluationsAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        int bounded = Math.Clamp(limit, 1, 100);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT evaluation_id, message_id, dedupe_key, decision, value, reason,
                   defer_until, policy_version, evaluated_at
            FROM sereinwhile.communication_evaluation
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY evaluated_at DESC, evaluation_id DESC
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", bounded);
        var records = new List<CommunicationEvaluationRecord>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string decisionText = reader.GetString(3);
            if (!Enum.TryParse(decisionText, ignoreCase: false, out CommunicationDecision decision)
                || !Enum.IsDefined(decision))
            {
                throw new InvalidOperationException("The stored communication evaluation decision is invalid.");
            }

            records.Add(new CommunicationEvaluationRecord(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                decision,
                reader.GetDouble(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetInt64(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return records;
    }

    public async ValueTask<IReadOnlyList<DeliveryReceipt>> ListReceiptsAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        int bounded = Math.Clamp(limit, 1, 100);
        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            """
            SELECT message_id, channel, policy_version, status, at, attempts, reason
            FROM sereinwhile.communication_receipt
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY at DESC, receipt_id DESC
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", bounded);
        var receipts = new List<DeliveryReceipt>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string statusText = reader.GetString(3);
            if (!Enum.TryParse(statusText, ignoreCase: false, out DeliveryStatus status)
                || !Enum.IsDefined(status))
            {
                throw new InvalidOperationException("The stored communication receipt status is invalid.");
            }

            receipts.Add(new DeliveryReceipt(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetInt64(2).ToString(CultureInfo.InvariantCulture),
                status,
                reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return receipts;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task InsertReceiptAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        Guid receiptId,
        DeliveryReceipt receipt,
        CancellationToken cancellationToken)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.communication_receipt (
                owner_user_id, agent_id, receipt_id, message_id, channel,
                policy_version, status, attempts, reason, at)
            VALUES (
                @owner, @agent, @receipt, @message, @channel,
                @policyVersion, @status, @attempts, @reason, @at)
            """,
            connection,
            transaction);
        insert.Parameters.AddWithValue("owner", ownerUserId);
        insert.Parameters.AddWithValue("agent", agentId);
        insert.Parameters.AddWithValue("receipt", receiptId);
        insert.Parameters.AddWithValue("message", receipt.MessageId);
        insert.Parameters.AddWithValue("channel", receipt.Channel);
        insert.Parameters.AddWithValue(
            "policyVersion",
            long.TryParse(receipt.PolicyVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long version)
                ? version
                : 0);
        insert.Parameters.AddWithValue("status", receipt.Status.ToString());
        insert.Parameters.AddWithValue("attempts", receipt.Attempts);
        insert.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text)
        {
            Value = receipt.Reason is null ? DBNull.Value : receipt.Reason,
        });
        AddTimestamp(insert, "at", receipt.At);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<CommunicationNotificationRecord>> ReadNotificationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        Guid agentId,
        Guid? notificationId,
        int limit,
        CancellationToken cancellationToken)
    {
        string filter = notificationId is null ? string.Empty : " AND n.notification_id = @notification";
        await using var select = new NpgsqlCommand(
            $"""
            SELECT n.notification_id, n.message_id, n.dedupe_key, n.receipt_id, n.channel,
                   n.policy_version, n.kind, n.title, n.body, n.evidence_refs::text,
                   n.topic, n.status, n.created_at, n.read_at,
                   r.message_id, r.channel, r.policy_version, r.status, r.attempts,
                   r.reason, r.at
            FROM sereinwhile.local_notification n
            JOIN sereinwhile.communication_receipt r
              ON r.owner_user_id = n.owner_user_id
             AND r.agent_id = n.agent_id
             AND r.receipt_id = n.receipt_id
            WHERE n.owner_user_id = @owner AND n.agent_id = @agent{filter}
            ORDER BY n.created_at DESC, n.notification_id DESC
            LIMIT @limit
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", limit);
        if (notificationId is not null)
        {
            select.Parameters.AddWithValue("notification", notificationId.Value);
        }

        var items = new List<CommunicationNotificationRecord>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string kindText = reader.GetString(6);
            if (!Enum.TryParse(kindText, ignoreCase: false, out InboxItemKind kind)
                || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException("The stored local notification kind is invalid.");
            }

            string receiptStatusText = reader.GetString(17);
            if (!Enum.TryParse(receiptStatusText, ignoreCase: false, out DeliveryStatus receiptStatus)
                || !Enum.IsDefined(receiptStatus))
            {
                throw new InvalidOperationException("The stored local notification receipt status is invalid.");
            }

            IReadOnlyList<string> evidence = ReadStringList(reader.GetString(9), "notification evidence");
            var receipt = new DeliveryReceipt(
                reader.GetGuid(14),
                reader.GetString(15),
                reader.GetInt64(16).ToString(CultureInfo.InvariantCulture),
                receiptStatus,
                reader.GetFieldValue<DateTimeOffset>(20),
                reader.GetInt32(18),
                reader.IsDBNull(19) ? null : reader.GetString(19));
            items.Add(new CommunicationNotificationRecord(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(4),
                reader.GetInt64(5),
                kind,
                reader.GetString(7),
                reader.GetString(8),
                evidence,
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetString(11),
                reader.GetFieldValue<DateTimeOffset>(12),
                reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
                receipt));
        }

        return items;
    }

    private static DeliveryReceipt ReadReceipt(Guid messageId, NpgsqlDataReader reader, int offset)
    {
        string statusText = reader.GetString(offset + 3);
        if (!Enum.TryParse(statusText, ignoreCase: false, out DeliveryStatus status)
            || !Enum.IsDefined(status))
        {
            throw new InvalidOperationException("The stored communication receipt status is invalid.");
        }

        return new DeliveryReceipt(
            messageId,
            reader.GetString(offset + 1),
            reader.GetInt64(offset + 2).ToString(CultureInfo.InvariantCulture),
            status,
            reader.GetFieldValue<DateTimeOffset>(offset + 4),
            reader.GetInt32(offset + 5),
            reader.IsDBNull(offset + 6) ? null : reader.GetString(offset + 6));
    }

    private static void AddEvaluationParameters(
        NpgsqlCommand command,
        string ownerUserId,
        Guid agentId,
        Guid evaluationId,
        ProactiveMessage message,
        CommunicationResult result,
        long policyVersion,
        DateTimeOffset now)
    {
        string messageJson = JsonSerializer.Serialize(message, JsonOptions);
        if (System.Text.Encoding.UTF8.GetByteCount(messageJson) > MaximumMessageJsonBytes)
        {
            throw new ArgumentException("The proactive message is too large.", nameof(message));
        }

        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("evaluation", evaluationId);
        command.Parameters.AddWithValue("message", message.MessageId);
        command.Parameters.AddWithValue("dedupe", message.DedupeKey);
        command.Parameters.AddWithValue("decision", result.Decision.ToString());
        command.Parameters.AddWithValue("value", result.Value);
        command.Parameters.AddWithValue("reason", result.Reason);
        command.Parameters.Add(new NpgsqlParameter("deferUntil", NpgsqlDbType.TimestampTz)
        {
            Value = result.DeferUntil is null ? DBNull.Value : result.DeferUntil.Value.UtcDateTime,
        });
        command.Parameters.AddWithValue("policyVersion", policyVersion);
        command.Parameters.Add(new NpgsqlParameter("messageJson", NpgsqlDbType.Jsonb)
        {
            Value = messageJson,
        });
        AddTimestamp(command, "evaluatedAt", now);
    }

    private static void AddPolicyParameters(
        NpgsqlCommand command,
        string ownerUserId,
        Guid agentId,
        CommunicationPolicy policy)
    {
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("enabled", policy.ProactiveEnabled);
        command.Parameters.AddWithValue("dailyLimit", policy.DailyLimit);
        command.Parameters.AddWithValue(
            "interval",
            checked((int)Math.Round(policy.MinimumInterval.TotalMinutes)));
        command.Parameters.AddWithValue("minimumValue", policy.MinimumValue);
        command.Parameters.Add(new NpgsqlParameter("channels", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(policy.AllowedChannels, JsonOptions),
        });
        command.Parameters.Add(new NpgsqlParameter("muted", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(policy.MutedTopics, JsonOptions),
        });
    }

    private static IReadOnlyList<string> ReadStringList(string json, string label)
    {
        try
        {
            return JsonSerializer.Deserialize<IReadOnlyList<string>>(json, JsonOptions)
                ?? Array.Empty<string>();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"The stored communication {label} are invalid.", exception);
        }
    }

    private static bool TryParseTime(string value, out TimeOnly time)
    {
        time = default;
        return value.Length == 5
            && TimeOnly.TryParseExact(
                value,
                "HH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out time);
    }

    private static void AddText(NpgsqlCommand command, string name, string value)
    {
        command.Parameters.AddWithValue(name, value);
    }

    private static void AddNullableText(NpgsqlCommand command, string name, string? value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is null ? DBNull.Value : value,
        });
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static void ValidateKey(string ownerUserId, Guid agentId)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty)
        {
            throw new ArgumentException("A valid owner and Agent id are required.");
        }
    }
}
