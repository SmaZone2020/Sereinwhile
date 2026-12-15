using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.ControlPlane;
using Sereinwhile.Mind;

namespace Sereinwhile.Host;

public enum MindStateUpdateError
{
    None = 0,
    VersionConflict,
    StoreFailure,
}

public enum JournalStoreError
{
    None = 0,
    Duplicate,
    StoreFailure,
}

public sealed record JournalStoreResult(JournalStoreError Error, JournalEntry? Entry = null);

public sealed record JournalQuery(
    string? Kind,
    string? Source,
    string? Evidence,
    JournalVisibility? Visibility,
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Cursor,
    int Limit);

public sealed record JournalPage(IReadOnlyList<JournalEntry> Entries, string? NextCursor);

public sealed class PostgresMindStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public PostgresMindStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task<MindSnapshot?> GetStateAsync(
        MindScope scope,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT version, values, updated_at
            FROM sereinwhile.mind_snapshot
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection);
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        Dictionary<string, string> values =
            JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1), JsonOptions) ?? [];
        return new MindSnapshot(
            scope,
            values,
            reader.GetInt64(0),
            ToDateTimeOffset(reader.GetDateTime(2)));
    }

    public async Task<(MindStateUpdateError Error, MindSnapshot? Snapshot)> UpdateStateAsync(
        MindScope scope,
        IReadOnlyDictionary<string, string> values,
        long expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        string valuesJson = JsonSerializer.Serialize(values, JsonOptions);
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            long nextVersion = expectedVersion + 1;
            if (expectedVersion == 0)
            {
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.mind_snapshot (owner_user_id, agent_id, version, values, updated_at)
                    VALUES (@owner, @agent, 1, @values, @now)
                    ON CONFLICT (owner_user_id, agent_id) DO NOTHING
                    """,
                    connection);
                AddStateParameters(insert, scope, valuesJson, now);
                int affected = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (affected == 0)
                {
                    return (MindStateUpdateError.VersionConflict, null);
                }

                return (MindStateUpdateError.None, new MindSnapshot(scope, new Dictionary<string, string>(values), 1, now));
            }

            await using var update = new NpgsqlCommand(
                """
                UPDATE sereinwhile.mind_snapshot
                SET version = @nextVersion, values = @values, updated_at = @now
                WHERE owner_user_id = @owner AND agent_id = @agent AND version = @expectedVersion
                """,
                connection);
            AddStateParameters(update, scope, valuesJson, now);
            update.Parameters.AddWithValue("nextVersion", nextVersion);
            update.Parameters.AddWithValue("expectedVersion", expectedVersion);
            int updated = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (updated == 0)
            {
                return (MindStateUpdateError.VersionConflict, null);
            }

            return (MindStateUpdateError.None, new MindSnapshot(scope, new Dictionary<string, string>(values), nextVersion, now));
        }
        catch (NpgsqlException)
        {
            return (MindStateUpdateError.StoreFailure, null);
        }
    }

    public async Task<JournalStoreResult> AddJournalAsync(
        JournalEntry entry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.mind_journal_entry (
                    owner_user_id, agent_id, entry_id, kind, source, content, tags, evidence_refs,
                    visibility, created_at)
                VALUES (
                    @owner, @agent, @entryId, @kind, @source, @content, @tags, @evidence, @visibility, @createdAt)
                ON CONFLICT (owner_user_id, agent_id, entry_id) DO NOTHING
                """,
                connection);
            command.Parameters.AddWithValue("owner", entry.Scope.OwnerUserId);
            command.Parameters.AddWithValue("agent", entry.Scope.AgentId);
            command.Parameters.AddWithValue("entryId", entry.EntryId);
            command.Parameters.AddWithValue("kind", entry.Kind);
            command.Parameters.AddWithValue("source", entry.Source);
            command.Parameters.AddWithValue("content", entry.Content);
            command.Parameters.Add(new NpgsqlParameter("tags", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(entry.Tags, JsonOptions),
            });
            command.Parameters.Add(new NpgsqlParameter("evidence", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(entry.EvidenceRefs ?? Array.Empty<string>(), JsonOptions),
            });
            command.Parameters.AddWithValue("visibility", entry.Visibility.ToString());
            AddTimestamp(command, "createdAt", entry.CreatedAt);
            int inserted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return inserted == 0
                ? new JournalStoreResult(JournalStoreError.Duplicate)
                : new JournalStoreResult(JournalStoreError.None, entry);
        }
        catch (NpgsqlException)
        {
            return new JournalStoreResult(JournalStoreError.StoreFailure);
        }
    }

    public async Task<JournalPage> ListJournalAsync(
        MindScope scope,
        JournalQuery query,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset? beforeTime = null;
        Guid beforeId = Guid.Empty;
        if (query.Cursor is not null)
        {
            if (!TryParseJournalCursor(query.Cursor, out DateTimeOffset parsedTime, out Guid parsedId))
            {
                throw new ArgumentException("The journal cursor is invalid.");
            }

            beforeTime = parsedTime;
            beforeId = parsedId;
        }

        var sql = new StringBuilder(
            """
            SELECT entry_id, kind, source, content, tags, evidence_refs, visibility, created_at
            FROM sereinwhile.mind_journal_entry
            WHERE owner_user_id = @owner AND agent_id = @agent
            """);
        if (query.Kind is not null)
        {
            sql.Append(" AND kind = @kind");
        }

        if (query.Source is not null)
        {
            sql.Append(" AND source = @source");
        }

        if (query.Evidence is not null)
        {
            sql.Append(" AND evidence_refs @> @evidence");
        }

        if (query.Visibility is not null)
        {
            sql.Append(" AND visibility = @visibility");
        }

        if (query.From is not null)
        {
            sql.Append(" AND created_at >= @from");
        }

        if (query.To is not null)
        {
            sql.Append(" AND created_at <= @to");
        }

        if (beforeTime is not null)
        {
            sql.Append(" AND (created_at, entry_id) < (@beforeTime, @beforeId)");
        }

        sql.Append(" ORDER BY created_at DESC, entry_id DESC LIMIT @take");

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql.ToString(), connection);
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
        if (query.Kind is not null)
        {
            command.Parameters.AddWithValue("kind", query.Kind);
        }

        if (query.Source is not null)
        {
            command.Parameters.AddWithValue("source", query.Source);
        }

        if (query.Evidence is not null)
        {
            command.Parameters.Add(new NpgsqlParameter("evidence", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(new[] { query.Evidence }, JsonOptions),
            });
        }

        if (query.Visibility is not null)
        {
            command.Parameters.AddWithValue("visibility", query.Visibility.Value.ToString());
        }

        if (query.From is not null)
        {
            AddTimestamp(command, "from", query.From.Value);
        }

        if (query.To is not null)
        {
            AddTimestamp(command, "to", query.To.Value);
        }

        if (beforeTime is not null)
        {
            AddTimestamp(command, "beforeTime", beforeTime.Value);
            command.Parameters.AddWithValue("beforeId", beforeId);
        }

        command.Parameters.AddWithValue("take", query.Limit + 1);
        var entries = new List<JournalEntry>(query.Limit + 1);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(new JournalEntry(
                reader.GetFieldValue<Guid>(0),
                scope,
                reader.GetString(3),
                JsonSerializer.Deserialize<string[]>(reader.GetString(4), JsonOptions) ?? [],
                Enum.Parse<JournalVisibility>(reader.GetString(6)),
                ToDateTimeOffset(reader.GetDateTime(7)),
                reader.GetString(1),
                reader.GetString(2),
                JsonSerializer.Deserialize<string[]>(reader.GetString(5), JsonOptions) ?? []));
        }

        string? nextCursor = null;
        if (entries.Count > query.Limit)
        {
            entries.RemoveAt(query.Limit);
            JournalEntry last = entries[^1];
            nextCursor = FormatJournalCursor(last.CreatedAt, last.EntryId);
        }

        return new JournalPage(entries, nextCursor);
    }

    public static bool TryParseJournalCursor(string cursor, out DateTimeOffset createdAt, out Guid entryId)
    {
        createdAt = default;
        entryId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 128)
        {
            return false;
        }

        int separator = cursor.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == cursor.Length - 1)
        {
            return false;
        }

        if (!long.TryParse(cursor[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            || ticks <= 0
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParse(cursor[(separator + 1)..], out entryId)
            || entryId == Guid.Empty)
        {
            return false;
        }

        createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    private static string FormatJournalCursor(DateTimeOffset createdAt, Guid entryId) =>
        $"{createdAt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)}:{entryId:D}";

    private static void AddStateParameters(
        NpgsqlCommand command,
        MindScope scope,
        string valuesJson,
        DateTimeOffset now)
    {
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
        command.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Jsonb)
        {
            Value = valuesJson,
        });
        AddTimestamp(command, "now", now);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public enum PromptStoreError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Duplicate,
    InvalidState,
    NotReviewed,
    StoreFailure,
}

