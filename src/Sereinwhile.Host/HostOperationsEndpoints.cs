using Npgsql;
using Sereinwhile.ModelProvider;
using Sereinwhile.Schema;

namespace Sereinwhile.Host;

public sealed record ReadinessLoopsDto(
    bool DreamingEnabled,
    bool CognitiveEnabled,
    bool RadarEnabled,
    bool WorldWatchEnabled);

public sealed record ReadinessChecksDto(
    bool Database,
    bool Migrations,
    bool ProviderRouteConfigured,
    bool ProviderRouteValid,
    bool ProviderSecretAvailable,
    bool ProviderReady,
    bool Outbox,
    ReadinessLoopsDto Loops);

public sealed record ReadinessDto(string Status, ReadinessChecksDto Checks);

public sealed record OutboxStatsDto(long Pending, long Processed, long Receipts, long Effects);

public sealed record InboxStatsDto(
    long Total,
    long Queued,
    long Deferred,
    long Delivered,
    long Read,
    long Suppressed);

public sealed record CognitionStatsDto(long Agents, long Events, long Commits);

public sealed record LoopConfigItemDto(bool Enabled, int? IntervalSeconds);

public sealed record LoopConfigDto(
    LoopConfigItemDto Dreaming,
    LoopConfigItemDto Cognitive,
    LoopConfigItemDto Radar,
    LoopConfigItemDto WorldWatch);

public sealed record OperationsStatsDto(
    OutboxStatsDto Outbox,
    InboxStatsDto Inbox,
    CognitionStatsDto Cognition,
    LoopConfigDto Loops);

public static class HostReadinessEvaluator
{
    public const string Ready = "ready";
    public const string Degraded = "degraded";
    public const string Unavailable = "unavailable";

    public static async Task<ReadinessDto> EvaluateAsync(
        HostConfiguration configuration,
        IProviderSecretResolver secretResolver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(secretResolver);

        bool database = false;
        bool migrations = false;
        bool outbox = false;
        try
        {
            await using var connection = new NpgsqlConnection(configuration.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var ping = new NpgsqlCommand("SELECT 1", connection))
            {
                await ping.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                database = true;
            }

            try
            {
                var applied = new Dictionary<int, string>();
                await using (var query = new NpgsqlCommand(
                    "SELECT version, name FROM sereinwhile.schema_migration",
                    connection))
                await using (NpgsqlDataReader reader = await query
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        applied[reader.GetInt32(0)] = reader.GetString(1);
                    }
                }

                IReadOnlyList<SchemaMigrationDefinition> expected = HostSchemaMigrations.All;
                migrations = expected.Count > 0
                    && applied.Count == expected.Count
                    && expected.All(migration =>
                        applied.TryGetValue(migration.Version, out string? name)
                        && string.Equals(name, migration.Name, StringComparison.Ordinal));
            }
            catch (NpgsqlException)
            {
                migrations = false;
            }

            try
            {
                await using var query = new NpgsqlCommand(
                    "SELECT to_regclass('sereinwhile.outbox') IS NOT NULL",
                    connection);
                outbox = (bool)(await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
            }
            catch (NpgsqlException)
            {
                outbox = false;
            }
        }
        catch (NpgsqlException)
        {
            database = false;
            migrations = false;
            outbox = false;
        }

        ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(configuration, secretResolver);
        var loops = new ReadinessLoopsDto(
            configuration.DreamingIntervalSeconds is not null,
            configuration.CognitiveIntervalSeconds is not null,
            configuration.RadarIntervalSeconds is not null,
            configuration.WorldWatchConfigFile is not null);
        string status = !database || !migrations
            ? Unavailable
            : !readiness.Ready || !outbox
                ? Degraded
                : Ready;
        return new ReadinessDto(
            status,
            new ReadinessChecksDto(
                database,
                migrations,
                readiness.Configured,
                readiness.RouteValid,
                readiness.SecretAvailable,
                readiness.Ready,
                outbox,
                loops));
    }
}

