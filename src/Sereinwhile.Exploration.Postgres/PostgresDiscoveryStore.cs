using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Exploration.Postgres;

public sealed record DiscoveryWriteResult(int Inserted, int Skipped);

/// <summary>
/// PostgreSQL-backed Radar discovery projection over the SW-0014 schema. The
/// caller applies the schema; this adapter performs no migration. A run's
/// discoveries are inserted in one transaction; a replayed URL or discovery id
/// is skipped rather than duplicated.
/// </summary>
public sealed class PostgresDiscoveryStore : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresDiscoveryStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<DiscoveryWriteResult> SaveAsync(
        IReadOnlyList<Discovery> discoveries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(discoveries);
        if (discoveries.Any(discovery => !Validate(discovery)))
        {
            throw new ArgumentException("A discovery is invalid.", nameof(discoveries));
        }

        if (discoveries.Count == 0)
        {
            return new DiscoveryWriteResult(0, 0);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        int inserted = 0;
        foreach (Discovery discovery in discoveries)
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.radar_discovery (
                    owner_user_id, agent_id, topic_id, discovery_id, url, title,
                    content_hash, published_at, observed_at, confidence, source_class)
                VALUES (
                    @owner, @agent, @topic, @discovery, @url, @title,
                    @hash, @publishedAt, @observedAt, @confidence, @sourceClass)
                ON CONFLICT DO NOTHING
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("owner", discovery.OwnerUserId);
            command.Parameters.AddWithValue("agent", discovery.AgentId);
            command.Parameters.AddWithValue("topic", discovery.TopicId);
            command.Parameters.AddWithValue("discovery", discovery.DiscoveryId);
            command.Parameters.AddWithValue("url", discovery.Url);
            command.Parameters.AddWithValue("title", discovery.Title);
            command.Parameters.AddWithValue("hash", discovery.ContentHash);
            AddTimestamp(command, "publishedAt", discovery.PublishedAt);
            AddTimestamp(command, "observedAt", discovery.ObservedAt);
            command.Parameters.AddWithValue("confidence", discovery.Confidence);
            command.Parameters.AddWithValue("sourceClass", discovery.SourceClass);
            inserted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DiscoveryWriteResult(inserted, discoveries.Count - inserted);
    }

    public async ValueTask<IReadOnlyList<Discovery>> ListAsync(
        string ownerUserId,
        Guid agentId,
        Guid topicId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || topicId == Guid.Empty)
        {
            return Array.Empty<Discovery>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT discovery_id, url, title, content_hash, published_at, observed_at,
                   confidence, source_class
            FROM sereinwhile.radar_discovery
            WHERE owner_user_id = @owner AND agent_id = @agent AND topic_id = @topic
            ORDER BY published_at, discovery_id
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("topic", topicId);

        var discoveries = new List<Discovery>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            discoveries.Add(new Discovery(
                reader.GetGuid(0),
                topicId,
                ownerUserId,
                agentId,
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                ToOffset(reader.GetDateTime(4)),
                ToOffset(reader.GetDateTime(5)),
                reader.GetDouble(6),
                reader.GetString(7)));
        }

        return discoveries;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static bool Validate(Discovery discovery)
    {
        if (discovery is null
            || !IsIdentifier(discovery.OwnerUserId)
            || discovery.AgentId == Guid.Empty
            || discovery.TopicId == Guid.Empty
            || discovery.DiscoveryId == Guid.Empty
            || !Uri.TryCreate(discovery.Url, UriKind.Absolute, out Uri? url)
            || url.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(url.UserInfo)
            || string.IsNullOrWhiteSpace(discovery.Title)
            || discovery.Title.Length > 512
            || discovery.ContentHash is not { Length: >= 32 and <= 128 }
            || !discovery.ContentHash.All(char.IsAsciiHexDigit)
            || discovery.PublishedAt == default
            || discovery.ObservedAt == default
            || discovery.PublishedAt > discovery.ObservedAt
            || !double.IsFinite(discovery.Confidence)
            || discovery.Confidence is < 0 or > 1
            || string.IsNullOrWhiteSpace(discovery.SourceClass)
            || discovery.SourceClass.Length > 128)
        {
            return false;
        }

        return true;
    }

    private static bool IsIdentifier(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });
}
