using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.Persistence;

namespace Sereinwhile.Admin;

/// <summary>
/// Bounded, opt-in retention for append-only event/projection tables. Dry-run is
/// the default; --apply deletes only the documented owner/tenant-scoped rows in
/// bounded batches and never touches domain state, unprocessed outbox rows or the
/// budget ledger.
/// </summary>
internal static class RetentionCommand
{
    private const string DaysEnvironment = "SEREINWHILE_RETENTION_DAYS";
    private const string BatchSizeEnvironment = "SEREINWHILE_RETENTION_BATCH_SIZE";
    private const int DefaultDays = 30;
    private const int DefaultBatchSize = 500;
    private const int DefaultMaxBatches = 20;

    private const string CognitiveCriteria =
        "owner_user_id = @owner AND recorded_at < @cutoff";
    private const string InboxCriteria =
        "owner_user_id = @owner AND status = 'Read' AND updated_at < @cutoff";
    private const string RadarDiscoveryCriteria =
        "owner_user_id = @owner AND observed_at < @cutoff AND NOT EXISTS (opted-in or unexpired topic)";
    private const string RadarTopicCriteria =
        "owner_user_id = @owner AND opted_in = false AND expires_at IS NOT NULL AND expires_at < @cutoff";
    private const string OutboxCriteria =
        "tenant_id = owner tenant AND processed = true AND processed_at < @cutoff "
        + "(deletes matching projection_effect and consumer_receipt rows first)";

    private const string OutboxCountSql =
        """
        SELECT count(*)
        FROM sereinwhile.outbox
        WHERE tenant_id = @tenant AND processed = true AND processed_at < @cutoff
        """;
    private const string OutboxSelectSql =
        """
        SELECT event_id
        FROM sereinwhile.outbox
        WHERE tenant_id = @tenant AND processed = true AND processed_at < @cutoff
        ORDER BY processed_at, event_id
        LIMIT @limit
        FOR UPDATE SKIP LOCKED
        """;
    private const string CognitiveCountSql =
        "SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = @owner AND recorded_at < @cutoff";
    private const string CognitiveDeleteSql =
        """
        WITH doomed AS (
            SELECT ctid
            FROM sereinwhile.cognitive_event
            WHERE owner_user_id = @owner AND recorded_at < @cutoff
            ORDER BY recorded_at, event_id
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM sereinwhile.cognitive_event AS target
        USING doomed
        WHERE target.ctid = doomed.ctid
        """;
    private const string InboxCountSql =
        "SELECT count(*) FROM sereinwhile.inbox_item WHERE owner_user_id = @owner AND status = 'Read' AND updated_at < @cutoff";
    private const string InboxDeleteSql =
        """
        WITH doomed AS (
            SELECT ctid
            FROM sereinwhile.inbox_item
            WHERE owner_user_id = @owner AND status = 'Read' AND updated_at < @cutoff
            ORDER BY updated_at, message_id
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM sereinwhile.inbox_item AS target
        USING doomed
        WHERE target.ctid = doomed.ctid
        """;
    private const string RadarDiscoveryCountSql =
        """
        SELECT count(*)
        FROM sereinwhile.radar_discovery AS d
        WHERE d.owner_user_id = @owner
          AND d.observed_at < @cutoff
          AND NOT EXISTS (
              SELECT 1
              FROM sereinwhile.radar_topic AS t
              WHERE t.owner_user_id = d.owner_user_id
                AND t.agent_id = d.agent_id
                AND t.topic_id = d.topic_id
                AND (t.opted_in = true
                     OR t.expires_at IS NULL
                     OR t.expires_at >= @cutoff)
          )
        """;
    private const string RadarDiscoveryDeleteSql =
        """
        WITH doomed AS (
            SELECT d.ctid
            FROM sereinwhile.radar_discovery AS d
            WHERE d.owner_user_id = @owner
              AND d.observed_at < @cutoff
              AND NOT EXISTS (
                  SELECT 1
                  FROM sereinwhile.radar_topic AS t
                  WHERE t.owner_user_id = d.owner_user_id
                    AND t.agent_id = d.agent_id
                    AND t.topic_id = d.topic_id
                    AND (t.opted_in = true
                         OR t.expires_at IS NULL
                         OR t.expires_at >= @cutoff)
              )
            ORDER BY d.observed_at, d.discovery_id
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM sereinwhile.radar_discovery AS target
        USING doomed
        WHERE target.ctid = doomed.ctid
        """;
    private const string RadarTopicCountSql =
        """
        SELECT count(*)
        FROM sereinwhile.radar_topic AS t
        WHERE t.owner_user_id = @owner
          AND t.opted_in = false
          AND t.expires_at IS NOT NULL
          AND t.expires_at < @cutoff
        """;
    private const string RadarTopicDeleteSql =
        """
        WITH doomed AS (
            SELECT t.ctid
            FROM sereinwhile.radar_topic AS t
            WHERE t.owner_user_id = @owner
              AND t.opted_in = false
              AND t.expires_at IS NOT NULL
              AND t.expires_at < @cutoff
            ORDER BY t.expires_at, t.topic_id
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM sereinwhile.radar_topic AS target
        USING doomed
        WHERE target.ctid = doomed.ctid
        """;