public static class HostOperationsStatsReader
{
    public static async Task<OperationsStatsDto> ReadAsync(
        HostConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Guid tenantId = HostTenant.ForOwner(configuration.OwnerUserId);
        await using var connection = new NpgsqlConnection(configuration.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        long outboxPending = 0;
        long outboxProcessed = 0;
        long receipts = 0;
        long effects = 0;
        await using (var command = new NpgsqlCommand(
            """
            SELECT
                (SELECT count(*) FROM sereinwhile.outbox WHERE tenant_id = @tenant AND processed = false),
                (SELECT count(*) FROM sereinwhile.outbox WHERE tenant_id = @tenant AND processed = true),
                (SELECT count(*) FROM sereinwhile.consumer_receipt WHERE tenant_id = @tenant),
                (SELECT count(*) FROM sereinwhile.projection_effect WHERE tenant_id = @tenant)
            """,
            connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            await using NpgsqlDataReader reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                outboxPending = reader.GetInt64(0);
                outboxProcessed = reader.GetInt64(1);
                receipts = reader.GetInt64(2);
                effects = reader.GetInt64(3);
            }
        }

        long inboxTotal = 0;
        long inboxQueued = 0;
        long inboxDeferred = 0;
        long inboxDelivered = 0;
        long inboxRead = 0;
        long inboxSuppressed = 0;
        await using (var command = new NpgsqlCommand(
            """
            SELECT status, count(*)
            FROM sereinwhile.inbox_item
            WHERE owner_user_id = @owner
            GROUP BY status
            """,
            connection))
        {
            command.Parameters.AddWithValue("owner", configuration.OwnerUserId);
            await using NpgsqlDataReader reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string status = reader.GetString(0);
                long count = reader.GetInt64(1);
                inboxTotal += count;
                switch (status)
                {
                    case "Queued":
                        inboxQueued += count;
                        break;
                    case "Deferred":
                        inboxDeferred += count;
                        break;
                    case "Delivered":
                        inboxDelivered += count;
                        break;
                    case "Read":
                        inboxRead += count;
                        break;
                    case "Suppressed":
                        inboxSuppressed += count;
                        break;
                }
            }
        }

        long cognitionAgents = 0;
        long cognitionEvents = 0;
        long cognitionCommits = 0;
        await using (var command = new NpgsqlCommand(
            """
            SELECT
                (SELECT count(*) FROM sereinwhile.cognitive_state WHERE owner_user_id = @owner),
                (SELECT count(*) FROM sereinwhile.cognitive_event WHERE owner_user_id = @owner),
                (SELECT count(*) FROM sereinwhile.cognitive_commit WHERE owner_user_id = @owner)
            """,
            connection))
        {
            command.Parameters.AddWithValue("owner", configuration.OwnerUserId);
            await using NpgsqlDataReader reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cognitionAgents = reader.GetInt64(0);
                cognitionEvents = reader.GetInt64(1);
                cognitionCommits = reader.GetInt64(2);
            }
        }

        return new OperationsStatsDto(
            new OutboxStatsDto(outboxPending, outboxProcessed, receipts, effects),
            new InboxStatsDto(
                inboxTotal,
                inboxQueued,
                inboxDeferred,
                inboxDelivered,
                inboxRead,
                inboxSuppressed),
            new CognitionStatsDto(cognitionAgents, cognitionEvents, cognitionCommits),
            new LoopConfigDto(
                new LoopConfigItemDto(
                    configuration.DreamingIntervalSeconds is not null,
                    configuration.DreamingIntervalSeconds),
                new LoopConfigItemDto(
                    configuration.CognitiveIntervalSeconds is not null,
                    configuration.CognitiveIntervalSeconds),
                new LoopConfigItemDto(
                    configuration.RadarIntervalSeconds is not null,
                    configuration.RadarIntervalSeconds),
                new LoopConfigItemDto(
                    configuration.WorldWatchConfigFile is not null,
                    IntervalSeconds: null)));
    }
}

internal static class HostOperationsEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/readiness",
            async (
                IProviderSecretResolver secrets,
                CancellationToken cancellationToken) =>
            {
                ReadinessDto readiness = await HostReadinessEvaluator
                    .EvaluateAsync(configuration, secrets, cancellationToken)
                    .ConfigureAwait(false);
                return readiness.Status == HostReadinessEvaluator.Ready
                    ? Results.Ok(readiness)
                    : Results.Json(readiness, statusCode: StatusCodes.Status503ServiceUnavailable);
            });

        app.MapGet(
            "/api/management/stats",
            async (
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await HostManagementEndpoints.RequireManagementAsync(
                        context,
                        configuration,
                        authService,
                        cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                try
                {
                    OperationsStatsDto stats = await HostOperationsStatsReader
                        .ReadAsync(configuration, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(stats);
                }
                catch (NpgsqlException)
                {
                    return Results.Json(
                        new ApiError("StoreFailure", "The statistics store is unavailable."),
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });
    }
}
