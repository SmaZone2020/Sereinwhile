using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Tasks.Postgres;

public enum ToolGrantStoreError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Duplicate,
}

public sealed record ToolGrantStoreResult(ToolGrantStoreError Error, ToolGrant? Grant = null);

/// <summary>
/// Durable owner/Agent-scoped tool grants over the SW-0019 schema. Grants are
/// expiring, revocable and validated with the same tool/resource/class rules as
/// the deterministic task runtime. The store never executes a tool.
/// </summary>
public sealed class PostgresToolGrantStore : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresToolGrantStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<ToolGrantStoreResult> IssueAsync(
        ToolGrant grant,
        CancellationToken cancellationToken)
    {
        if (!ValidateGrant(grant))
        {
            return new ToolGrantStoreResult(ToolGrantStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.tool_grant (
                grant_id, owner_user_id, agent_id, tool_name, resource_prefix,
                tool_class, issued_at, expires_at, revoked_at, version)
            VALUES (
                @grant, @owner, @agent, @tool, @prefix,
                @class, @issuedAt, @expiresAt, @revokedAt, @version)
            ON CONFLICT (grant_id) DO NOTHING
            """,
            connection);
        insert.Parameters.AddWithValue("grant", grant.GrantId);
        insert.Parameters.AddWithValue("owner", grant.OwnerUserId);
        insert.Parameters.AddWithValue("agent", grant.AgentId);
        insert.Parameters.AddWithValue("tool", grant.ToolName);
        insert.Parameters.AddWithValue("prefix", grant.ResourcePrefix);
        insert.Parameters.AddWithValue("class", grant.Class.ToString());
        AddTimestamp(insert, "issuedAt", grant.IssuedAt);
        AddTimestamp(insert, "expiresAt", grant.ExpiresAt);
        AddTimestamp(insert, "revokedAt", grant.RevokedAt);
        insert.Parameters.AddWithValue("version", grant.Version);
        int affected = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 0
            ? new ToolGrantStoreResult(ToolGrantStoreError.Duplicate, grant)
            : new ToolGrantStoreResult(ToolGrantStoreError.None, grant);
    }

    public async ValueTask<IReadOnlyList<ToolGrant>> ListAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken,
        int limit = 200)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || limit is < 1 or > 500)
        {
            return Array.Empty<ToolGrant>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent ORDER BY issued_at, grant_id LIMIT @limit",
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("limit", limit);
        var grants = new List<ToolGrant>();
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            grants.Add(ReadGrant(reader));
        }

        return grants;
    }

    public async ValueTask<ToolGrantStoreResult> FindActiveAsync(
        string ownerUserId,
        Guid agentId,
        string toolName,
        string resource,
        ToolClass toolClass,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || string.IsNullOrWhiteSpace(toolName)
            || toolName.Length > 128
            || !IsSafeResource(resource)
            || !Enum.IsDefined(toolClass)
            || now == default)
        {
            return new ToolGrantStoreResult(ToolGrantStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent "
            + "AND tool_name = @tool AND tool_class = @class AND revoked_at IS NULL AND expires_at > @now "
            + "ORDER BY expires_at DESC, grant_id",
            connection);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("tool", toolName);
        select.Parameters.AddWithValue("class", toolClass.ToString());
        AddTimestamp(select, "now", now);
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ToolGrant grant = ReadGrant(reader);
            if (ResourceWithin(resource, grant.ResourcePrefix))
            {
                return new ToolGrantStoreResult(ToolGrantStoreError.None, grant);
            }
        }

        return new ToolGrantStoreResult(ToolGrantStoreError.NotFound);
    }

    public async ValueTask<ToolGrantStoreResult> RevokeAsync(
        string ownerUserId,
        Guid agentId,
        Guid grantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || grantId == Guid.Empty || now == default)
        {
            return new ToolGrantStoreResult(ToolGrantStoreError.InvalidRequest);
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        await using var select = new NpgsqlCommand(
            $"{SelectColumns} WHERE owner_user_id = @owner AND agent_id = @agent AND grant_id = @grant FOR UPDATE",
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        select.Parameters.AddWithValue("grant", grantId);
        ToolGrant? existing;
        await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            existing = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadGrant(reader) : null;
        }

        if (existing is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ToolGrantStoreResult(ToolGrantStoreError.NotFound);
        }

        if (existing.RevokedAt is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ToolGrantStoreResult(ToolGrantStoreError.None, existing);
        }

        ToolGrant revoked = existing with { RevokedAt = now, Version = existing.Version + 1 };
        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.tool_grant
            SET revoked_at = @revokedAt, version = @version
            WHERE owner_user_id = @owner AND agent_id = @agent AND grant_id = @grant
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            update.Parameters.AddWithValue("grant", grantId);
            update.Parameters.AddWithValue("version", revoked.Version);
            AddTimestamp(update, "revokedAt", now);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ToolGrantStoreResult(ToolGrantStoreError.None, revoked);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private const string SelectColumns =
        "SELECT grant_id, owner_user_id, agent_id, tool_name, resource_prefix, tool_class, "
        + "issued_at, expires_at, revoked_at, version FROM sereinwhile.tool_grant";

    private static ToolGrant ReadGrant(NpgsqlDataReader reader)
    {
        if (!Enum.TryParse(reader.GetString(5), ignoreCase: false, out ToolClass toolClass)
            || !Enum.IsDefined(toolClass))
        {
            throw new InvalidOperationException("The stored tool grant class is invalid.");
        }

        return new ToolGrant(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetGuid(2),
            reader.GetString(3),
            reader.GetString(4),
            toolClass,
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetInt64(9));
    }

    private static bool ValidateGrant(ToolGrant grant) =>
        grant is not null
        && grant.GrantId != Guid.Empty
        && IsIdentifier(grant.OwnerUserId)
        && grant.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(grant.ToolName)
        && grant.ToolName.Length <= 128
        && !string.IsNullOrWhiteSpace(grant.ResourcePrefix)
        && IsSafeResource(grant.ResourcePrefix)
        && Enum.IsDefined(grant.Class)
        && grant.IssuedAt != default
        && grant.ExpiresAt > grant.IssuedAt
        && grant.Version >= 1;

    private static bool ResourceWithin(string resource, string prefix)
    {
        string normalizedResource = resource.Replace('\\', '/');
        string normalizedPrefix = prefix.Replace('\\', '/');
        return normalizedResource.Equals(normalizedPrefix, StringComparison.OrdinalIgnoreCase)
            || normalizedResource.StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeResource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 512
            || value.StartsWith('/')
            || value.Contains(':', StringComparison.Ordinal)
            || value.Contains('\0'))
        {
            return false;
        }

        string[] segments = value.Replace('\\', '/').Split('/');
        return segments.All(segment =>
            segment.Length > 0
            && segment is not ("." or "..")
            && !segment.EndsWith(' ')
            && !segment.EndsWith('.'));
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });
}
