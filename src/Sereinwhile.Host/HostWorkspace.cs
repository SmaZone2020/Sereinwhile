using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Sereinwhile.Workspace;

namespace Sereinwhile.Host;

public enum WorkspaceStoreError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Conflict,
    VersionConflict,
    StoreFailure,
}

public sealed record WorkspaceRootRecord(
    string OwnerUserId,
    string WorkspaceId,
    string RootPath,
    IReadOnlyList<string> AllowedPrefixes,
    IReadOnlySet<WorkspaceOperation> AllowedOperations,
    WorkspaceState State,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

public sealed record WorkspaceRootResult(WorkspaceStoreError Error, WorkspaceRootRecord? Root = null);

public sealed record WorkspaceRootListResult(IReadOnlyList<WorkspaceRootRecord> Roots);

public sealed record WorkspaceGrantRecord(
    string OwnerUserId,
    Guid AgentId,
    Guid GrantId,
    string WorkspaceId,
    IReadOnlyList<string> RelativePrefixes,
    IReadOnlySet<WorkspaceOperation> Operations,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    long Version);

public sealed record WorkspaceGrantResult(WorkspaceStoreError Error, WorkspaceGrantRecord? Grant = null);

public sealed record WorkspaceGrantListResult(IReadOnlyList<WorkspaceGrantRecord> Grants);

/// <summary>
/// Durable owner-scoped workspace roots and owner/Agent-scoped revocable grants.
/// It never touches the filesystem; the endpoints perform trusted path rechecks.
/// </summary>
public sealed class PostgresWorkspaceStore : IAsyncDisposable
{
    private const int MaximumListedGrants = 200;
    private const int MaximumListedRoots = 100;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    public PostgresWorkspaceStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<WorkspaceRootResult> CreateRootAsync(
        string ownerUserId,
        string workspaceId,
        string rootPath,
        IReadOnlyList<string> allowedPrefixes,
        IReadOnlySet<WorkspaceOperation> allowedOperations,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || !IsWorkspaceId(workspaceId)
            || string.IsNullOrWhiteSpace(rootPath)
            || rootPath.Length > 1_024
            || allowedPrefixes is null
            || allowedOperations is null
            || allowedOperations.Count == 0
            || now == default)
        {
            return new WorkspaceRootResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.workspace_root (
                owner_user_id, workspace_id, root_path, allowed_prefixes,
                allowed_operations, state, version, created_at, updated_at, revoked_at)
            VALUES (
                @owner, @workspace, @root, @prefixes,
                @operations, 'Active', 1, @now, @now, NULL)
            ON CONFLICT (owner_user_id, workspace_id) DO NOTHING
            """,
            connection);
        insert.Parameters.AddWithValue("owner", ownerUserId);
        insert.Parameters.AddWithValue("workspace", workspaceId);
        insert.Parameters.AddWithValue("root", rootPath);
        AddJson(insert, "prefixes", allowedPrefixes);
        AddJson(insert, "operations", OperationNames(allowedOperations));
        AddTimestamp(insert, "now", now);
        int affected = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new WorkspaceRootResult(WorkspaceStoreError.Conflict)
            : new WorkspaceRootResult(
                WorkspaceStoreError.None,
                new WorkspaceRootRecord(
                    ownerUserId,
                    workspaceId,
                    rootPath,
                    allowedPrefixes.ToArray(),
                    new HashSet<WorkspaceOperation>(allowedOperations),
                    WorkspaceState.Active,
                    1,
                    now,
                    now,
                    null));
    }

    public async ValueTask<WorkspaceRootResult> UpdateRootAsync(
        string ownerUserId,
        string workspaceId,
        long expectedVersion,
        IReadOnlyList<string> allowedPrefixes,
        IReadOnlySet<WorkspaceOperation> allowedOperations,
        WorkspaceState state,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || !IsWorkspaceId(workspaceId)
            || expectedVersion < 1
            || allowedPrefixes is null
            || allowedOperations is null
            || allowedOperations.Count == 0
            || !Enum.IsDefined(state)
            || now == default)
        {
            return new WorkspaceRootResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        WorkspaceRootRecord? current = await LockRootAsync(
            connection,
            transaction,
            ownerUserId,
            workspaceId,
            cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.NotFound);
        }

        if (current.RevokedAt is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.Conflict);
        }

        if (current.Version != expectedVersion)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.VersionConflict);
        }

        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.workspace_root
            SET allowed_prefixes = @prefixes,
                allowed_operations = @operations,
                state = @state,
                version = version + 1,
                updated_at = @now
            WHERE owner_user_id = @owner AND workspace_id = @workspace AND version = @expectedVersion
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("workspace", workspaceId);
            update.Parameters.AddWithValue("expectedVersion", expectedVersion);
            AddJson(update, "prefixes", allowedPrefixes);
            AddJson(update, "operations", OperationNames(allowedOperations));
            update.Parameters.AddWithValue("state", state.ToString());
            AddTimestamp(update, "now", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        WorkspaceRootRecord? updated = await LockRootAsync(
            connection,
            transaction,
            ownerUserId,
            workspaceId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated is null
            ? new WorkspaceRootResult(WorkspaceStoreError.NotFound)
            : new WorkspaceRootResult(WorkspaceStoreError.None, updated);
    }

    public async ValueTask<WorkspaceRootResult> RevokeRootAsync(
        string ownerUserId,
        string workspaceId,
        long expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || !IsWorkspaceId(workspaceId)
            || expectedVersion < 1
            || now == default)
        {
            return new WorkspaceRootResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        WorkspaceRootRecord? current = await LockRootAsync(
            connection,
            transaction,
            ownerUserId,
            workspaceId,
            cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.NotFound);
        }

        if (current.RevokedAt is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.None, current);
        }

        if (current.Version != expectedVersion)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceRootResult(WorkspaceStoreError.VersionConflict);
        }

        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.workspace_root
            SET revoked_at = @now, version = version + 1, updated_at = @now
            WHERE owner_user_id = @owner AND workspace_id = @workspace AND version = @expectedVersion
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("workspace", workspaceId);
            update.Parameters.AddWithValue("expectedVersion", expectedVersion);
            AddTimestamp(update, "now", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        WorkspaceRootRecord? updated = await LockRootAsync(
            connection,
            transaction,
            ownerUserId,
            workspaceId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated is null
            ? new WorkspaceRootResult(WorkspaceStoreError.NotFound)
            : new WorkspaceRootResult(WorkspaceStoreError.None, updated);
    }

    public async ValueTask<WorkspaceRootResult> GetRootAsync(
        string ownerUserId,
        string workspaceId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || !IsWorkspaceId(workspaceId))
        {
            return new WorkspaceRootResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        WorkspaceRootRecord? root = await ReadRootAsync(
            connection,
            transaction: null,
            ownerUserId,
            workspaceId,
            cancellationToken).ConfigureAwait(false);
        return root is null
            ? new WorkspaceRootResult(WorkspaceStoreError.NotFound)
            : new WorkspaceRootResult(WorkspaceStoreError.None, root);
    }

    public async ValueTask<WorkspaceRootListResult> ListRootsAsync(
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId))
        {
            return new WorkspaceRootListResult([]);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"""
            {RootSelectColumns}
            WHERE owner_user_id = @owner
            ORDER BY workspace_id
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("limit", MaximumListedRoots);
        var roots = new List<WorkspaceRootRecord>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            roots.Add(ReadRoot(reader, ownerUserId));
        }

        return new WorkspaceRootListResult(roots);
    }

    public async ValueTask<WorkspaceGrantResult> IssueGrantAsync(
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        string workspaceId,
        IReadOnlyList<string> relativePrefixes,
        IReadOnlySet<WorkspaceOperation> operations,
        DateTimeOffset issuedAt,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || grantId == Guid.Empty
            || !IsWorkspaceId(workspaceId)
            || relativePrefixes is null
            || operations is null
            || operations.Count == 0
            || issuedAt == default
            || (expiresAt is not null && expiresAt <= issuedAt))
        {
            return new WorkspaceGrantResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.workspace_grant (
                owner_user_id, agent_id, grant_id, workspace_id, relative_prefixes,
                operations, issued_at, expires_at, revoked_at, version)
            VALUES (
                @owner, @agent, @grant, @workspace, @prefixes,
                @operations, @issuedAt, @expiresAt, NULL, 1)
            ON CONFLICT (owner_user_id, agent_id, grant_id) DO NOTHING
            """,
            connection);
        insert.Parameters.AddWithValue("owner", ownerUserId);
        insert.Parameters.AddWithValue("agent", agentId);
        insert.Parameters.AddWithValue("grant", grantId);
        insert.Parameters.AddWithValue("workspace", workspaceId);
        AddJson(insert, "prefixes", relativePrefixes);
        AddJson(insert, "operations", OperationNames(operations));
        AddTimestamp(insert, "issuedAt", issuedAt);
        AddTimestamp(insert, "expiresAt", expiresAt);
        int affected = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new WorkspaceGrantResult(WorkspaceStoreError.Conflict)
            : new WorkspaceGrantResult(
                WorkspaceStoreError.None,
                new WorkspaceGrantRecord(
                    ownerUserId,
                    agentId,
                    grantId,
                    workspaceId,
                    relativePrefixes.ToArray(),
                    new HashSet<WorkspaceOperation>(operations),
                    issuedAt,
                    expiresAt,
                    null,
                    1));
    }

    public async ValueTask<WorkspaceGrantResult> GetGrantAsync(
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || grantId == Guid.Empty)
        {
            return new WorkspaceGrantResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        WorkspaceGrantRecord? grant = await ReadGrantAsync(
            connection,
            transaction: null,
            ownerUserId,
            agentId,
            grantId,
            cancellationToken).ConfigureAwait(false);
        return grant is null
            ? new WorkspaceGrantResult(WorkspaceStoreError.NotFound)
            : new WorkspaceGrantResult(WorkspaceStoreError.None, grant);
    }

    public async ValueTask<WorkspaceGrantResult> FindGrantForOwnerAsync(
        string ownerUserId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || grantId == Guid.Empty)
        {
            return new WorkspaceGrantResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"""
            {GrantSelectColumns}
            WHERE owner_user_id = @owner AND grant_id = @grant
            ORDER BY issued_at DESC
            LIMIT 1
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("grant", grantId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new WorkspaceGrantResult(WorkspaceStoreError.None, ReadGrant(reader, ownerUserId))
            : new WorkspaceGrantResult(WorkspaceStoreError.NotFound);
    }

    public async ValueTask<WorkspaceGrantListResult> ListGrantsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return new WorkspaceGrantListResult([]);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"""
            {GrantSelectColumns}
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY issued_at DESC, grant_id DESC
            LIMIT @limit
            """,
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", MaximumListedGrants);
        var grants = new List<WorkspaceGrantRecord>();
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            grants.Add(ReadGrant(reader, ownerUserId));
        }

        return new WorkspaceGrantListResult(grants);
    }

    public async ValueTask<WorkspaceGrantResult> RevokeGrantAsync(
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        long expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || grantId == Guid.Empty
            || expectedVersion < 1
            || now == default)
        {
            return new WorkspaceGrantResult(WorkspaceStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        WorkspaceGrantRecord? current = await LockGrantAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            grantId,
            cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceGrantResult(WorkspaceStoreError.NotFound);
        }

        if (current.RevokedAt is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceGrantResult(WorkspaceStoreError.None, current);
        }

        if (current.Version != expectedVersion)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceGrantResult(WorkspaceStoreError.VersionConflict);
        }

        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.workspace_grant
            SET revoked_at = @now, version = version + 1
            WHERE owner_user_id = @owner AND agent_id = @agent AND grant_id = @grant
              AND version = @expectedVersion
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            update.Parameters.AddWithValue("grant", grantId);
            update.Parameters.AddWithValue("expectedVersion", expectedVersion);
            AddTimestamp(update, "now", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        WorkspaceGrantRecord? updated = await LockGrantAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            grantId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated is null
            ? new WorkspaceGrantResult(WorkspaceStoreError.NotFound)
            : new WorkspaceGrantResult(WorkspaceStoreError.None, updated);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private const string RootSelectColumns =
        "SELECT owner_user_id, workspace_id, root_path, allowed_prefixes::text, "
        + "allowed_operations::text, state, version, created_at, updated_at, revoked_at "
        + "FROM sereinwhile.workspace_root";

    private const string GrantSelectColumns =
        "SELECT owner_user_id, agent_id, grant_id, workspace_id, relative_prefixes::text, "
        + "operations::text, issued_at, expires_at, revoked_at, version "
        + "FROM sereinwhile.workspace_grant";

    private static async Task<WorkspaceRootRecord?> LockRootAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        string workspaceId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            $"{RootSelectColumns} WHERE owner_user_id = @owner AND workspace_id = @workspace FOR UPDATE",
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("workspace", workspaceId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRoot(reader, ownerUserId)
            : null;
    }

    private static async Task<WorkspaceRootRecord?> ReadRootAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        string workspaceId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            $"{RootSelectColumns} WHERE owner_user_id = @owner AND workspace_id = @workspace",
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("workspace", workspaceId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRoot(reader, ownerUserId)
            : null;
    }

    private static async Task<WorkspaceGrantRecord?> LockGrantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            $"""
            {GrantSelectColumns}
            WHERE owner_user_id = @owner AND agent_id = @agent AND grant_id = @grant
            FOR UPDATE
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("grant", grantId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadGrant(reader, ownerUserId)
            : null;
    }

    private static async Task<WorkspaceGrantRecord?> ReadGrantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            $"""
            {GrantSelectColumns}
            WHERE owner_user_id = @owner AND agent_id = @agent AND grant_id = @grant
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("grant", grantId);
        await using NpgsqlDataReader reader = await select
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadGrant(reader, ownerUserId)
            : null;
    }

    private static WorkspaceRootRecord ReadRoot(NpgsqlDataReader reader, string ownerUserId)
    {
        string stateText = reader.GetString(5);
        if (!Enum.TryParse(stateText, ignoreCase: false, out WorkspaceState state)
            || !Enum.IsDefined(state))
        {
            throw new InvalidOperationException("The stored workspace root state is invalid.");
        }

        return new WorkspaceRootRecord(
            ownerUserId,
            reader.GetString(1),
            reader.GetString(2),
            ReadStringList(reader.GetString(3), "workspace root prefixes"),
            ReadOperations(reader.GetString(4)),
            state,
            reader.GetInt64(6),
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetFieldValue<DateTimeOffset>(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9));
    }

    private static WorkspaceGrantRecord ReadGrant(NpgsqlDataReader reader, string ownerUserId) =>
        new(
            ownerUserId,
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetString(3),
            ReadStringList(reader.GetString(4), "workspace grant prefixes"),
            ReadOperations(reader.GetString(5)),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetInt64(9));

    private static IReadOnlyList<string> ReadStringList(string json, string label)
    {
        try
        {
            return JsonSerializer.Deserialize<IReadOnlyList<string>>(json, JsonOptions)
                ?? Array.Empty<string>();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"The stored {label} are invalid.", exception);
        }
    }

    private static IReadOnlySet<WorkspaceOperation> ReadOperations(string json)
    {
        IReadOnlyList<string> names = ReadStringList(json, "workspace operations");
        var result = new HashSet<WorkspaceOperation>();
        foreach (string name in names)
        {
            if (!Enum.TryParse(name, ignoreCase: false, out WorkspaceOperation operation)
                || !Enum.IsDefined(operation))
            {
                throw new InvalidOperationException("The stored workspace operations are invalid.");
            }

            result.Add(operation);
        }

        if (result.Count == 0)
        {
            throw new InvalidOperationException("The stored workspace operations are empty.");
        }

        return result;
    }

    private static IReadOnlyList<string> OperationNames(IReadOnlySet<WorkspaceOperation> operations) =>
        operations.OrderBy(operation => (int)operation).Select(operation => operation.ToString()).ToArray();

    private static void AddJson(NpgsqlCommand command, string name, object value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(value, JsonOptions),
        });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static bool IsWorkspaceId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-');
}