    public static async Task<int> RunAsync(
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, "apply", "days", "batch-size", "max-batches");
        bool apply = ReadFlag(options, "apply");
        int days = ReadNumber(options, "days", DaysEnvironment, DefaultDays, 1, 3_650);
        int batchSize = ReadNumber(options, "batch-size", BatchSizeEnvironment, DefaultBatchSize, 1, 10_000);
        int maxBatches = ReadNumber(options, "max-batches", null, DefaultMaxBatches, 1, 1_000);
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        Guid tenantId = OwnerTenant.ForOwner(config.OwnerUserId);

        await using var connection = new NpgsqlConnection(config.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        bool outboxPresent = await TableExistsAsync(connection, "sereinwhile.outbox").ConfigureAwait(false);
        bool effectPresent = await TableExistsAsync(connection, "sereinwhile.projection_effect").ConfigureAwait(false);
        bool receiptPresent = await TableExistsAsync(connection, "sereinwhile.consumer_receipt").ConfigureAwait(false);
        bool cognitivePresent = await TableExistsAsync(connection, "sereinwhile.cognitive_event").ConfigureAwait(false);
        bool inboxPresent = await TableExistsAsync(connection, "sereinwhile.inbox_item").ConfigureAwait(false);
        bool radarDiscoveryPresent = await TableExistsAsync(connection, "sereinwhile.radar_discovery").ConfigureAwait(false);
        bool radarTopicPresent = await TableExistsAsync(connection, "sereinwhile.radar_topic").ConfigureAwait(false);
        if (!outboxPresent
            && !cognitivePresent
            && !inboxPresent
            && !radarDiscoveryPresent
            && !radarTopicPresent)
        {
            throw new AdminStoreUnavailableException("No known Sereinwhile retention tables are present.");
        }

        var tables = new List<RetentionTableResult>();
        tables.Add(await RunOutboxAsync(
            connection,
            tenantId,
            cutoff,
            batchSize,
            maxBatches,
            apply,
            outboxPresent,
            effectPresent,
            receiptPresent).ConfigureAwait(false));
        tables.Add(await RunSimpleTableAsync(
            connection,
            "cognitive_event",
            CognitiveCriteria,
            CognitiveCountSql,
            CognitiveDeleteSql,
            config.OwnerUserId,
            cutoff,
            batchSize,
            maxBatches,
            apply,
            cognitivePresent).ConfigureAwait(false));
        tables.Add(await RunSimpleTableAsync(
            connection,
            "inbox_item",
            InboxCriteria,
            InboxCountSql,
            InboxDeleteSql,
            config.OwnerUserId,
            cutoff,
            batchSize,
            maxBatches,
            apply,
            inboxPresent).ConfigureAwait(false));
        tables.Add(await RunSimpleTableAsync(
            connection,
            "radar_discovery",
            RadarDiscoveryCriteria,
            RadarDiscoveryCountSql,
            RadarDiscoveryDeleteSql,
            config.OwnerUserId,
            cutoff,
            batchSize,
            maxBatches,
            apply,
            radarDiscoveryPresent && radarTopicPresent).ConfigureAwait(false));
        tables.Add(await RunSimpleTableAsync(
            connection,
            "radar_topic",
            RadarTopicCriteria,
            RadarTopicCountSql,
            RadarTopicDeleteSql,
            config.OwnerUserId,
            cutoff,
            batchSize,
            maxBatches,
            apply,
            radarDiscoveryPresent && radarTopicPresent).ConfigureAwait(false));

        long totalDeleted = tables.Sum(table => table.Deleted);
        foreach (RetentionTableResult table in tables)
        {
            if (table.Dependents is not null)
            {
                totalDeleted += table.Dependents.Values.Sum();
            }
        }

        var report = new RetentionReport(
            DryRun: !apply,
            Applied: apply,
            Cutoff: cutoff,
            Days: days,
            BatchSize: batchSize,
            MaxBatches: maxBatches,
            Tables: tables,
            TotalDeletedRows: totalDeleted);
        Console.WriteLine(JsonSerializer.Serialize(report, AdminCli.JsonOptions));
        return 0;
    }

