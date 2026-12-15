using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.ControlPlane;
using Sereinwhile.Evolution;
using Sereinwhile.Evolution.Postgres;

namespace Sereinwhile.Host;

public enum SkillStoreError
{
    None = 0,
    InvalidRequest,
    Duplicate,
    NotFound,
    NotReviewed,
    InvalidState,
    Revoked,
    StoreFailure,
}

public sealed record SkillRecord(
    string OwnerUserId,
    Guid AgentId,
    string Name,
    int Version,
    string Description,
    string Content,
    string ContentHash,
    IReadOnlyList<string> DeclaredCapabilities,
    string License,
    string Source,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SkillStoreResult(SkillStoreError Error, SkillRecord? Record = null);

public sealed record SkillManifestValue(
    string Name,
    string Description,
    string Content,
    IReadOnlyList<string> DeclaredCapabilities,
    string License,
    string Source);

public sealed class PostgresSkillStore
{
    private const string SelectColumns =
        """
        SELECT owner_user_id, agent_id, skill_name, skill_version, description, content,
               content_hash, declared_capabilities, license, source_label, status, created_by,
               reviewed_by, created_at, reviewed_at, activated_at, updated_at
        FROM sereinwhile.skill_record
        """;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public PostgresSkillStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public static bool TryValidateManifest(
        RegisterSkillRequest? request,
        out SkillManifestValue? manifest,
        out string errorCode,
        out string message)
    {
        manifest = null;
        errorCode = "InvalidRequest";
        message = "The skill request is invalid.";
        if (request?.Name is null
            || request.Description is null
            || request.Content is null
            || !Regex.IsMatch(request.Name, "^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)
            || request.Description.Trim().Length is 0 or > 500
            || request.Description.Any(char.IsControl))
        {
            return false;
        }

        string license = request.License ?? "unspecified";
        string source = request.Source ?? "owner";
        if (license.Length is 0 or > 64
            || license.Any(char.IsControl)
            || source.Length is 0 or > 128
            || source.Any(char.IsControl))
        {
            return false;
        }

        string[] capabilities = request.DeclaredCapabilities?.ToArray() ?? Array.Empty<string>();
        if (capabilities.Length > 16
            || capabilities.Any(capability => capability is null
                || !Regex.IsMatch(capability, "^[a-z][a-z0-9._:-]{0,63}$", RegexOptions.CultureInvariant))
            || capabilities.Distinct(StringComparer.Ordinal).Count() != capabilities.Length)
        {
            return false;
        }

        StudioContentInspection inspection = StudioContentGuard.Inspect(
            request.Content,
            StudioContentGuard.MaximumSkillLength);
        if (inspection.ErrorCode is not null)
        {
            errorCode = inspection.ErrorCode;
            message = inspection.Message ?? "The skill content is invalid.";
            return false;
        }

        manifest = new SkillManifestValue(
            request.Name,
            request.Description.Trim(),
            request.Content,
            capabilities,
            license,
            source);
        return true;
    }

    public async Task<IReadOnlyList<SkillRecord>> ListAsync(
        string ownerUserId,
        Guid agentId,
        string? name,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            SelectColumns
                + """

                  WHERE owner_user_id = @owner AND agent_id = @agent
                    AND (@name::text IS NULL OR skill_name = @name)
                  ORDER BY skill_name, skill_version DESC
                  LIMIT 200
                  """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text)
        {
            Value = (object?)name ?? DBNull.Value,
        });
        var list = new List<SkillRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadSkill(reader));
        }

        return list;
    }

    public async Task<SkillRecord?> GetAsync(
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

    public async Task<SkillStoreResult> CreateAsync(
        string ownerUserId,
        Guid agentId,
        SkillManifestValue manifest,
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
            await LockNameAsync(connection, transaction, ownerUserId, agentId, manifest.Name, cancellationToken)
                .ConfigureAwait(false);
            await using (var max = new NpgsqlCommand(
                """
                SELECT COALESCE(MAX(skill_version), 0)
                FROM sereinwhile.skill_record
                WHERE owner_user_id = @owner AND agent_id = @agent AND skill_name = @name
                """,
                connection,
                transaction))
            {
                max.Parameters.AddWithValue("owner", ownerUserId);
                max.Parameters.AddWithValue("agent", agentId);
                max.Parameters.AddWithValue("name", manifest.Name);
                int version = Convert.ToInt32(
                    await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture) + 1;
                if (version > 10000)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return new SkillStoreResult(SkillStoreError.InvalidRequest);
                }

                var record = new SkillRecord(
                    ownerUserId,
                    agentId,
                    manifest.Name,
                    version,
                    manifest.Description,
                    manifest.Content,
                    StudioContentGuard.HashText(manifest.Content),
                    manifest.DeclaredCapabilities,
                    manifest.License,
                    manifest.Source,
                    "Quarantined",
                    createdBy,
                    null,
                    now,
                    null,
                    null,
                    now);
                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.skill_record (
                        owner_user_id, agent_id, skill_name, skill_version, description, content,
                        content_hash, declared_capabilities, license, source_label, status, created_by,
                        reviewed_by, created_at, reviewed_at, activated_at, updated_at)
                    VALUES (
                        @owner, @agent, @name, @version, @description, @content,
                        @hash, @capabilities, @license, @source, 'Quarantined', @createdBy,
                        NULL, @now, NULL, NULL, @now)
                    """,
                    connection,
                    transaction);
                AddSkillParameters(insert, record);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new SkillStoreResult(SkillStoreError.None, record);
            }
        }
        catch (NpgsqlException)
        {
            return new SkillStoreResult(SkillStoreError.StoreFailure);
        }
    }

    public Task<SkillStoreResult> ReviewAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        bool approve,
        string reviewer,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            agentId,
            name,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Quarantined" },
            SkillStoreError.InvalidState,
            async (connection, transaction, _) =>
                await UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.skill_record
                    SET status = @next, reviewed_by = @reviewer, reviewed_at = @now, updated_at = @now
                    WHERE owner_user_id = @owner AND agent_id = @agent
                      AND skill_name = @name AND skill_version = @version
                    """,
                    new Dictionary<string, object?>
                    {
                        ["next"] = approve ? "Reviewed" : "Rejected",
                        ["reviewer"] = reviewer,
                    },
                    ownerUserId,
                    agentId,
                    name,
                    version,
                    now,
                    cancellationToken).ConfigureAwait(false),
            cancellationToken);

    public Task<SkillStoreResult> ActivateAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            agentId,
            name,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Reviewed", "Disabled" },
            SkillStoreError.NotReviewed,
            (connection, transaction, _) =>
                ActivateOnTransactionAsync(
                    connection,
                    transaction,
                    ownerUserId,
                    agentId,
                    name,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Active");

    public Task<SkillStoreResult> DisableAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            agentId,
            name,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Active" },
            SkillStoreError.InvalidState,
            (connection, transaction, _) =>
                UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.skill_record
                    SET status = 'Disabled', updated_at = @now
                    WHERE owner_user_id = @owner AND agent_id = @agent
                      AND skill_name = @name AND skill_version = @version
                    """,
                    null,
                    ownerUserId,
                    agentId,
                    name,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Disabled");

    public Task<SkillStoreResult> RevokeAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            agentId,
            name,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "Quarantined", "Reviewed", "Rejected", "Active", "Disabled",
            },
            SkillStoreError.InvalidState,
            (connection, transaction, _) =>
                UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.skill_record
                    SET status = 'Revoked', updated_at = @now
                    WHERE owner_user_id = @owner AND agent_id = @agent
                      AND skill_name = @name AND skill_version = @version
                    """,
                    null,
                    ownerUserId,
                    agentId,
                    name,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Revoked",
            allowRevokedNoop: true);

    private async Task<SkillStoreResult> TransitionAsync(
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        HashSet<string> allowedStates,
        SkillStoreError deniedError,
        Func<NpgsqlConnection, NpgsqlTransaction, SkillRecord, Task<SkillRecord?>> apply,
        CancellationToken cancellationToken,
        string? idempotentState = null,
        bool allowRevokedNoop = false)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            SkillRecord? current = await LockOnConnectionAsync(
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
                return new SkillStoreResult(SkillStoreError.NotFound);
            }

            if (current.Status == "Revoked")
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return allowRevokedNoop
                    ? new SkillStoreResult(SkillStoreError.None, current)
                    : new SkillStoreResult(SkillStoreError.Revoked, current);
            }

            if (idempotentState is not null && current.Status == idempotentState)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new SkillStoreResult(SkillStoreError.None, current);
            }

            if (!allowedStates.Contains(current.Status))
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                SkillStoreError error = deniedError == SkillStoreError.NotReviewed
                    && current.Status is "Quarantined" or "Rejected"
                        ? SkillStoreError.NotReviewed
                        : deniedError == SkillStoreError.NotReviewed
                            ? SkillStoreError.InvalidState
                            : SkillStoreError.InvalidState;
                return new SkillStoreResult(error, current);
            }

            SkillRecord? updated = await apply(connection, transaction, current).ConfigureAwait(false);
            if (updated is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new SkillStoreResult(SkillStoreError.StoreFailure);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SkillStoreResult(SkillStoreError.None, updated);
        }
        catch (NpgsqlException)
        {
            return new SkillStoreResult(SkillStoreError.StoreFailure);
        }
    }

    private static async Task<SkillRecord?> ActivateOnTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using (var disableOthers = new NpgsqlCommand(
            """
            UPDATE sereinwhile.skill_record
            SET status = 'Disabled', updated_at = @now
            WHERE owner_user_id = @owner AND agent_id = @agent AND skill_name = @name
              AND status = 'Active' AND skill_version <> @version
            """,
            connection,
            transaction))
        {
            disableOthers.Parameters.AddWithValue("owner", ownerUserId);
            disableOthers.Parameters.AddWithValue("agent", agentId);
            disableOthers.Parameters.AddWithValue("name", name);
            disableOthers.Parameters.AddWithValue("version", version);
            AddTimestamp(disableOthers, "now", now);
            await disableOthers.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var activate = new NpgsqlCommand(
            """
            UPDATE sereinwhile.skill_record
            SET status = 'Active', activated_at = @now, updated_at = @now
            WHERE owner_user_id = @owner AND agent_id = @agent
              AND skill_name = @name AND skill_version = @version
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

        return await GetOnConnectionAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            name,
            version,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SkillRecord?> UpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Dictionary<string, object?>? extra,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("version", version);
        AddTimestamp(command, "now", now);
        if (extra is not null)
        {
            foreach (KeyValuePair<string, object?> pair in extra)
            {
                command.Parameters.AddWithValue(pair.Key, pair.Value ?? DBNull.Value);
            }
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return await GetOnConnectionAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            name,
            version,
            cancellationToken).ConfigureAwait(false);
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
        command.Parameters.AddWithValue("key", $"{ownerUserId}|{agentId:N}|skill|{name}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SkillRecord?> LockOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            SelectColumns
                + """

                  WHERE owner_user_id = @owner AND agent_id = @agent
                    AND skill_name = @name AND skill_version = @version
                  FOR UPDATE
                  """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSkill(reader) : null;
    }

    private static async Task<SkillRecord?> GetOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        Guid agentId,
        string name,
        int version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            SelectColumns
                + """

                  WHERE owner_user_id = @owner AND agent_id = @agent
                    AND skill_name = @name AND skill_version = @version
                  """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSkill(reader) : null;
    }

    private static SkillRecord ReadSkill(NpgsqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            JsonSerializer.Deserialize<string[]>(reader.GetString(7), JsonOptions) ?? [],
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            ToDateTimeOffset(reader.GetDateTime(13)),
            reader.IsDBNull(14) ? null : ToDateTimeOffset(reader.GetDateTime(14)),
            reader.IsDBNull(15) ? null : ToDateTimeOffset(reader.GetDateTime(15)),
            ToDateTimeOffset(reader.GetDateTime(16)));

    private static void AddSkillParameters(NpgsqlCommand command, SkillRecord record)
    {
        command.Parameters.AddWithValue("owner", record.OwnerUserId);
        command.Parameters.AddWithValue("agent", record.AgentId);
        command.Parameters.AddWithValue("name", record.Name);
        command.Parameters.AddWithValue("version", record.Version);
        command.Parameters.AddWithValue("description", record.Description);
        command.Parameters.AddWithValue("content", record.Content);
        command.Parameters.AddWithValue("hash", record.ContentHash);
        command.Parameters.Add(new NpgsqlParameter("capabilities", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(record.DeclaredCapabilities, JsonOptions),
        });
        command.Parameters.AddWithValue("license", record.License);
        command.Parameters.AddWithValue("source", record.Source);
        command.Parameters.AddWithValue("createdBy", record.CreatedBy);
        AddTimestamp(command, "now", record.CreatedAt);
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public sealed class PostgresLabStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public PostgresLabStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task InsertAsync(
        string ownerUserId,
        Guid agentId,
        LabEvaluationDto run,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.lab_evaluation_run (
                owner_user_id, agent_id, run_id, target_type, target_name, target_version,
                target_id, content_hash, input_hash, checks, passed, status, result_hash,
                evaluator_version, created_at)
            VALUES (
                @owner, @agent, @runId, @targetType, @targetName, @targetVersion,
                @targetId, @contentHash, @inputHash, @checks, @passed, @status, @resultHash,
                @evaluatorVersion, @createdAt)
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("runId", run.RunId);
        command.Parameters.AddWithValue("targetType", run.TargetType);
        command.Parameters.Add(new NpgsqlParameter("targetName", NpgsqlDbType.Text)
        {
            Value = (object?)run.TargetName ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("targetVersion", NpgsqlDbType.Integer)
        {
            Value = (object?)run.TargetVersion ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("targetId", NpgsqlDbType.Uuid)
        {
            Value = (object?)run.TargetId ?? DBNull.Value,
        });
        command.Parameters.AddWithValue("contentHash", run.ContentHash);
        command.Parameters.AddWithValue("inputHash", run.InputHash);
        command.Parameters.Add(new NpgsqlParameter("checks", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(run.Checks, JsonOptions),
        });
        command.Parameters.AddWithValue("passed", run.Passed);
        command.Parameters.AddWithValue("status", run.Status);
        command.Parameters.AddWithValue("resultHash", run.ResultHash);
        command.Parameters.AddWithValue("evaluatorVersion", run.EvaluatorVersion);
        command.Parameters.Add(new NpgsqlParameter("createdAt", NpgsqlDbType.TimestampTz)
        {
            Value = run.CreatedAt.UtcDateTime,
        });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LabEvaluationDto>> ListAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT run_id, target_type, target_name, target_version, target_id, content_hash,
                   input_hash, checks, passed, status, result_hash, evaluator_version, created_at
            FROM sereinwhile.lab_evaluation_run
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY created_at DESC, run_id DESC
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("limit", limit);
        var runs = new List<LabEvaluationDto>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            runs.Add(ReadRun(reader));
        }

        return runs;
    }

    public async Task<LabEvaluationDto?> GetAsync(
        string ownerUserId,
        Guid agentId,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT run_id, target_type, target_name, target_version, target_id, content_hash,
                   input_hash, checks, passed, status, result_hash, evaluator_version, created_at
            FROM sereinwhile.lab_evaluation_run
            WHERE owner_user_id = @owner AND agent_id = @agent AND run_id = @runId
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("runId", runId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRun(reader) : null;
    }

    private static LabEvaluationDto ReadRun(NpgsqlDataReader reader)
    {
        StudioCheckResult[] checks =
            JsonSerializer.Deserialize<StudioCheckResult[]>(reader.GetString(7), JsonOptions) ?? [];
        return new LabEvaluationDto(
            reader.GetFieldValue<Guid>(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<Guid>(4),
            reader.GetString(5),
            reader.GetString(6),
            checks.Select(check => new LabCheckDto(check.Id, check.Passed, check.Detail)).ToArray(),
            reader.GetBoolean(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc)));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RegisterSkillRequest(
    string? Name,
    string? Description,
    string? Content,
    string? License,
    string? Source,
    IReadOnlyList<string>? DeclaredCapabilities);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewStudioRequest(bool? Approve);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EvaluateLabRequest(
    string? TargetType,
    string? TargetName,
    int? TargetVersion,
    Guid? TargetId,
    string? Content,
    string? Fixture);

public sealed record StudioSkillSummaryDto(
    string Name,
    int Version,
    string Description,
    string ContentHash,
    IReadOnlyList<string> DeclaredCapabilities,
    string License,
    string Source,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset UpdatedAt,
    bool TextOnly,
    bool CanGrantCapabilities);

public sealed record StudioSkillDetailDto(
    string Name,
    int Version,
    string Description,
    string Content,
    string ContentHash,
    IReadOnlyList<string> DeclaredCapabilities,
    string License,
    string Source,
    string Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset UpdatedAt,
    bool TextOnly,
    bool CanGrantCapabilities);

public sealed record StudioSkillListDto(IReadOnlyList<StudioSkillSummaryDto> Skills);

public sealed record StudioSkillResponseDto(StudioSkillDetailDto? Skill);

public sealed record LabCheckDto(string Id, bool Passed, string Detail);

public sealed record LabEvaluationDto(
    Guid RunId,
    string TargetType,
    string? TargetName,
    int? TargetVersion,
    Guid? TargetId,
    string ContentHash,
    string InputHash,
    IReadOnlyList<LabCheckDto> Checks,
    bool Passed,
    string Status,
    string ResultHash,
    string EvaluatorVersion,
    DateTimeOffset CreatedAt);

public sealed record LabEvaluationListDto(IReadOnlyList<LabEvaluationDto> Runs);

public sealed record LabEvaluationResponseDto(LabEvaluationDto? Run);

internal static class HostSkillStudioEndpoints
{
    private const int DefaultListLimit = 50;
    private const int MaximumListLimit = 100;

    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/skills",
            async (
                HttpContext context,
                Guid agentId,
                string? name,
                AgentControlService control,
                PostgresSkillStore store,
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
                    return Invalid("The skill name is invalid.");
                }

                try
                {
                    IReadOnlyList<SkillRecord> records = await store
                        .ListAsync(configuration.OwnerUserId, agentId, name, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new StudioSkillListDto(records.Select(ToSummary).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The skill store is unavailable.");
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/skills/{name}/versions/{version:int}",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                AgentControlService control,
                PostgresSkillStore store,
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
                    return Invalid("The skill version request is invalid.");
                }

                try
                {
                    SkillRecord? record = await store
                        .GetAsync(configuration.OwnerUserId, agentId, name, version, cancellationToken)
                        .ConfigureAwait(false);
                    return record is null
                        ? Results.NotFound(new ApiError("NotFound", "The skill version was not found."))
                        : Results.Ok(new StudioSkillResponseDto(ToDetail(record)));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The skill store is unavailable.");
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/skills",
            async (
                HttpContext context,
                Guid agentId,
                RegisterSkillRequest request,
                AgentControlService control,
                PostgresSkillStore store,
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

                if (!PostgresSkillStore.TryValidateManifest(
                        request,
                        out SkillManifestValue? manifest,
                        out string errorCode,
                        out string message)
                    || manifest is null)
                {
                    return Results.BadRequest(new ApiError(errorCode, message));
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "skill.create",
                    "skill",
                    manifest.Name,
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                SkillStoreResult result = await store
                    .CreateAsync(
                        configuration.OwnerUserId,
                        agentId,
                        manifest,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishSkillAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/skills/{name}/versions/{version:int}/review",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                ReviewStudioRequest request,
                AgentControlService control,
                PostgresSkillStore store,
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
                    || version is < 1 or > 10000
                    || request?.Approve is not { } approve)
                {
                    return Invalid("The skill review request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "skill.review",
                    "skill",
                    TargetId(name, version),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                SkillStoreResult result = await store
                    .ReviewAsync(
                        configuration.OwnerUserId,
                        agentId,
                        name,
                        version,
                        approve,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishSkillAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });

        MapSkillLifecycle(
            app,
            configuration,
            authService,
            "activate",
            "skill.activate",
            (store, owner, agentId, name, version, now, token) =>
                store.ActivateAsync(owner, agentId, name, version, now, token));
        MapSkillLifecycle(
            app,
            configuration,
            authService,
            "disable",
            "skill.disable",
            (store, owner, agentId, name, version, now, token) =>
                store.DisableAsync(owner, agentId, name, version, now, token));
        MapSkillLifecycle(
            app,
            configuration,
            authService,
            "revoke",
            "skill.revoke",
            (store, owner, agentId, name, version, now, token) =>
                store.RevokeAsync(owner, agentId, name, version, now, token));
    }

    public static void MapLab(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/lab/evaluations",
            async (
                HttpContext context,
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresLabStore store,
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

                int boundedLimit = limit ?? DefaultListLimit;
                if (boundedLimit is < 1 or > MaximumListLimit)
                {
                    return Invalid("The Lab list limit is invalid.");
                }

                try
                {
                    IReadOnlyList<LabEvaluationDto> runs = await store
                        .ListAsync(configuration.OwnerUserId, agentId, boundedLimit, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new LabEvaluationListDto(runs));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The Lab store is unavailable.");
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/lab/evaluations/{runId:guid}",
            async (
                HttpContext context,
                Guid agentId,
                Guid runId,
                AgentControlService control,
                PostgresLabStore store,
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
                    LabEvaluationDto? run = await store
                        .GetAsync(configuration.OwnerUserId, agentId, runId, cancellationToken)
                        .ConfigureAwait(false);
                    return run is null
                        ? Results.NotFound(new ApiError("NotFound", "The Lab evaluation was not found."))
                        : Results.Ok(new LabEvaluationResponseDto(run));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable("The Lab store is unavailable.");
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/lab/evaluations",
            async (
                HttpContext context,
                Guid agentId,
                EvaluateLabRequest request,
                AgentControlService control,
                PostgresPromptStore promptStore,
                PostgresSkillStore skillStore,
                PostgresEvolutionStore evolutionStore,
                PostgresLabStore labStore,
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

                if (!TryValidateEvaluationRequest(request, out string? requestError))
                {
                    return Invalid(requestError ?? "The Lab evaluation request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "lab.evaluate",
                    "lab",
                    agentId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                try
                {
                    (string? content, IResult? failure) = await ResolveEvaluationContentAsync(
                        request!,
                        configuration.OwnerUserId,
                        agentId,
                        promptStore,
                        skillStore,
                        evolutionStore,
                        cancellationToken).ConfigureAwait(false);
                    if (failure is not null || content is null)
                    {
                        _ = failure;
                        await audit.CompleteBestEffortAsync(handle, "Failed", "TargetUnavailable")
                            .ConfigureAwait(false);
                        return failure!;
                    }

                    StudioContentInspection inspection = StudioContentGuard.Inspect(
                        content,
                        StudioContentGuard.MaximumLabInlineLength);
                    StudioCheckResult[] checks = inspection.Checks.ToArray();
                    bool passed = checks.All(check => check.Passed);
                    string contentHash = StudioContentGuard.HashText(content);
                    string fixtureHash = StudioContentGuard.HashText(request!.Fixture ?? string.Empty);
                    string inputHash = StudioContentGuard.HashText(
                        $"{request.TargetType}|{request.TargetName}|{request.TargetVersion}|{request.TargetId}|{contentHash}|{fixtureHash}");
                    string resultHash = StudioContentGuard.ComputeLabResultHash(
                        request.TargetType!,
                        contentHash,
                        fixtureHash,
                        checks);
                    var run = new LabEvaluationDto(
                        Guid.NewGuid(),
                        request.TargetType!,
                        request.TargetName,
                        request.TargetVersion,
                        request.TargetId,
                        contentHash,
                        inputHash,
                        checks.Select(check => new LabCheckDto(check.Id, check.Passed, check.Detail)).ToArray(),
                        passed,
                        passed ? "Passed" : "Failed",
                        resultHash,
                        StudioContentGuard.EvaluatorVersion,
                        clock.GetUtcNow());
                    await labStore.InsertAsync(configuration.OwnerUserId, agentId, run, cancellationToken)
                        .ConfigureAwait(false);
                    await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new LabEvaluationResponseDto(run));
                }
                catch (NpgsqlException)
                {
                    await audit.CompleteBestEffortAsync(handle, "Failed", "StoreFailure").ConfigureAwait(false);
                    return StoreUnavailable("The Lab store is unavailable.");
                }
                catch (HostAuditUnavailableException)
                {
                    return AuditUnavailable();
                }
            });
    }

    private static void MapSkillLifecycle(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService,
        string pathAction,
        string auditAction,
        Func<PostgresSkillStore, string, Guid, string, int, DateTimeOffset, CancellationToken, Task<SkillStoreResult>> action)
    {
        app.MapPost(
            $"/api/agents/{{agentId:guid}}/skills/{{name}}/versions/{{version:int}}/{pathAction}",
            async (
                HttpContext context,
                Guid agentId,
                string name,
                int version,
                AgentControlService control,
                PostgresSkillStore store,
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
                    return Invalid("The skill lifecycle request is invalid.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    auditAction,
                    "skill",
                    TargetId(name, version),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                SkillStoreResult result = await action(
                    store,
                    configuration.OwnerUserId,
                    agentId,
                    name,
                    version,
                    clock.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                return await FinishSkillAsync(audit, handle, result, cancellationToken).ConfigureAwait(false);
            });
    }

    private static bool TryValidateEvaluationRequest(EvaluateLabRequest? request, out string? error)
    {
        error = null;
        if (request is null || request.TargetType is not ("Prompt" or "Skill" or "Proposal" or "Inline"))
        {
            error = "targetType must be Prompt, Skill, Proposal or Inline.";
            return false;
        }

        if (request.Fixture is not null
            && (request.Fixture.Length > 4000
                || StudioContentGuard.ContainsDisallowedControl(request.Fixture)))
        {
            error = "fixture must be at most 4000 characters without disallowed control characters.";
            return false;
        }

        if (request.TargetType is "Prompt" or "Skill")
        {
            if (!StudioContentGuard.IsSafeIdentifier(request.TargetName, 64)
                || request.TargetVersion is not (>= 1 and <= 10000)
                || request.TargetId is not null
                || request.Content is not null)
            {
                error = "Prompt and Skill evaluations require targetName and targetVersion only.";
                return false;
            }

            return true;
        }

        if (request.TargetType == "Proposal")
        {
            if (request.TargetId is null || request.TargetId == Guid.Empty
                || request.TargetName is not null
                || request.TargetVersion is not null
                || request.Content is not null)
            {
                error = "Proposal evaluation requires targetId only.";
                return false;
            }

            return true;
        }

        if (request.Content is null
            || request.Content.Length is 0 or > StudioContentGuard.MaximumLabInlineLength
            || StudioContentGuard.ContainsDisallowedControl(request.Content)
            || request.TargetName is not null
            || request.TargetVersion is not null
            || request.TargetId is not null)
        {
            error = "Inline evaluation requires bounded content only.";
            return false;
        }

        return true;
    }

    private static async Task<(string? Content, IResult? Failure)> ResolveEvaluationContentAsync(
        EvaluateLabRequest request,
        string ownerUserId,
        Guid agentId,
        PostgresPromptStore promptStore,
        PostgresSkillStore skillStore,
        PostgresEvolutionStore evolutionStore,
        CancellationToken cancellationToken)
    {
        switch (request.TargetType)
        {
            case "Prompt":
                {
                    PromptVersionRecord? prompt = await promptStore
                        .GetAsync(ownerUserId, agentId, request.TargetName!, request.TargetVersion!.Value, cancellationToken)
                        .ConfigureAwait(false);
                    return prompt is null
                        ? (null, Results.NotFound(new ApiError("NotFound", "The prompt version was not found.")))
                        : (prompt.Content, null);
                }
            case "Skill":
                {
                    SkillRecord? skill = await skillStore
                        .GetAsync(ownerUserId, agentId, request.TargetName!, request.TargetVersion!.Value, cancellationToken)
                        .ConfigureAwait(false);
                    if (skill is null)
                    {
                        return (null, Results.NotFound(new ApiError("NotFound", "The skill version was not found.")));
                    }

                    if (skill.Status == "Disabled")
                    {
                        return (null, Results.Conflict(new ApiError("SkillDisabled", "A disabled skill cannot be evaluated.")));
                    }

                    if (skill.Status == "Revoked")
                    {
                        return (null, Results.Conflict(new ApiError("SkillRevoked", "A revoked skill cannot be evaluated.")));
                    }

                    if (skill.Status == "Rejected")
                    {
                        return (null, Results.Conflict(new ApiError("SkillRejected", "A rejected skill cannot be evaluated.")));
                    }

                    return (skill.Content, null);
                }
            case "Proposal":
                {
                    EvolutionProposal? proposal = await evolutionStore
                        .GetProposalAsync(
                            new EvolutionScope(ownerUserId, agentId),
                            request.TargetId!.Value,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (proposal is null)
                    {
                        return (null, Results.NotFound(new ApiError("NotFound", "The evolution proposal was not found.")));
                    }

                    if (proposal.State == ProposalState.Rejected)
                    {
                        return (null, Results.Conflict(new ApiError("ProposalRejected", "A rejected proposal cannot be evaluated.")));
                    }

                    if (proposal.State == ProposalState.Revoked)
                    {
                        return (null, Results.Conflict(new ApiError("ProposalRevoked", "A revoked proposal cannot be evaluated.")));
                    }

                    return ($"{proposal.Title}\n{proposal.Rationale}", null);
                }
            default:
                return (request.Content, null);
        }
    }

    private static async Task<IResult> FinishSkillAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        SkillStoreResult result,
        CancellationToken cancellationToken)
    {
        if (result.Error != SkillStoreError.None || result.Record is null)
        {
            await audit.CompleteBestEffortAsync(handle, "Failed", result.Error.ToString()).ConfigureAwait(false);
            return result.Error switch
            {
                SkillStoreError.NotFound => Results.NotFound(new ApiError("NotFound", "The skill version was not found.")),
                SkillStoreError.NotReviewed => Results.Conflict(new ApiError("NotReviewed", "The skill version is not reviewed or cannot be activated from its current state.")),
                SkillStoreError.InvalidState => Results.Conflict(new ApiError("InvalidState", "The skill transition is not allowed from its current state.")),
                SkillStoreError.Revoked => Results.Conflict(new ApiError("Revoked", "A revoked skill cannot be re-enabled; register and review a new version.")),
                SkillStoreError.Duplicate => Results.Conflict(new ApiError("Duplicate", "The skill version already exists.")),
                SkillStoreError.StoreFailure => StoreUnavailable("The skill store is unavailable."),
                _ => Invalid("The skill request is invalid."),
            };
        }

        try
        {
            await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return AuditUnavailable();
        }

        return Results.Ok(new StudioSkillResponseDto(ToDetail(result.Record)));
    }

    private static StudioSkillSummaryDto ToSummary(SkillRecord record) =>
        new(
            record.Name,
            record.Version,
            record.Description,
            record.ContentHash,
            record.DeclaredCapabilities,
            record.License,
            record.Source,
            record.Status,
            record.CreatedBy,
            record.ReviewedBy,
            record.CreatedAt,
            record.ReviewedAt,
            record.ActivatedAt,
            record.UpdatedAt,
            TextOnly: true,
            CanGrantCapabilities: false);

    private static StudioSkillDetailDto ToDetail(SkillRecord record) =>
        new(
            record.Name,
            record.Version,
            record.Description,
            record.Content,
            record.ContentHash,
            record.DeclaredCapabilities,
            record.License,
            record.Source,
            record.Status,
            record.CreatedBy,
            record.ReviewedBy,
            record.CreatedAt,
            record.ReviewedAt,
            record.ActivatedAt,
            record.UpdatedAt,
            TextOnly: true,
            CanGrantCapabilities: false);

    private static string TargetId(string name, int version) =>
        $"{name}@{version.ToString(CultureInfo.InvariantCulture)}";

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
        (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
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