/// <summary>
/// Host-configured allowlisted commands for workspace Execute. No arbitrary shell
/// is ever launched; request arguments must match the configured allowlist and
/// are passed with ProcessStartInfo.ArgumentList without a shell.
/// </summary>
public sealed class HostWorkspaceCommandCatalog
{
    private const int MaximumFileBytes = 65_536;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private readonly IReadOnlyDictionary<string, WorkspaceCommandDefinition> _commands;

    private HostWorkspaceCommandCatalog(IReadOnlyDictionary<string, WorkspaceCommandDefinition> commands)
    {
        _commands = commands;
    }

    public static HostWorkspaceCommandCatalog Empty { get; } =
        new(new Dictionary<string, WorkspaceCommandDefinition>(StringComparer.Ordinal));

    public IReadOnlyCollection<WorkspaceCommandDefinition> Commands => _commands.Values.ToArray();

    public bool IsEmpty => _commands.Count == 0;

    public bool TryGet(string name, out WorkspaceCommandDefinition? definition) =>
        _commands.TryGetValue(name, out definition);

    public static HostWorkspaceCommandCatalog Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Empty;
        }

        FileInfo info = new(path);
        if (!info.Exists || info.Length is <= 0 or > MaximumFileBytes)
        {
            throw new InvalidOperationException("SEREINWHILE_WORKSPACE_COMMANDS_FILE is missing, empty or too large.");
        }

        WorkspaceCommandFileRequest? file;
        try
        {
            string json = File.ReadAllText(path);
            file = JsonSerializer.Deserialize<WorkspaceCommandFileRequest>(json, JsonOptions);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            throw new InvalidOperationException("SEREINWHILE_WORKSPACE_COMMANDS_FILE is invalid.", exception);
        }

        if (file?.Commands is null || file.Commands.Count > 16)
        {
            throw new InvalidOperationException("SEREINWHILE_WORKSPACE_COMMANDS_FILE must list at most 16 commands.");
        }

        var commands = new Dictionary<string, WorkspaceCommandDefinition>(StringComparer.Ordinal);
        foreach (WorkspaceCommandEntryRequest? entry in file.Commands)
        {
            if (entry is null
                || string.IsNullOrWhiteSpace(entry.Name)
                || entry.Name.Length > 64
                || !char.IsAsciiLetterLower(entry.Name[0])
                || !entry.Name.All(character => char.IsAsciiLetterLower(character)
                    || char.IsAsciiDigit(character)
                    || character is '.' or '_' or '-')
                || commands.ContainsKey(entry.Name)
                || entry.Executable is null
                || !IsAbsolutePath(entry.Executable)
                || entry.Executable.Length > 512
                || entry.FixedArguments is null
                || entry.FixedArguments.Count > 16
                || entry.FixedArguments.Any(argument => !IsBoundedArgument(argument, 512))
                || entry.AllowedArguments is null
                || entry.AllowedArguments.Count > 32
                || entry.AllowedArguments.Any(argument => !IsSafeArgument(argument))
                || entry.MaxExecutionSeconds is < 1 or > 30
                || entry.MaxOutputBytes is < 256 or > 65_536)
            {
                throw new InvalidOperationException("SEREINWHILE_WORKSPACE_COMMANDS_FILE contains an invalid command.");
            }

            commands.Add(
                entry.Name,
                new WorkspaceCommandDefinition(
                    entry.Name,
                    Path.GetFullPath(entry.Executable),
                    entry.FixedArguments.ToArray(),
                    entry.AllowedArguments.ToArray(),
                    entry.MaxExecutionSeconds,
                    entry.MaxOutputBytes));
        }

        return new HostWorkspaceCommandCatalog(commands);
    }

    private static bool IsAbsolutePath(string value) =>
        !value.Any(char.IsControl)
        && Path.IsPathFullyQualified(value);

    private static bool IsBoundedArgument(string? value, int maxLength) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= maxLength
        && !value.Any(character => char.IsControl(character) || character == '\0');

    private static bool IsSafeArgument(string? value) =>
        value is { Length: > 0 and <= 128 }
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':' or '@' or '/' or '=');
}

public sealed record WorkspaceCommandDefinition(
    string Name,
    string Executable,
    IReadOnlyList<string> FixedArguments,
    IReadOnlyList<string> AllowedArguments,
    int MaxExecutionSeconds,
    int MaxOutputBytes);

public sealed record WorkspaceCommandFileRequest(IReadOnlyList<WorkspaceCommandEntryRequest> Commands);

public sealed record WorkspaceCommandEntryRequest(
    string Name,
    string Executable,
    IReadOnlyList<string> FixedArguments,
    IReadOnlyList<string> AllowedArguments,
    int MaxExecutionSeconds,
    int MaxOutputBytes);