    private static async Task<RetentionTableResult> RunOutboxAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        DateTimeOffset cutoff,
        int batchSize,
        int maxBatches,
        bool apply,
        bool outboxPresent,
        bool effectPresent,
        bool receiptPresent)
    {
        if (!outboxPresent)
        {
            return new RetentionTableResult("outbox", OutboxCriteria, false, 0, 0, 0, 0, false, null);
        }

        await using (var count = new NpgsqlCommand(OutboxCountSql, connection))
        {
            count.Parameters.AddWithValue("tenant", tenantId);
            AddTimestamp(count, "cutoff", cutoff);
            long eligible = ReadCount(await count.ExecuteScalarAsync().ConfigureAwait(false));
            if (!apply)
            {
                return new RetentionTableResult("outbox", OutboxCriteria, true, eligible, 0, eligible, 0, false, null);
            }
        }

        long deleted = 0;
        long deletedEffects = 0;
        long deletedReceipts = 0;
        int batches = 0;
        for (int batch = 0; batch < maxBatches; batch++)
        {
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            var ids = new List<Guid>(batchSize);
            await using (var select = new NpgsqlCommand(OutboxSelectSql, connection, transaction))
            {
                select.Parameters.AddWithValue("tenant", tenantId);
                AddTimestamp(select, "cutoff", cutoff);
                select.Parameters.AddWithValue("limit", batchSize);
                await using NpgsqlDataReader reader = await select.ExecuteReaderAsync().ConfigureAwait(false);
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    ids.Add(reader.GetGuid(0));
                }
            }

            if (ids.Count == 0)
            {
                await transaction.CommitAsync().ConfigureAwait(false);
                break;
            }

            Guid[] eventIds = ids.ToArray();
            int effects = 0;
            if (effectPresent)
            {
                await using var deleteEffects = new NpgsqlCommand(
                    "DELETE FROM sereinwhile.projection_effect WHERE tenant_id = @tenant AND event_id = ANY(@ids)",
                    connection,
                    transaction);
                deleteEffects.Parameters.AddWithValue("tenant", tenantId);
                deleteEffects.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
                {
                    Value = eventIds,
                });
                effects = await deleteEffects.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            int receipts = 0;
            if (receiptPresent)
            {
                await using var deleteReceipts = new NpgsqlCommand(
                    "DELETE FROM sereinwhile.consumer_receipt WHERE tenant_id = @tenant AND event_id = ANY(@ids)",
                    connection,
                    transaction);
                deleteReceipts.Parameters.AddWithValue("tenant", tenantId);
                deleteReceipts.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
                {
                    Value = eventIds,
                });
                receipts = await deleteReceipts.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            int removed;
            await using (var deleteOutbox = new NpgsqlCommand(
                "DELETE FROM sereinwhile.outbox WHERE tenant_id = @tenant AND event_id = ANY(@ids)",
                connection,
                transaction))
            {
                deleteOutbox.Parameters.AddWithValue("tenant", tenantId);
                deleteOutbox.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
                {
                    Value = eventIds,
                });
                removed = await deleteOutbox.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            if (removed != ids.Count)
            {
                await transaction.RollbackAsync().ConfigureAwait(false);
                throw new AdminStoreUnavailableException("An outbox retention batch changed concurrently.");
            }

            await transaction.CommitAsync().ConfigureAwait(false);
            batches++;
            deleted += removed;
            deletedEffects += effects;
            deletedReceipts += receipts;
            if (removed < batchSize)
            {
                break;
            }
        }

        long remaining = await CountOutboxAsync(connection, tenantId, cutoff).ConfigureAwait(false);
        var dependents = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["projection_effect"] = deletedEffects,
            ["consumer_receipt"] = deletedReceipts,
        };
        return new RetentionTableResult(
            "outbox",
            OutboxCriteria,
            true,
            deleted + remaining,
            deleted,
            remaining,
            batches,
            remaining > 0,
            dependents);
    }

    private static async Task<RetentionTableResult> RunSimpleTableAsync(
        NpgsqlConnection connection,
        string table,
        string criteria,
        string countSql,
        string deleteSql,
        string ownerUserId,
        DateTimeOffset cutoff,
        int batchSize,
        int maxBatches,
        bool apply,
        bool present)
    {
        if (!present)
        {
            return new RetentionTableResult(table, criteria, false, 0, 0, 0, 0, false, null);
        }

        long eligible = await CountSimpleAsync(connection, countSql, ownerUserId, cutoff).ConfigureAwait(false);
        if (!apply)
        {
            return new RetentionTableResult(table, criteria, true, eligible, 0, eligible, 0, false, null);
        }

        long deleted = 0;
        int batches = 0;
        for (int batch = 0; batch < maxBatches; batch++)
        {
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            int removed;
            await using (var delete = new NpgsqlCommand(deleteSql, connection, transaction))
            {
                delete.Parameters.AddWithValue("owner", ownerUserId);
                AddTimestamp(delete, "cutoff", cutoff);
                delete.Parameters.AddWithValue("limit", batchSize);
                removed = await delete.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            await transaction.CommitAsync().ConfigureAwait(false);
            if (removed == 0)
            {
                break;
            }

            batches++;
            deleted += removed;
            if (removed < batchSize)
            {
                break;
            }
        }

        long remaining = await CountSimpleAsync(connection, countSql, ownerUserId, cutoff).ConfigureAwait(false);
        return new RetentionTableResult(
            table,
            criteria,
            true,
            deleted + remaining,
            deleted,
            remaining,
            batches,
            remaining > 0,
            null);
    }

    private static async Task<long> CountOutboxAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        DateTimeOffset cutoff)
    {
        await using var count = new NpgsqlCommand(OutboxCountSql, connection);
        count.Parameters.AddWithValue("tenant", tenantId);
        AddTimestamp(count, "cutoff", cutoff);
        return ReadCount(await count.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static async Task<long> CountSimpleAsync(
        NpgsqlConnection connection,
        string sql,
        string ownerUserId,
        DateTimeOffset cutoff)
    {
        await using var count = new NpgsqlCommand(sql, connection);
        count.Parameters.AddWithValue("owner", ownerUserId);
        AddTimestamp(count, "cutoff", cutoff);
        return ReadCount(await count.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection connection, string qualifiedTable)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection);
        command.Parameters.AddWithValue("name", qualifiedTable);
        object? result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is true;
    }

    private static long ReadCount(object? value) => value is long count ? count : 0;

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });
    }

    private static bool ReadFlag(IReadOnlyDictionary<string, string?> options, string name)
    {
        if (!options.TryGetValue(name, out string? value))
        {
            return false;
        }

        if (value is not null)
        {
            throw new AdminUsageException($"--{name} does not take a value.");
        }

        return true;
    }

    private static int ReadNumber(
        IReadOnlyDictionary<string, string?> options,
        string optionName,
        string? environmentName,
        int fallback,
        int minimum,
        int maximum)
    {
        string? raw;
        string source;
        if (options.TryGetValue(optionName, out string? optionValue))
        {
            raw = optionValue;
            source = $"--{optionName}";
        }
        else if (environmentName is not null
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(environmentName)))
        {
            raw = Environment.GetEnvironmentVariable(environmentName)!.Trim();
            source = environmentName;
        }
        else
        {
            return fallback;
        }

        if (raw is null
            || !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < minimum
            || value > maximum)
        {
            throw new AdminUsageException($"{source} must be an integer between {minimum} and {maximum}.");
        }

        return value;
    }

    private static void CheckOptions(
        IReadOnlyDictionary<string, string?> options,
        params string[] allowed)
    {
        foreach (string key in options.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw new AdminUsageException($"Unknown option '--{key}'.");
            }
        }
    }

    private sealed record RetentionReport(
        bool DryRun,
        bool Applied,
        DateTimeOffset Cutoff,
        int Days,
        int BatchSize,
        int MaxBatches,
        IReadOnlyList<RetentionTableResult> Tables,
        long TotalDeletedRows);

    private sealed record RetentionTableResult(
        string Table,
        string Criteria,
        bool Present,
        long Eligible,
        long Deleted,
        long Remaining,
        int Batches,
        bool Truncated,
        IReadOnlyDictionary<string, long>? Dependents);
}