public sealed record PromptVersionRecord(
    Guid PromptId,
    string OwnerUserId,
    Guid AgentId,
    string Name,
    int Version,
    string Content,
    string ContentHash,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt);

public sealed record PromptStoreResult(PromptStoreError Error, PromptVersionRecord? Version = null);

public sealed class PostgresPromptStore
{
    private readonly string _connectionString;

    public PostgresPromptStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task<IReadOnlyList<PromptVersionRecord>> ListAsync(
        string ownerUserId,
        Guid agentId,
        string? name,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT prompt_id, owner_user_id, agent_id, prompt_name, version, content, content_hash,
                   status, created_by, reviewed_by, created_at, reviewed_at, activated_at
            FROM sereinwhile.prompt_version
            WHERE owner_user_id = @owner AND agent_id = @agent
              AND (@name::text IS NULL OR prompt_name = @name)
            ORDER BY prompt_name, version DESC
            LIMIT 200
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text)
        {
            Value = (object?)name ?? DBNull.Value,
        });
        var list = new List<PromptVersionRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadPrompt(reader));
        }

        return list;
    }

    public async Task<PromptVersionRecord?> GetAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await GetOnConnectionAsync(
            connection,
            null,
            ownerUserId,
            agentId,
            name,
            version,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PromptVersionRecord>> GetActiveAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT prompt_id, owner_user_id, agent_id, prompt_name, version, content, content_hash,
                   status, created_by, reviewed_by, created_at, reviewed_at, activated_at
            FROM sereinwhile.prompt_version
            WHERE owner_user_id = @owner AND agent_id = @agent AND status = 'Active'
            ORDER BY prompt_name
            LIMIT 4
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        var list = new List<PromptVersionRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadPrompt(reader));
        }

        return list;
    }

    public async Task<PromptStoreResult> CreateDraftAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        string content,
        string createdBy,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await LockNameAsync(connection, transaction, ownerUserId, agentId, name, cancellationToken)
                .ConfigureAwait(false);
            await using (var max = new NpgsqlCommand(
                """
                SELECT COALESCE(MAX(version), 0)
                FROM sereinwhile.prompt_version
                WHERE owner_user_id = @owner AND agent_id = @agent AND prompt_name = @name
                """,
                connection,
                transaction))
            {
                max.Parameters.AddWithValue("owner", ownerUserId);
                max.Parameters.AddWithValue("agent", agentId);
                max.Parameters.AddWithValue("name", name);
                int version = Convert.ToInt32(
                    await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture) + 1;
                if (version > 10000)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return new PromptStoreResult(PromptStoreError.InvalidRequest);
                }

                var prompt = new PromptVersionRecord(
                    Guid.NewGuid(),
                    ownerUserId,
                    agentId,
                    name,
                    version,
                    content,
                    StudioContentGuard.HashText(content),
                    "Draft",
                    createdBy,
                    null,
                    now,
                    null,
                    null);
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.prompt_version (
                        owner_user_id, agent_id, prompt_name, version, prompt_id, content,
                        content_hash, status, created_by, reviewed_by, created_at, reviewed_at, activated_at)
                    VALUES (
                        @owner, @agent, @name, @version, @promptId, @content,
                        @hash, @status, @createdBy, @reviewedBy, @createdAt, @reviewedAt, @activatedAt)
                    """,
                    connection,
                    transaction);
                AddPromptParameters(insert, prompt);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.None, prompt);
            }
        }
        catch (NpgsqlException)
        {
            return new PromptStoreResult(PromptStoreError.StoreFailure);
        }
    }

    public async Task<PromptStoreResult> ReviewAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        string reviewer,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            PromptVersionRecord? current = await LockPromptAsync(
                connection,
                transaction,
                ownerUserId,
                agentId,
                name,
                version,
                cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.NotFound);
            }

            if (current.Status != "Draft")
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.InvalidState, current);
            }

            await using var update = new NpgsqlCommand(
                """
                UPDATE sereinwhile.prompt_version
                SET status = 'Reviewed', reviewed_by = @reviewer, reviewed_at = @now
                WHERE owner_user_id = @owner AND agent_id = @agent
                  AND prompt_name = @name AND version = @version
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            update.Parameters.AddWithValue("name", name);
            update.Parameters.AddWithValue("version", version);
            update.Parameters.AddWithValue("reviewer", reviewer);
            AddTimestamp(update, "now", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PromptStoreResult(
                PromptStoreError.None,
                current with { Status = "Reviewed", ReviewedBy = reviewer, ReviewedAt = now });
        }
        catch (NpgsqlException)
        {
            return new PromptStoreResult(PromptStoreError.StoreFailure);
        }
    }

    public async Task<PromptStoreResult> ActivateAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            List<PromptVersionRecord> versions = await LockVersionsAsync(
                connection,
                transaction,
                ownerUserId,
                agentId,
                name,
                cancellationToken).ConfigureAwait(false);
            PromptVersionRecord? target = versions.FirstOrDefault(item => item.Version == version);
            if (target is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.NotFound);
            }

            if (target.Status != "Reviewed")
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.NotReviewed, target);
            }

            await using (var supersede = new NpgsqlCommand(
                """
                UPDATE sereinwhile.prompt_version
                SET status = 'Superseded'
                WHERE owner_user_id = @owner AND agent_id = @agent AND prompt_name = @name
                  AND status = 'Active'
                """,
                connection,
                transaction))
            {
                supersede.Parameters.AddWithValue("owner", ownerUserId);
                supersede.Parameters.AddWithValue("agent", agentId);
                supersede.Parameters.AddWithValue("name", name);
                await supersede.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var activate = new NpgsqlCommand(
                """
                UPDATE sereinwhile.prompt_version
                SET status = 'Active', activated_at = @now
                WHERE owner_user_id = @owner AND agent_id = @agent
                  AND prompt_name = @name AND version = @version
                """,
                connection,
                transaction))
            {
                activate.Parameters.AddWithValue("owner", ownerUserId);
                activate.Parameters.AddWithValue("agent", agentId);
                activate.Parameters.AddWithValue("name", name);
                activate.Parameters.AddWithValue("version", version);
                AddTimestamp(activate, "now", now);
                await activate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PromptStoreResult(
                PromptStoreError.None,
                target with { Status = "Active", ActivatedAt = now });
        }
        catch (NpgsqlException)
        {
            return new PromptStoreResult(PromptStoreError.StoreFailure);
        }
    }

    public async Task<PromptStoreResult> RollbackAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int targetVersion,
        string reviewer,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            List<PromptVersionRecord> versions = await LockVersionsAsync(
                connection,
                transaction,
                ownerUserId,
                agentId,
                name,
                cancellationToken).ConfigureAwait(false);
            PromptVersionRecord? target = versions.FirstOrDefault(item => item.Version == targetVersion);
            if (target is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.NotFound);
            }

            if (target.Status == "Draft")
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.NotReviewed, target);
            }

            StudioContentInspection inspection = StudioContentGuard.Inspect(
                target.Content,
                StudioContentGuard.MaximumPromptLength);
            if (inspection.ErrorCode is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.InvalidRequest, target);
            }

            int nextVersion = versions.Count == 0 ? 1 : versions.Max(item => item.Version) + 1;
            if (nextVersion > 10000)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PromptStoreResult(PromptStoreError.InvalidRequest);
            }

            await using (var supersede = new NpgsqlCommand(
                """
                UPDATE sereinwhile.prompt_version
                SET status = 'Superseded'
                WHERE owner_user_id = @owner AND agent_id = @agent AND prompt_name = @name
                  AND status = 'Active'
                """,
                connection,
                transaction))
            {
                supersede.Parameters.AddWithValue("owner", ownerUserId);
                supersede.Parameters.AddWithValue("agent", agentId);
                supersede.Parameters.AddWithValue("name", name);
                await supersede.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var rollback = new PromptVersionRecord(
                target.PromptId,
                ownerUserId,
                agentId,
                name,
                nextVersion,
                target.Content,
                target.ContentHash,
                "Active",
                reviewer,
                reviewer,
                now,
                now,
                now);
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.prompt_version (
                    owner_user_id, agent_id, prompt_name, version, prompt_id, content,
                    content_hash, status, created_by, reviewed_by, created_at, reviewed_at, activated_at)
                VALUES (
                    @owner, @agent, @name, @version, @promptId, @content,
                    @hash, @status, @createdBy, @reviewedBy, @createdAt, @reviewedAt, @activatedAt)
                """,
                connection,
                transaction))
            {
                AddPromptParameters(insert, rollback);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PromptStoreResult(PromptStoreError.None, rollback);
        }
        catch (NpgsqlException)
        {
            return new PromptStoreResult(PromptStoreError.StoreFailure);
        }
    }

    private static async Task LockNameAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            connection,
            transaction);
        command.Parameters.AddWithValue("key", $"{ownerUserId}|{agentId:N}|{name}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<PromptVersionRecord>> LockVersionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT prompt_id, owner_user_id, agent_id, prompt_name, version, content, content_hash,
                   status, created_by, reviewed_by, created_at, reviewed_at, activated_at
            FROM sereinwhile.prompt_version
            WHERE owner_user_id = @owner AND agent_id = @agent AND prompt_name = @name
            ORDER BY version
            FOR UPDATE
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        var versions = new List<PromptVersionRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(ReadPrompt(reader));
        }

        return versions;
    }

    private static async Task<PromptVersionRecord?> LockPromptAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT prompt_id, owner_user_id, agent_id, prompt_name, version, content, content_hash,
                   status, created_by, reviewed_by, created_at, reviewed_at, activated_at
            FROM sereinwhile.prompt_version
            WHERE owner_user_id = @owner AND agent_id = @agent
              AND prompt_name = @name AND version = @version
            FOR UPDATE
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPrompt(reader) : null;
    }

    private static async Task<PromptVersionRecord?> GetOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT prompt_id, owner_user_id, agent_id, prompt_name, version, content, content_hash,
                   status, created_by, reviewed_by, created_at, reviewed_at, activated_at
            FROM sereinwhile.prompt_version
            WHERE owner_user_id = @owner AND agent_id = @agent
              AND prompt_name = @name AND version = @version
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPrompt(reader) : null;
    }

    private static PromptVersionRecord ReadPrompt(NpgsqlDataReader reader) =>
        new(
            reader.GetFieldValue<Guid>(0),
            reader.GetString(1),
            reader.GetFieldValue<Guid>(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ToDateTimeOffset(reader.GetDateTime(10)),
            reader.IsDBNull(11) ? null : ToDateTimeOffset(reader.GetDateTime(11)),
            reader.IsDBNull(12) ? null : ToDateTimeOffset(reader.GetDateTime(12)));

    private static void AddPromptParameters(NpgsqlCommand command, PromptVersionRecord prompt)
    {
        command.Parameters.AddWithValue("owner", prompt.OwnerUserId);
        command.Parameters.AddWithValue("agent", prompt.AgentId);
        command.Parameters.AddWithValue("name", prompt.Name);
        command.Parameters.AddWithValue("version", prompt.Version);
        command.Parameters.AddWithValue("promptId", prompt.PromptId);
        command.Parameters.AddWithValue("content", prompt.Content);
        command.Parameters.AddWithValue("hash", prompt.ContentHash);
        command.Parameters.AddWithValue("status", prompt.Status);
        command.Parameters.AddWithValue("createdBy", prompt.CreatedBy);
        command.Parameters.AddWithValue("reviewedBy", (object?)prompt.ReviewedBy ?? DBNull.Value);
        AddTimestamp(command, "createdAt", prompt.CreatedAt);
        AddTimestampOrNull(command, "reviewedAt", prompt.ReviewedAt);
        AddTimestampOrNull(command, "activatedAt", prompt.ActivatedAt);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static void AddTimestampOrNull(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public sealed record MindStateDto(
    Guid AgentId,
    long Version,
    IReadOnlyDictionary<string, string> Values,
    DateTimeOffset? UpdatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateMindStateRequest(
    long? ExpectedVersion,
    Dictionary<string, string>? Values);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AddJournalRequest(
    Guid? EntryId,
    string? Kind,
    string? Source,
    string? Content,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<string>? EvidenceRefs,
    string? Visibility);

public sealed record JournalEntryDto(
    Guid EntryId,
    string Kind,
    string Source,
    string Content,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> EvidenceRefs,
    string Visibility,
    DateTimeOffset CreatedAt);

public sealed record JournalListDto(
    IReadOnlyList<JournalEntryDto> Entries,
    string? NextCursor);

public sealed record PromptTemplateDto(
    string Id,
    string Version,
    string Text,
    IReadOnlyList<string> Variables);

public sealed record PromptTemplateListDto(IReadOnlyList<PromptTemplateDto> Templates);

public sealed record PromptVersionSummaryDto(
    Guid PromptId,
    string Name,
    int Version,
    string ContentHash,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt);

public sealed record PromptVersionDto(
    Guid PromptId,
    string Name,
    int Version,
    string Content,
    string ContentHash,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt);

public sealed record PromptVersionListDto(IReadOnlyList<PromptVersionSummaryDto> Versions);

public sealed record PromptVersionResponseDto(PromptVersionDto? Version);

public sealed record PromptDiffLineDto(string Kind, string Text);

public sealed record PromptDiffDto(
    string Name,
    int FromVersion,
    int ToVersion,
    IReadOnlyList<PromptDiffLineDto> Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreatePromptVersionRequest(string? Content);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RollbackPromptRequest(int? TargetVersion);

internal static class HostMindStudioEndpoints
{
    private const int DefaultJournalLimit = 50;
    private const int MaximumJournalLimit = 100;

    public static void MapMind(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/mind",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresMindStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    MindScope scope = new(configuration.OwnerUserId, agentId);
                    MindSnapshot? state = await store.GetStateAsync(scope, cancellationToken).ConfigureAwait(false);
                    return Results.Ok(state is null
                        ? new MindStateDto(agentId, 0, new Dictionary<string, string>(), null)
                        : new MindStateDto(agentId, state.Version, state.Values, state.UpdatedAt));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The mind store is unavailable.");
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/mind",
            async (
                HttpContext context,
                Guid agentId,
                UpdateMindStateRequest request,
                AgentControlService control,
                PostgresMindStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (request?.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 0
                    || request.Values is null
                    || !ValidateMindValues(request.Values))
                {
                    return Invalid("The mind state request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "mind.update",
                    "mind",
                    agentId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                DateTimeOffset now = clock.GetUtcNow();
                MindScope scope = new(configuration.OwnerUserId, agentId);
                (MindStateUpdateError error, MindSnapshot? snapshot) = await store
                    .UpdateStateAsync(scope, request.Values, expectedVersion, now, cancellationToken)
                    .ConfigureAwait(false);
                if (error != MindStateUpdateError.None || snapshot is null)
                {
                    string code = error == MindStateUpdateError.VersionConflict ? "VersionConflict" : "StoreFailure";
                    await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
                    return error == MindStateUpdateError.VersionConflict
                        ? Results.Conflict(new ApiError("VersionConflict", "The mind state version does not match expectedVersion."))
                        : StoreUnavailable("The mind store is unavailable.");
                }

                if (await CompleteAuditAsync(audit, handle, cancellationToken).ConfigureAwait(false) is { } auditError)
                {
                    return auditError;
                }

                return Results.Ok(new MindStateDto(agentId, snapshot.Version, snapshot.Values, snapshot.UpdatedAt));
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/mind/journal",
            async (
                HttpContext context,
                Guid agentId,
                string? kind,
                string? source,
                string? evidence,
                string? visibility,
                DateTimeOffset? from,
                DateTimeOffset? to,
                string? cursor,
                int? limit,
                AgentControlService control,
                PostgresMindStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                int boundedLimit = limit ?? DefaultJournalLimit;
                JournalVisibility? parsedVisibility = null;
                if (visibility is not null && TryParseVisibility(visibility, out JournalVisibility value))
                {
                    parsedVisibility = value;
                }

                if (boundedLimit is < 1 or > MaximumJournalLimit
                    || (kind is not null && !MindJournalRules.IsValidKind(kind))
                    || (source is not null && !MindJournalRules.IsValidSource(source))
                    || (evidence is not null && (evidence.Length is 0 or > 256 || evidence.Any(char.IsControl)))
                    || (visibility is not null && parsedVisibility is null)
                    || (cursor is not null && !PostgresMindStore.TryParseJournalCursor(cursor, out _, out _)))
                {
                    return Invalid("The journal query is invalid.");
                }

                try
                {
                    JournalPage page = await store.ListJournalAsync(
                        new MindScope(configuration.OwnerUserId, agentId),
                        new JournalQuery(kind, source, evidence, parsedVisibility, from, to, cursor, boundedLimit),
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new JournalListDto(
                        page.Entries.Select(ToJournalDto).ToArray(),
                        page.NextCursor));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The mind store is unavailable.");
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/mind/journal",
            async (
                HttpContext context,
                Guid agentId,
                AddJournalRequest request,
                AgentControlService control,
                PostgresMindStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!TryBuildJournalEntry(
                        configuration.OwnerUserId,
                        agentId,
                        request,
                        clock.GetUtcNow(),
                        out JournalEntry? entry,
                        out string? validationMessage)
                    || entry is null)
                {
                    return Invalid(validationMessage ?? "The journal entry is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "mind.journal_create",
                    "journal",
                    entry.EntryId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                JournalStoreResult result = await store.AddJournalAsync(entry, cancellationToken).ConfigureAwait(false);
                if (result.Error != JournalStoreError.None || result.Entry is null)
                {
                    string code = result.Error == JournalStoreError.Duplicate ? "Duplicate" : "StoreFailure";
                    await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
                    return result.Error == JournalStoreError.Duplicate
                        ? Results.Conflict(new ApiError("Duplicate", "A journal entry with this id exists."))
                        : StoreUnavailable("The mind store is unavailable.");
                }

                if (await CompleteAuditAsync(audit, handle, cancellationToken).ConfigureAwait(false) is { } auditError)
                {
                    return auditError;
                }

                return Results.Ok(ToJournalDto(result.Entry));
            });
    }

    public static void MapPrompts(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService,
        HostPrompts prompts)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/prompts/templates",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                IReadOnlyList<PromptTemplateDto> templates = prompts.ListTemplates()
                    .Select(template => new PromptTemplateDto(
                        template.Id,
                        template.Version,
                        template.Text,
                        template.Variables))
                    .ToArray();
                return Results.Ok(new PromptTemplateListDto(templates));
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/prompts",
            async (
                HttpContext context,
                Guid agentId,
                string? name,
                AgentControlService control,
                PostgresPromptStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (name is not null && !StudioContentGuard.IsSafeIdentifier(name, 64))
                {
                    return Invalid("The prompt name is invalid.");
                }

                try
                {
                    IReadOnlyList<PromptVersionRecord> versions = await store
                        .ListAsync(configuration.OwnerUserId, agentId, name, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new PromptVersionListDto(
                        versions.Select(ToPromptSummary).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The prompt store is unavailable.");
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/prompts/{name}/versions/{version:int}",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                AgentControlService control,
                PostgresPromptStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64) || version is < 1 or > 10000)
                {
                    return Invalid("The prompt version request is invalid.");
                }

                try
                {
                    PromptVersionRecord? record = await store
                        .GetAsync(configuration.OwnerUserId, agentId, name, version, cancellationToken)
                        .ConfigureAwait(false);
                    return record is null
                        ? Results.NotFound(new ApiError("NotFound", "The prompt version was not found."))
                        : Results.Ok(new PromptVersionResponseDto(ToPromptDto(record)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The prompt store is unavailable.");
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/prompts/{name}/versions",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                CreatePromptVersionRequest request,
                AgentControlService control,
                PostgresPromptStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64) || request?.Content is null)
                {
                    return Invalid("The prompt version request is invalid.");
                }

                StudioContentInspection inspection = StudioContentGuard.Inspect(
                    request.Content,
                    StudioContentGuard.MaximumPromptLength);
                if (inspection.ErrorCode is not null)
                {
                    return Results.BadRequest(new ApiError(
                        inspection.ErrorCode,
                        inspection.Message ?? "The prompt content is invalid."));
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "prompt.create",
                    "prompt",
                    name,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PromptStoreResult result = await store
                    .CreateDraftAsync(
                        configuration.OwnerUserId,
                        agentId,
                        name,
                        request.Content,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishPromptAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/prompts/{name}/versions/{version:int}/review",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                AgentControlService control,
                PostgresPromptStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64) || version is < 1 or > 10000)
                {
                    return Invalid("The prompt review request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "prompt.review",
                    "prompt",
                    $"{name}@{version.ToString(CultureInfo.InvariantCulture)}",
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PromptStoreResult result = await store
                    .ReviewAsync(
                        configuration.OwnerUserId,
                        agentId,
                        name,
                        version,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishPromptAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/prompts/{name}/versions/{version:int}/activate",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                AgentControlService control,
                PostgresPromptStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64) || version is < 1 or > 10000)
                {
                    return Invalid("The prompt activation request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "prompt.activate",
                    "prompt",
                    $"{name}@{version.ToString(CultureInfo.InvariantCulture)}",
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PromptStoreResult result = await store
                    .ActivateAsync(
                        configuration.OwnerUserId,
                        agentId,
                        name,
                        version,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishPromptAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/prompts/{name}/rollback",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                RollbackPromptRequest request,
                AgentControlService control,
                PostgresPromptStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64)
                    || request?.TargetVersion is not { } targetVersion
                    || targetVersion is < 1 or > 10000)
                {
                    return Invalid("The prompt rollback request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "prompt.rollback",
                    "prompt",
                    $"{name}@{targetVersion.ToString(CultureInfo.InvariantCulture)}",
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PromptStoreResult result = await store
                    .RollbackAsync(
                        configuration.OwnerUserId,
                        agentId,
                        name,
                        targetVersion,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishPromptAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/prompts/{name}/diff",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int? fromVersion,
                int? toVersion,
                AgentControlService control,
                PostgresPromptStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!StudioContentGuard.IsSafeIdentifier(name, 64)
                    || fromVersion is not (>= 1 and <= 10000)
                    || toVersion is not (>= 1 and <= 10000))
                {
                    return Invalid("The prompt diff request is invalid.");
                }

                try
                {
                    PromptVersionRecord? from = await store
                        .GetAsync(configuration.OwnerUserId, agentId, name, fromVersion.Value, cancellationToken)
                        .ConfigureAwait(false);
                    PromptVersionRecord? to = await store
                        .GetAsync(configuration.OwnerUserId, agentId, name, toVersion.Value, cancellationToken)
                        .ConfigureAwait(false);
                    if (from is null || to is null)
                    {
                        return Results.NotFound(new ApiError("NotFound", "A prompt version was not found."));
                    }

                    return Results.Ok(new PromptDiffDto(
                        name,
                        from.Version,
                        to.Version,
                        ComputeDiff(from.Content, to.Content)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The prompt store is unavailable.");
                }
            });
    }

    private static IReadOnlyList<PromptDiffLineDto> ComputeDiff(string from, string to)
    {
        string[] left = from.Split('\n');
        string[] right = to.Split('\n');
        var lines = new List<PromptDiffLineDto>();
        int[,] matrix = new int[left.Length + 1, right.Length + 1];
        for (int i = left.Length - 1; i >= 0; i--)
        {
            for (int j = right.Length - 1; j >= 0; j--)
            {
                matrix[i, j] = left[i] == right[j]
                    ? matrix[i + 1, j + 1] + 1
                    : Math.Max(matrix[i + 1, j], matrix[i, j + 1]);
            }
        }

        int x = 0;
        int y = 0;
        while (x < left.Length && y < right.Length)
        {
            if (left[x] == right[y])
            {
                lines.Add(new PromptDiffLineDto("same", left[x]));
                x++;
                y++;
            }
            else if (matrix[x + 1, y] >= matrix[x, y + 1])
            {
                lines.Add(new PromptDiffLineDto("remove", left[x]));
                x++;
            }
            else
            {
                lines.Add(new PromptDiffLineDto("add", right[y]));
                y++;
            }
        }

        while (x < left.Length)
        {
            lines.Add(new PromptDiffLineDto("remove", left[x++]));
        }

        while (y < right.Length)
        {
            lines.Add(new PromptDiffLineDto("add", right[y++]));
        }

        return lines;
    }

    private static async Task<IResult> FinishPromptAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        PromptStoreResult result,
        CancellationToken cancellationToken)
    {
        if (result.Error != PromptStoreError.None || result.Version is null)
        {
            await audit.CompleteBestEffortAsync(handle, "Failed", result.Error.ToString())
                .ConfigureAwait(false);
            return result.Error switch
            {
                PromptStoreError.NotFound => Results.NotFound(new ApiError("NotFound", "The prompt version was not found.")),
                PromptStoreError.NotReviewed => Results.Conflict(new ApiError("NotReviewed", "The prompt version is not reviewed or cannot be activated from its current state.")),
                PromptStoreError.InvalidState => Results.Conflict(new ApiError("InvalidState", "The prompt transition is not allowed from its current state.")),
                PromptStoreError.StoreFailure => StoreUnavailable("The prompt store is unavailable."),
                _ => Invalid("The prompt request is invalid."),
            };
        }

        if (await CompleteAuditAsync(audit, handle, cancellationToken).ConfigureAwait(false) is { } auditError)
        {
            return auditError;
        }

        return Results.Ok(new PromptVersionResponseDto(ToPromptDto(result.Version)));
    }

    private static bool ValidateMindValues(IReadOnlyDictionary<string, string> values) =>
        values.Count <= 32
        && values.All(pair =>
            !string.IsNullOrWhiteSpace(pair.Key)
            && pair.Key.Length <= 128
            && !pair.Key.Any(char.IsControl)
            && !string.IsNullOrWhiteSpace(pair.Value)
            && pair.Value.Length <= 4096);

    private static bool TryParseVisibility(string value, out JournalVisibility visibility)
    {
        visibility = default;
        return value is "Private" or "Shared"
            && Enum.TryParse(value, ignoreCase: false, out visibility)
            && Enum.IsDefined(visibility);
    }

    private static bool TryBuildJournalEntry(
        string ownerUserId,
        Guid agentId,
        AddJournalRequest? request,
        DateTimeOffset now,
        out JournalEntry? entry,
        out string? message)
    {
        entry = null;
        message = null;
        if (request is null || request.Content is null)
        {
            message = "The journal entry is invalid.";
            return false;
        }

        string kind = request.Kind ?? "Note";
        string source = request.Source ?? "owner";
        string visibilityText = request.Visibility ?? "Private";
        string[] tags = request.Tags?.ToArray() ?? Array.Empty<string>();
        string[] evidence = request.EvidenceRefs?.ToArray() ?? Array.Empty<string>();
        if (!MindJournalRules.IsValidKind(kind)
            || !MindJournalRules.IsValidSource(source)
            || !TryParseVisibility(visibilityText, out JournalVisibility visibility)
            || string.IsNullOrWhiteSpace(request.Content)
            || request.Content.Length > 8000
            || StudioContentGuard.ContainsDisallowedControl(request.Content)
            || tags.Length > 16
            || tags.Any(tag => string.IsNullOrWhiteSpace(tag)
                || tag.Length > 64
                || tag.Any(char.IsControl))
            || evidence.Length > 8
            || evidence.Any(reference => string.IsNullOrWhiteSpace(reference)
                || reference.Length > 256
                || reference.Any(char.IsControl)))
        {
            message = "The journal entry is invalid.";
            return false;
        }

        Guid entryId = request.EntryId ?? Guid.NewGuid();
        if (entryId == Guid.Empty)
        {
            message = "The journal entry id is invalid.";
            return false;
        }

        entry = new JournalEntry(
            entryId,
            new MindScope(ownerUserId, agentId),
            request.Content,
            tags,
            visibility,
            now,
            kind,
            source,
            evidence);
        return true;
    }

    private static JournalEntryDto ToJournalDto(JournalEntry entry) =>
        new(
            entry.EntryId,
            entry.Kind,
            entry.Source,
            entry.Content,
            entry.Tags,
            entry.EvidenceRefs ?? Array.Empty<string>(),
            entry.Visibility.ToString(),
            entry.CreatedAt);

    private static PromptVersionSummaryDto ToPromptSummary(PromptVersionRecord record) =>
        new(
            record.PromptId,
            record.Name,
            record.Version,
            record.ContentHash,
            record.Status,
            record.CreatedBy,
            record.ReviewedBy,
            record.CreatedAt,
            record.ReviewedAt,
            record.ActivatedAt);

    private static PromptVersionDto ToPromptDto(PromptVersionRecord record) =>
        new(
            record.PromptId,
            record.Name,
            record.Version,
            record.Content,
            record.ContentHash,
            record.Status,
            record.CreatedBy,
            record.ReviewedBy,
            record.CreatedAt,
            record.ReviewedAt,
            record.ActivatedAt);

    private static async Task<IResult?> RequireManagementAsync(
        HttpContext context,
        HostConfiguration configuration,
        OwnerAuthService authService,
        CancellationToken cancellationToken) =>
        await HostManagementEndpoints.RequireManagementAsync(
            context,
            configuration,
            authService,
            cancellationToken).ConfigureAwait(false);

    private static async Task<IResult?> RequireAgentAsync(
        AgentControlService control,
        HostConfiguration configuration,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        (ControlPlane.AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
            control,
            configuration.OwnerUserId,
            agentId,
            cancellationToken).ConfigureAwait(false);
        return error is not null || agent is null ? error! : null;
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        Guid agentId,
        string action,
        string targetKind,
        string targetId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await audit.BeginRequiredAsync(
                agentId,
                "management",
                action,
                targetKind,
                targetId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static async Task<IResult?> CompleteAuditAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        CancellationToken cancellationToken)
    {
        try
        {
            await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (HostAuditUnavailableException)
        {
            return AuditUnavailable();
        }
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult StoreUnavailable(string message) =>
        Results.Json(
            new ApiError("StoreFailure", message),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError("AuditUnavailable", "The change cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
