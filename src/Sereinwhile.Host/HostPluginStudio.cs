using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Host;

public enum PluginStoreError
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

public sealed record PluginRecord(
    string OwnerUserId,
    string PluginId,
    string Version,
    string Name,
    string Description,
    string Publisher,
    string ProtocolVersion,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Permissions,
    string? Entrypoint,
    string License,
    string ManifestJson,
    string ManifestHash,
    string Status,
    long Revision,
    DateTimeOffset? ReviewedAt,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record PluginStoreResult(PluginStoreError Error, PluginRecord? Record = null);

public sealed record PluginManifestValue(
    string PluginId,
    string Version,
    string Name,
    string Description,
    string Publisher,
    string ProtocolVersion,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Permissions,
    string? Entrypoint,
    string License);

/// <summary>
/// Owner-scoped plugin manifest registry and lifecycle. This store records and
/// reviews metadata only; it never loads, resolves or executes plugin code.
/// </summary>
public sealed partial class PostgresPluginStore
{
    public const int MaximumListLimit = 100;
    public const string RuntimeExecutionMode = "metadata-only";
    private const string AllowedProtocol = "plugin-v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] AllowedCapabilities =
    [
        "Tool", "Sensor", "EventProvider", "Resource", "Channel", "UiExtension", "BackgroundWorker",
    ];
    private static readonly string[] ExecutableExtensions =
    [
        ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".ps1", ".psm1", ".sh", ".bash", ".zsh",
        ".py", ".js", ".mjs", ".cjs", ".ts", ".jar", ".vbs", ".scr",
    ];

    private readonly string _connectionString;

    public PostgresPluginStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public static bool TryValidateManifest(
        RegisterPluginManifestRequest? request,
        out PluginManifestValue? manifest,
        out string error)
    {
        manifest = null;
        error = "invalid";
        if (request is null
            || request.PluginId is null
            || request.Version is null
            || request.Name is null
            || request.Description is null
            || request.Publisher is null
            || request.ProtocolVersion is null
            || request.License is null
            || request.Capabilities is null
            || request.Permissions is null)
        {
            return false;
        }

        if (!PluginIdPattern().IsMatch(request.PluginId)
            || !PluginVersionPattern().IsMatch(request.Version)
            || !IsBoundedLine(request.Name, 1, 128)
            || !IsBoundedLine(request.Description, 1, 2000)
            || !IsBoundedLine(request.Publisher, 1, 128)
            || !string.Equals(request.ProtocolVersion, AllowedProtocol, StringComparison.Ordinal)
            || !IsBoundedLine(request.License, 1, 64))
        {
            return false;
        }

        if (request.Capabilities.Count > 16
            || request.Capabilities.Any(capability => capability is null
                || !AllowedCapabilities.Contains(capability, StringComparer.Ordinal))
            || request.Capabilities.Distinct(StringComparer.Ordinal).Count() != request.Capabilities.Count)
        {
            return false;
        }

        if (request.Permissions.Count > 16
            || request.Permissions.Any(permission => permission is null
                || !PermissionPattern().IsMatch(permission))
            || request.Permissions.Distinct(StringComparer.Ordinal).Count() != request.Permissions.Count)
        {
            return false;
        }

        if (!TryValidateEntrypoint(request.Entrypoint, out string? entrypoint))
        {
            return false;
        }

        manifest = new PluginManifestValue(
            request.PluginId,
            request.Version,
            request.Name,
            request.Description,
            request.Publisher,
            request.ProtocolVersion,
            request.Capabilities.ToArray(),
            request.Permissions.ToArray(),
            entrypoint,
            request.License);
        return true;
    }

    private static bool TryValidateEntrypoint(string? value, out string? entrypoint)
    {
        entrypoint = null;
        if (value is null)
        {
            return true;
        }

        if (value.Length is 0 or > 256
            || !EntrypointPattern().IsMatch(value)
            || value.Contains("..", StringComparison.Ordinal)
            || value.Contains("//", StringComparison.Ordinal)
            || value.Contains(':', StringComparison.Ordinal)
            || ExecutableExtensions.Any(extension =>
                value.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        entrypoint = value;
        return true;
    }

    public async Task<PluginStoreResult> RegisterAsync(
        string ownerUserId,
        PluginManifestValue manifest,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        string manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
        string hash = StudioContentGuard.HashText(manifestJson);
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.plugin_record (
                    owner_user_id, plugin_id, plugin_version, name, description, publisher,
                    protocol_version, capabilities, permissions, entrypoint, license, manifest,
                    manifest_hash, status, revision, reviewed_at, reviewed_by, created_at, updated_at)
                VALUES (
                    @owner, @pluginId, @version, @name, @description, @publisher,
                    @protocol, @capabilities, @permissions, @entrypoint, @license,
                    @manifest, @hash, 'Quarantined', 1, NULL, NULL, @now, @now)
                ON CONFLICT (owner_user_id, plugin_id, plugin_version) DO NOTHING
                """,
                connection);
            command.Parameters.AddWithValue("owner", ownerUserId);
            command.Parameters.AddWithValue("pluginId", manifest.PluginId);
            command.Parameters.AddWithValue("version", manifest.Version);
            command.Parameters.AddWithValue("name", manifest.Name);
            command.Parameters.AddWithValue("description", manifest.Description);
            command.Parameters.AddWithValue("publisher", manifest.Publisher);
            command.Parameters.AddWithValue("protocol", manifest.ProtocolVersion);
            command.Parameters.Add(new NpgsqlParameter("capabilities", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(manifest.Capabilities, JsonOptions),
            });
            command.Parameters.Add(new NpgsqlParameter("permissions", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(manifest.Permissions, JsonOptions),
            });
            command.Parameters.Add(new NpgsqlParameter("entrypoint", NpgsqlDbType.Text)
            {
                Value = (object?)manifest.Entrypoint ?? DBNull.Value,
            });
            command.Parameters.AddWithValue("license", manifest.License);
            command.Parameters.Add(new NpgsqlParameter("manifest", NpgsqlDbType.Jsonb)
            {
                Value = manifestJson,
            });
            command.Parameters.AddWithValue("hash", hash);
            AddTimestamp(command, "now", now);
            int inserted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (inserted == 0)
            {
                return new PluginStoreResult(PluginStoreError.Duplicate);
            }

            PluginRecord? record = await GetOnConnectionAsync(
                connection,
                null,
                ownerUserId,
                manifest.PluginId,
                manifest.Version,
                cancellationToken).ConfigureAwait(false);
            return record is null
                ? new PluginStoreResult(PluginStoreError.StoreFailure)
                : new PluginStoreResult(PluginStoreError.None, record);
        }
        catch (NpgsqlException)
        {
            return new PluginStoreResult(PluginStoreError.StoreFailure);
        }
    }

    public async Task<IReadOnlyList<PluginRecord>> ListAsync(
        string ownerUserId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > MaximumListLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT owner_user_id, plugin_id, plugin_version, name, description, publisher,
                   protocol_version, capabilities, permissions, entrypoint, license, manifest,
                   manifest_hash, status, revision, reviewed_at, reviewed_by, created_at, updated_at
            FROM sereinwhile.plugin_record
            WHERE owner_user_id = @owner
            ORDER BY updated_at DESC, plugin_id, plugin_version DESC
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("limit", limit);
        var records = new List<PluginRecord>(limit);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader));
        }

        return records;
    }

    public async Task<PluginStoreResult> GetAsync(
        string ownerUserId,
        string pluginId,
        string version,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            PluginRecord? record = await GetOnConnectionAsync(
                connection,
                null,
                ownerUserId,
                pluginId,
                version,
                cancellationToken).ConfigureAwait(false);
            return record is null
                ? new PluginStoreResult(PluginStoreError.NotFound)
                : new PluginStoreResult(PluginStoreError.None, record);
        }
        catch (NpgsqlException)
        {
            return new PluginStoreResult(PluginStoreError.StoreFailure);
        }
    }

    public Task<PluginStoreResult> ReviewAsync(
        string ownerUserId,
        string pluginId,
        string version,
        bool approve,
        string reviewer,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            pluginId,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Quarantined" },
            PluginStoreError.InvalidState,
            async (connection, transaction, _) =>
                await UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.plugin_record
                    SET status = @next, reviewed_at = @now, reviewed_by = @reviewer,
                        revision = revision + 1, updated_at = @now
                    WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
                    """,
                    new Dictionary<string, object?>
                    {
                        ["next"] = approve ? "Reviewed" : "Rejected",
                        ["reviewer"] = reviewer,
                    },
                    ownerUserId,
                    pluginId,
                    version,
                    now,
                    cancellationToken).ConfigureAwait(false),
            cancellationToken);

    public Task<PluginStoreResult> EnableAsync(
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            pluginId,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Reviewed", "Disabled" },
            PluginStoreError.NotReviewed,
            (connection, transaction, _) =>
                EnableOnTransactionAsync(
                    connection,
                    transaction,
                    ownerUserId,
                    pluginId,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Enabled");

    public Task<PluginStoreResult> DisableAsync(
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            pluginId,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal) { "Enabled" },
            PluginStoreError.InvalidState,
            (connection, transaction, _) =>
                UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.plugin_record
                    SET status = 'Disabled', revision = revision + 1, updated_at = @now
                    WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
                    """,
                    null,
                    ownerUserId,
                    pluginId,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Disabled");

    public Task<PluginStoreResult> RevokeAsync(
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        TransitionAsync(
            ownerUserId,
            pluginId,
            version,
            now,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "Quarantined", "Reviewed", "Rejected", "Enabled", "Disabled",
            },
            PluginStoreError.InvalidState,
            (connection, transaction, _) =>
                UpdateAsync(
                    connection,
                    transaction,
                    """
                    UPDATE sereinwhile.plugin_record
                    SET status = 'Revoked', revision = revision + 1, updated_at = @now
                    WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
                    """,
                    null,
                    ownerUserId,
                    pluginId,
                    version,
                    now,
                    cancellationToken),
            cancellationToken,
            idempotentState: "Revoked",
            allowRevokedNoop: true);

    private async Task<PluginStoreResult> TransitionAsync(
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        HashSet<string> allowedStates,
        PluginStoreError deniedError,
        Func<NpgsqlConnection, NpgsqlTransaction, PluginRecord, Task<PluginRecord?>> apply,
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
            PluginRecord? current = await LockOnConnectionAsync(
                connection,
                transaction,
                ownerUserId,
                pluginId,
                version,
                cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PluginStoreResult(PluginStoreError.NotFound);
            }

            if (current.Status == "Revoked")
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return allowRevokedNoop
                    ? new PluginStoreResult(PluginStoreError.None, current)
                    : new PluginStoreResult(PluginStoreError.Revoked, current);
            }

            if (idempotentState is not null && current.Status == idempotentState)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new PluginStoreResult(PluginStoreError.None, current);
            }

            if (!allowedStates.Contains(current.Status))
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                PluginStoreError error = deniedError == PluginStoreError.NotReviewed
                    && current.Status is "Quarantined" or "Rejected"
                        ? PluginStoreError.NotReviewed
                        : deniedError == PluginStoreError.NotReviewed
                            ? PluginStoreError.InvalidState
                            : deniedError;
                return new PluginStoreResult(error, current);
            }

            PluginRecord? updated = await apply(connection, transaction, current).ConfigureAwait(false);
            if (updated is null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new PluginStoreResult(PluginStoreError.StoreFailure);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new PluginStoreResult(PluginStoreError.None, updated);
        }
        catch (NpgsqlException)
        {
            return new PluginStoreResult(PluginStoreError.StoreFailure);
        }
    }

    private static async Task<PluginRecord?> EnableOnTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using (var disableOthers = new NpgsqlCommand(
            """
            UPDATE sereinwhile.plugin_record
            SET status = 'Disabled', revision = revision + 1, updated_at = @now
            WHERE owner_user_id = @owner AND plugin_id = @plugin AND status = 'Enabled'
              AND plugin_version <> @version
            """,
            connection,
            transaction))
        {
            disableOthers.Parameters.AddWithValue("owner", ownerUserId);
            disableOthers.Parameters.AddWithValue("plugin", pluginId);
            disableOthers.Parameters.AddWithValue("version", version);
            AddTimestamp(disableOthers, "now", now);
            await disableOthers.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var enable = new NpgsqlCommand(
            """
            UPDATE sereinwhile.plugin_record
            SET status = 'Enabled', revision = revision + 1, updated_at = @now
            WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
            """,
            connection,
            transaction))
        {
            enable.Parameters.AddWithValue("owner", ownerUserId);
            enable.Parameters.AddWithValue("plugin", pluginId);
            enable.Parameters.AddWithValue("version", version);
            AddTimestamp(enable, "now", now);
            await enable.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return await GetOnConnectionAsync(
            connection,
            transaction,
            ownerUserId,
            pluginId,
            version,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PluginRecord?> UpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Dictionary<string, object?>? extra,
        string ownerUserId,
        string pluginId,
        string version,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("plugin", pluginId);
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
            pluginId,
            version,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PluginRecord?> LockOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        string pluginId,
        string version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT owner_user_id, plugin_id, plugin_version, name, description, publisher,
                   protocol_version, capabilities, permissions, entrypoint, license, manifest,
                   manifest_hash, status, revision, reviewed_at, reviewed_by, created_at, updated_at
            FROM sereinwhile.plugin_record
            WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
            FOR UPDATE
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("plugin", pluginId);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    private static async Task<PluginRecord?> GetOnConnectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        string pluginId,
        string version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT owner_user_id, plugin_id, plugin_version, name, description, publisher,
                   protocol_version, capabilities, permissions, entrypoint, license, manifest,
                   manifest_hash, status, revision, reviewed_at, reviewed_by, created_at, updated_at
            FROM sereinwhile.plugin_record
            WHERE owner_user_id = @owner AND plugin_id = @plugin AND plugin_version = @version
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("plugin", pluginId);
        command.Parameters.AddWithValue("version", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    private static PluginRecord ReadRecord(NpgsqlDataReader reader)
    {
        string manifest = reader.GetString(11);
        string[] capabilities = JsonSerializer.Deserialize<string[]>(reader.GetString(7), JsonOptions) ?? [];
        string[] permissions = JsonSerializer.Deserialize<string[]>(reader.GetString(8), JsonOptions) ?? [];
        return new PluginRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            capabilities,
            permissions,
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            manifest,
            reader.GetString(12),
            reader.GetString(13),
            reader.GetInt64(14),
            reader.IsDBNull(15) ? null : ToDateTimeOffset(reader.GetDateTime(15)),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            ToDateTimeOffset(reader.GetDateTime(17)),
            ToDateTimeOffset(reader.GetDateTime(18)));
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static bool IsBoundedLine(string? value, int minimum, int maximum) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length >= minimum
        && value.Length <= maximum
        && !value.Any(char.IsControl);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PluginIdPattern();

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}(?:[-+][0-9A-Za-z.-]{1,32})?$", RegexOptions.CultureInvariant)]
    private static partial Regex PluginVersionPattern();

    [GeneratedRegex("^[a-z][a-z0-9._:-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PermissionPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._/-]{0,255}$", RegexOptions.CultureInvariant)]
    private static partial Regex EntrypointPattern();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RegisterPluginManifestRequest(
    string PluginId,
    string Version,
    string Name,
    string Description,
    string Publisher,
    string ProtocolVersion,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Permissions,
    string? Entrypoint,
    string License);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewPluginRequest(bool? Approve);

public sealed record PluginDto(
    string PluginId,
    string Version,
    string Name,
    string Description,
    string Publisher,
    string ProtocolVersion,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Permissions,
    string? Entrypoint,
    string License,
    string ManifestHash,
    string Status,
    long Revision,
    DateTimeOffset? ReviewedAt,
    string? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string RuntimeExecution,
    bool CodeLoaded);

public sealed record PluginListDto(IReadOnlyList<PluginDto> Plugins);

public sealed record PluginResponseDto(PluginDto? Plugin);

internal static class HostPluginEndpoints
{
    private const int DefaultListLimit = 50;

    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/plugins",
            async (
                HttpContext context,
                int? limit,
                PostgresPluginStore store,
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

                int boundedLimit = limit ?? DefaultListLimit;
                if (boundedLimit is < 1 or > PostgresPluginStore.MaximumListLimit)
                {
                    return Invalid("The plugin list limit is invalid.");
                }

                try
                {
                    IReadOnlyList<PluginRecord> records = await store
                        .ListAsync(configuration.OwnerUserId, boundedLimit, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new PluginListDto(records.Select(ToDto).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/plugins/{pluginId}/{version}",
            async (
                HttpContext context,
                string pluginId,
                string version,
                PostgresPluginStore store,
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

                PluginStoreResult result = await store
                    .GetAsync(configuration.OwnerUserId, pluginId, version, cancellationToken)
                    .ConfigureAwait(false);
                return result.Error == PluginStoreError.None && result.Record is not null
                    ? Results.Ok(new PluginResponseDto(ToDto(result.Record)))
                    : ErrorResult(result.Error);
            });

        app.MapPost(
            "/api/plugins",
            async (
                HttpContext context,
                RegisterPluginManifestRequest request,
                PostgresPluginStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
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

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (!PostgresPluginStore.TryValidateManifest(request, out PluginManifestValue? manifest, out _)
                    || manifest is null)
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "The plugin manifest is invalid, contains unsafe paths/executables or unknown fields."));
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    "plugin.register",
                    TargetId(manifest.PluginId, manifest.Version),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PluginStoreResult result = await store
                    .RegisterAsync(configuration.OwnerUserId, manifest, clock.GetUtcNow(), cancellationToken)
                    .ConfigureAwait(false);
                return await FinishAsync(audit, handle, result, cancellationToken)
                    .ConfigureAwait(false);
            });

        app.MapPost(
            "/api/plugins/{pluginId}/{version}/review",
            async (
                HttpContext context,
                string pluginId,
                string version,
                ReviewPluginRequest request,
                PostgresPluginStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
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

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (request?.Approve is not { } approve)
                {
                    return Invalid("approve is required.");
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    "plugin.review",
                    TargetId(pluginId, version),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PluginStoreResult result = await store
                    .ReviewAsync(
                        configuration.OwnerUserId,
                        pluginId,
                        version,
                        approve,
                        configuration.OwnerUserId,
                        clock.GetUtcNow(),
                        cancellationToken)
                    .ConfigureAwait(false);
                return await FinishAsync(audit, handle, result, cancellationToken)
                    .ConfigureAwait(false);
            });

        MapLifecycle(
            app,
            configuration,
            authService,
            "enable",
            "plugin.enable",
            (store, owner, pluginId, version, now, cancellationToken) =>
                store.EnableAsync(owner, pluginId, version, now, cancellationToken));
        MapLifecycle(
            app,
            configuration,
            authService,
            "disable",
            "plugin.disable",
            (store, owner, pluginId, version, now, cancellationToken) =>
                store.DisableAsync(owner, pluginId, version, now, cancellationToken));
        MapLifecycle(
            app,
            configuration,
            authService,
            "revoke",
            "plugin.revoke",
            (store, owner, pluginId, version, now, cancellationToken) =>
                store.RevokeAsync(owner, pluginId, version, now, cancellationToken));
    }

    private static void MapLifecycle(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService,
        string pathAction,
        string auditAction,
        Func<PostgresPluginStore, string, string, string, DateTimeOffset, CancellationToken, Task<PluginStoreResult>> action)
    {
        app.MapPost(
            $"/api/plugins/{{pluginId}}/{{version}}/{pathAction}",
            async (
                HttpContext context,
                string pluginId,
                string version,
                PostgresPluginStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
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

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    auditAction,
                    TargetId(pluginId, version),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                PluginStoreResult result = await action(
                    store,
                    configuration.OwnerUserId,
                    pluginId,
                    version,
                    clock.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                return await FinishAsync(audit, handle, result, cancellationToken)
                    .ConfigureAwait(false);
            });
    }

    private static async Task<IResult> FinishAsync(
        HostAuditRecorder audit,
        HostAuditHandle handle,
        PluginStoreResult result,
        CancellationToken cancellationToken)
    {
        if (result.Error != PluginStoreError.None || result.Record is null)
        {
            await audit.CompleteBestEffortAsync(handle, "Failed", result.Error.ToString())
                .ConfigureAwait(false);
            return ErrorResult(result.Error);
        }

        try
        {
            await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return AuditUnavailable();
        }

        return Results.Ok(new PluginResponseDto(ToDto(result.Record)));
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        string action,
        string targetId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await audit.BeginRequiredAsync(
                null,
                "management",
                action,
                "plugin",
                targetId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static string TargetId(string pluginId, string version) =>
        $"{Bound(pluginId, 64)}@{Bound(version, 64)}";

    private static string Bound(string value, int max) =>
        value.Length is > 0 && value.Length <= max && !value.Any(char.IsControl)
            ? value
            : "invalid";

    private static PluginDto ToDto(PluginRecord record) =>
        new(
            record.PluginId,
            record.Version,
            record.Name,
            record.Description,
            record.Publisher,
            record.ProtocolVersion,
            record.Capabilities,
            record.Permissions,
            record.Entrypoint,
            record.License,
            record.ManifestHash,
            record.Status,
            record.Revision,
            record.ReviewedAt,
            record.ReviewedBy,
            record.CreatedAt,
            record.UpdatedAt,
            PostgresPluginStore.RuntimeExecutionMode,
            CodeLoaded: false);

    private static IResult ErrorResult(PluginStoreError error) => error switch
    {
        PluginStoreError.Duplicate => Results.Conflict(new ApiError("Duplicate", "This plugin version already exists.")),
        PluginStoreError.NotFound => Results.NotFound(new ApiError("NotFound", "The plugin record was not found.")),
        PluginStoreError.NotReviewed => Results.Conflict(new ApiError("NotReviewed", "The plugin version is not reviewed.")),
        PluginStoreError.InvalidState => Results.Conflict(new ApiError("InvalidState", "The plugin lifecycle transition is not allowed from its current state.")),
        PluginStoreError.Revoked => Results.Conflict(new ApiError("Revoked", "A revoked plugin version cannot be re-enabled; register and review a new version.")),
        PluginStoreError.StoreFailure => StoreUnavailable(),
        _ => Invalid("The plugin request is invalid."),
    };

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiError("InvalidRequest", message));

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The plugin store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError("AuditUnavailable", "The plugin change cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
