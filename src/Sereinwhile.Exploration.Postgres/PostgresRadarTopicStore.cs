using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Exploration.Postgres;

public enum RadarTopicError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Conflict,
}

public sealed record RadarTopicResult(RadarTopicError Error, ResearchTopic? Topic = null);

/// <summary>
/// Durable owner/Agent-scoped Radar research topics over the SW-0014 schema.
/// Topics are opt-in and explicitly budgeted; the store never widens a topic's
/// source classes, deadline or budget.
/// </summary>
public sealed class PostgresRadarTopicStore : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    public PostgresRadarTopicStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<RadarTopicResult> CreateAsync(
        ResearchTopic topic,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (topic is null || !ValidateTopic(topic) || now == default || topic.Budget.Deadline <= now)
        {
            return new RadarTopicResult(RadarTopicError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.radar_topic (
                owner_user_id, agent_id, topic_id, question, allowed_source_classes,
                max_sources, max_discoveries, deadline, min_confidence, opted_in,
                expires_at, last_explored_at, created_at, updated_at)
            VALUES (
                @owner, @agent, @topic, @question, @classes,
                @maxSources, @maxDiscoveries, @deadline, @minConfidence, @optedIn,
                @expiresAt, @lastExploredAt, @createdAt, @updatedAt)
            ON CONFLICT (owner_user_id, agent_id, topic_id) DO NOTHING
            """,
            connection);
        AddScope(insert, topic.OwnerUserId, topic.AgentId, topic.TopicId);
        insert.Parameters.AddWithValue("question", topic.Question);
        insert.Parameters.Add(new NpgsqlParameter("classes", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(topic.AllowedSourceClasses, JsonOptions),
        });
        insert.Parameters.AddWithValue("maxSources", topic.Budget.MaxSources);
        insert.Parameters.AddWithValue("maxDiscoveries", topic.Budget.MaxDiscoveries);
        AddTimestamp(insert, "deadline", topic.Budget.Deadline);
        insert.Parameters.AddWithValue("minConfidence", topic.Budget.MinConfidence);
        insert.Parameters.AddWithValue("optedIn", topic.OptedIn);
        AddTimestamp(insert, "expiresAt", topic.ExpiresAt);
        AddTimestamp(insert, "lastExploredAt", topic.LastExploredAt);
        AddTimestamp(insert, "createdAt", now);
        AddTimestamp(insert, "updatedAt", now);
        int affected = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new RadarTopicResult(RadarTopicError.Conflict)
            : new RadarTopicResult(RadarTopicError.None, topic with { LastExploredAt = topic.LastExploredAt });
    }

    public async ValueTask<RadarTopicResult> GetAsync(
        string ownerUserId,
        Guid agentId,
        Guid topicId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || topicId == Guid.Empty)
        {
            return new RadarTopicResult(RadarTopicError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent AND topic_id = @topic",
            connection);
        AddScope(select, ownerUserId, agentId, topicId);
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new RadarTopicResult(RadarTopicError.None, ReadTopic(reader, ownerUserId, agentId, topicId))
            : new RadarTopicResult(RadarTopicError.NotFound);
    }

    public async ValueTask<IReadOnlyList<ResearchTopic>> ListAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return Array.Empty<ResearchTopic>();
        }

        return await QueryAsync(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent ORDER BY created_at, topic_id",
            ownerUserId,
            agentId,
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<ResearchTopic>> ListOptedInAsync(
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId))
        {
            return Array.Empty<ResearchTopic>();
        }

        return await QueryAsync(
            $"{SelectColumns} WHERE owner_user_id = @owner AND opted_in = true ORDER BY created_at, topic_id",
            ownerUserId,
            agentId: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<RadarTopicResult> SetOptedInAsync(
        string ownerUserId,
        Guid agentId,
        Guid topicId,
        bool optedIn,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || topicId == Guid.Empty
            || now == default)
        {
            return new RadarTopicResult(RadarTopicError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.radar_topic
            SET opted_in = @optedIn, updated_at = @updatedAt
            WHERE owner_user_id = @owner AND agent_id = @agent AND topic_id = @topic
            """,
            connection,
            transaction))
        {
            AddScope(update, ownerUserId, agentId, topicId);
            update.Parameters.AddWithValue("optedIn", optedIn);
            AddTimestamp(update, "updatedAt", now);
            int affected = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new RadarTopicResult(RadarTopicError.NotFound);
            }
        }

        ResearchTopic? topic;
        await using (var select = new NpgsqlCommand(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent AND topic_id = @topic",
            connection,
            transaction))
        {
            AddScope(select, ownerUserId, agentId, topicId);
            await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            topic = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? ReadTopic(reader, ownerUserId, agentId, topicId)
                : null;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return topic is null
            ? new RadarTopicResult(RadarTopicError.NotFound)
            : new RadarTopicResult(RadarTopicError.None, topic);
    }

    public async ValueTask MarkExploredAsync(
        string ownerUserId,
        Guid agentId,
        Guid topicId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || topicId == Guid.Empty || at == default)
        {
            return;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.radar_topic
            SET last_explored_at = @at, updated_at = @at
            WHERE owner_user_id = @owner AND agent_id = @agent AND topic_id = @topic
            """,
            connection);
        AddScope(update, ownerUserId, agentId, topicId);
        AddTimestamp(update, "at", at);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private async Task<IReadOnlyList<ResearchTopic>> QueryAsync(
        string sql,
        string ownerUserId,
        Guid? agentId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(sql, connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        if (agentId is not null)
        {
            select.Parameters.AddWithValue("agent", agentId.Value);
        }

        var topics = new List<ResearchTopic>();
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Guid agent = reader.GetGuid(1);
            Guid topicId = reader.GetGuid(2);
            topics.Add(ReadTopic(reader, ownerUserId, agent, topicId));
        }

        return topics;
    }

    private const string SelectColumns =
        "SELECT owner_user_id, agent_id, topic_id, question, allowed_source_classes::text, "
        + "max_sources, max_discoveries, deadline, min_confidence, opted_in, expires_at, last_explored_at "
        + "FROM sereinwhile.radar_topic";

    private static ResearchTopic ReadTopic(
        NpgsqlDataReader reader,
        string ownerUserId,
        Guid agentId,
        Guid topicId)
    {
        string question = reader.GetString(3);
        IReadOnlyList<string> classes;
        try
        {
            classes = JsonSerializer.Deserialize<IReadOnlyList<string>>(reader.GetString(4), JsonOptions)
                ?? Array.Empty<string>();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The stored Radar topic source classes are invalid.");
        }

        var budget = new ExplorationBudget(
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetDouble(8));
        return new ResearchTopic(
            topicId,
            ownerUserId,
            agentId,
            question,
            classes,
            budget,
            reader.GetBoolean(9),
            reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11));
    }

    private static bool ValidateTopic(ResearchTopic topic) =>
        IsIdentifier(topic.OwnerUserId)
        && topic.TopicId != Guid.Empty
        && topic.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(topic.Question)
        && topic.Question.Length <= 2_000
        && topic.AllowedSourceClasses is not null
        && topic.AllowedSourceClasses.Count is > 0 and <= 16
        && topic.AllowedSourceClasses.All(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 128)
        && topic.Budget is not null
        && topic.Budget.MaxSources is > 0 and <= 32
        && topic.Budget.MaxDiscoveries is > 0 and <= 200
        && topic.Budget.Deadline != default
        && double.IsFinite(topic.Budget.MinConfidence)
        && topic.Budget.MinConfidence is >= 0 and <= 1;

    private static void AddScope(NpgsqlCommand command, string ownerUserId, Guid agentId, Guid topicId)
    {
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("topic", topicId);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
