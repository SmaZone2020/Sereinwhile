using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.WorldModel.Postgres;

/// <summary>
/// PostgreSQL-backed temporal world model over the SW-0020 schema. The caller
/// applies the schema; this adapter performs no migration. Mutations take a
/// per-project-scope advisory lock so remember, supersede and delete serialize.
/// </summary>
public sealed class PostgresWorldStore : IAsyncDisposable
{
    private const string ClaimSelect = """
        SELECT c.owner_user_id, c.agent_id, c.project_id, c.claim_id, c.subject,
               c.predicate, c.value, c.valid_from, c.valid_until, c.source_kind,
               c.source_reference, c.source_hash, c.source_observed_at, c.status,
               c.version, c.created_at,
               ARRAY(
                   SELECT d.derived_from
                   FROM sereinwhile.world_derived_from d
                   WHERE d.owner_user_id = c.owner_user_id
                     AND d.agent_id = c.agent_id
                     AND d.project_id = c.project_id
                     AND d.claim_id = c.claim_id
                   ORDER BY d.derived_from
               ) AS derived_from
        FROM sereinwhile.world_claim c
        """;

    private readonly NpgsqlDataSource _dataSource;

    public PostgresWorldStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<WorldResult> RememberAsync(
        WorldClaim claim,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateClaim(claim) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid claim");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        await AcquireScopeLockAsync(connection, transaction, claim.Scope, cancellationToken).ConfigureAwait(false);

        WorldClaim? existing = await ReadAsync(connection, transaction, claim.Scope, claim.ClaimId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorldResult(WorldError.Duplicate, existing, null, "claim id already exists");
        }

        if (!await DerivedParentsAreUsableAsync(connection, transaction, claim, cancellationToken).ConfigureAwait(false))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(WorldError.InvalidRequest, "derived-from parent is missing, out of scope or deleted");
        }

        WorldClaim? conflict = await FindOverlapAsync(connection, transaction, claim, sameValue: false, cancellationToken)
            .ConfigureAwait(false);
        if (conflict is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorldResult(WorldError.Conflict, null, conflict, "overlapping different value");
        }

        WorldClaim? duplicate = await FindOverlapAsync(connection, transaction, claim, sameValue: true, cancellationToken)
            .ConfigureAwait(false);
        if (duplicate is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WorldResult(WorldError.Duplicate, duplicate, null, "overlapping identical value");
        }

        WorldClaim stored = claim with
        {
            Status = ClaimStatus.Active,
            Version = Math.Max(1, claim.Version),
            CreatedAt = claim.CreatedAt == default ? now : claim.CreatedAt,
        };
        await InsertAsync(connection, transaction, stored, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new WorldResult(WorldError.None, stored, null, "stored");
    }

    public async ValueTask<WorldResult> IngestFileEventAsync(
        WorldFileEvent fileEvent,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateFileEvent(fileEvent) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid file event");
        }

        var claim = new WorldClaim(
            fileEvent.EventId,
            fileEvent.Scope,
            fileEvent.RelativePath,
            "file.event",
            fileEvent.Kind,
            fileEvent.ObservedAt,
            fileEvent.ValidUntil,
            new WorldSource("file", fileEvent.RelativePath, fileEvent.ContentHash, fileEvent.ObservedAt),
            ClaimStatus.Active,
            Array.Empty<Guid>(),
            Version: 1,
            CreatedAt: now);
        return await RememberAsync(claim, now, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<WorldClaim>> RecallAsync(
        WorldScope scope,
        DateTimeOffset at,
        string? subject,
        string? predicate,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope)
            || at == default
            || (subject is not null && (subject.Length == 0 || subject.Length > 512))
            || (predicate is not null && (predicate.Length == 0 || predicate.Length > 128)))
        {
            return Array.Empty<WorldClaim>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            {ClaimSelect}
            WHERE c.owner_user_id = @owner AND c.agent_id = @agent AND c.project_id = @project
              AND c.status = 'Active'
              AND c.valid_from <= @at
              AND (c.valid_until IS NULL OR c.valid_until > @at)
              AND (@subject IS NULL OR c.subject = @subject)
              AND (@predicate IS NULL OR c.predicate = @predicate)
            ORDER BY c.valid_from, c.claim_id
            """,
            connection);
        AddScope(command, scope);
        AddTimestamp(command, "at", at);
        command.Parameters.Add(new NpgsqlParameter("subject", NpgsqlDbType.Text) { Value = (object?)subject ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("predicate", NpgsqlDbType.Text) { Value = (object?)predicate ?? DBNull.Value });

        var claims = new List<WorldClaim>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            claims.Add(Map(reader));
        }

        return claims;
    }

    public async ValueTask<WorldResult> SupersedeAsync(
        Guid claimId,
        WorldScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (claimId == Guid.Empty || !ValidateScope(scope) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid supersede request");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        await AcquireScopeLockAsync(connection, transaction, scope, cancellationToken).ConfigureAwait(false);
        WorldClaim? claim = await ReadForUpdateAsync(connection, transaction, scope, claimId, cancellationToken)
            .ConfigureAwait(false);
        if (claim is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(WorldError.NotFound, "claim not found");
        }

        if (claim.Status == ClaimStatus.Deleted)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(WorldError.NotFound, "claim is deleted");
        }

        if (now <= claim.ValidFrom)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(WorldError.InvalidRequest, "supersede time is not after the claim start");
        }

        DateTimeOffset validUntil = claim.ValidUntil is null || claim.ValidUntil > now
            ? now
            : claim.ValidUntil.Value;
        await using (var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.world_claim
            SET status = 'Superseded', valid_until = @until, version = version + 1
            WHERE owner_user_id = @owner AND agent_id = @agent AND project_id = @project
              AND claim_id = @claim
            """,
            connection,
            transaction))
        {
            AddScope(command, scope);
            command.Parameters.AddWithValue("claim", claimId);
            AddTimestamp(command, "until", validUntil);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        WorldClaim superseded = await ReadAsync(connection, transaction, scope, claimId, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("The superseded claim was not found.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new WorldResult(WorldError.None, superseded, null, "superseded");
    }

    public async ValueTask<WorldResult> DeleteAsync(
        Guid claimId,
        WorldScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (claimId == Guid.Empty || !ValidateScope(scope) || now == default)
        {
            return Error(WorldError.InvalidRequest, "invalid delete request");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        await AcquireScopeLockAsync(connection, transaction, scope, cancellationToken).ConfigureAwait(false);
        WorldClaim? root = await ReadForUpdateAsync(connection, transaction, scope, claimId, cancellationToken)
            .ConfigureAwait(false);
        if (root is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(WorldError.NotFound, "claim not found");
        }

        int affected;
        await using (var command = new NpgsqlCommand(
            """
            WITH RECURSIVE targets(claim_id) AS (
                SELECT @claim
                UNION
                SELECT d.claim_id
                FROM sereinwhile.world_derived_from d
                JOIN targets t ON d.derived_from = t.claim_id
                WHERE d.owner_user_id = @owner AND d.agent_id = @agent AND d.project_id = @project
            )
            UPDATE sereinwhile.world_claim c
            SET status = 'Deleted', version = c.version + 1
            FROM targets t
            WHERE c.owner_user_id = @owner AND c.agent_id = @agent AND c.project_id = @project
              AND c.claim_id = t.claim_id
              AND c.status <> 'Deleted'
            """,
            connection,
            transaction))
        {
            AddScope(command, scope);
            command.Parameters.AddWithValue("claim", claimId);
            affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        WorldClaim deleted = await ReadAsync(connection, transaction, scope, claimId, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("The deleted claim was not found.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new WorldResult(WorldError.None, deleted, null, $"deleted {affected}", Affected: affected);
    }

    public async ValueTask<WorldClaim?> GetAsync(
        Guid claimId,
        WorldScope scope,
        CancellationToken cancellationToken)
    {
        if (claimId == Guid.Empty || !ValidateScope(scope))
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await ReadAsync(connection, null, scope, claimId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<string>> ListProjectsAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || limit is < 1 or > 100)
        {
            return Array.Empty<string>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT DISTINCT project_id
            FROM sereinwhile.world_claim
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY project_id
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("limit", limit);
        var projects = new List<string>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            projects.Add(reader.GetString(0));
        }

        return projects;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task<WorldClaim?> ReadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        WorldScope scope,
        Guid claimId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"{ClaimSelect} WHERE c.owner_user_id = @owner AND c.agent_id = @agent AND c.project_id = @project AND c.claim_id = @claim",
            connection,
            transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("claim", claimId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task<WorldClaim?> ReadForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        WorldScope scope,
        Guid claimId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"{ClaimSelect} WHERE c.owner_user_id = @owner AND c.agent_id = @agent AND c.project_id = @project AND c.claim_id = @claim FOR UPDATE OF c",
            connection,
            transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("claim", claimId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task<WorldClaim?> FindOverlapAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        WorldClaim claim,
        bool sameValue,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            {ClaimSelect}
            WHERE c.owner_user_id = @owner AND c.agent_id = @agent AND c.project_id = @project
              AND c.status = 'Active'
              AND c.subject = @subject
              AND c.predicate = @predicate
              AND (c.valid_until IS NULL OR c.valid_until > @validFrom)
              AND (@validUntil IS NULL OR @validUntil > c.valid_from)
              AND c.value {(sameValue ? "=" : "<>")} @value
            ORDER BY c.valid_from, c.claim_id
            LIMIT 1
            """,
            connection,
            transaction);
        AddScope(command, claim.Scope);
        command.Parameters.AddWithValue("subject", claim.Subject);
        command.Parameters.AddWithValue("predicate", claim.Predicate);
        command.Parameters.AddWithValue("value", claim.Value);
        AddTimestamp(command, "validFrom", claim.ValidFrom);
        AddTimestamp(command, "validUntil", claim.ValidUntil);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task InsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        WorldClaim claim,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.world_claim (
                owner_user_id, agent_id, project_id, claim_id, subject, predicate, value,
                valid_from, valid_until, source_kind, source_reference, source_hash,
                source_observed_at, status, version, created_at)
            VALUES (
                @owner, @agent, @project, @claim, @subject, @predicate, @value,
                @validFrom, @validUntil, @sourceKind, @sourceReference, @sourceHash,
                @sourceObservedAt, @status, @version, @createdAt)
            """,
            connection,
            transaction))
        {
            AddScope(command, claim.Scope);
            command.Parameters.AddWithValue("claim", claim.ClaimId);
            command.Parameters.AddWithValue("subject", claim.Subject);
            command.Parameters.AddWithValue("predicate", claim.Predicate);
            command.Parameters.AddWithValue("value", claim.Value);
            AddTimestamp(command, "validFrom", claim.ValidFrom);
            AddTimestamp(command, "validUntil", claim.ValidUntil);
            command.Parameters.AddWithValue("sourceKind", claim.Source.Kind);
            command.Parameters.AddWithValue("sourceReference", claim.Source.Reference);
            command.Parameters.AddWithValue("sourceHash", claim.Source.ContentHash);
            AddTimestamp(command, "sourceObservedAt", claim.Source.ObservedAt);
            command.Parameters.AddWithValue("status", claim.Status.ToString());
            command.Parameters.AddWithValue("version", claim.Version);
            AddTimestamp(command, "createdAt", claim.CreatedAt == default ? now : claim.CreatedAt);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (Guid derivedFrom in claim.DerivedFrom)
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.world_derived_from (
                    owner_user_id, agent_id, project_id, claim_id, derived_from)
                VALUES (@owner, @agent, @project, @claim, @derivedFrom)
                """,
                connection,
                transaction);
            AddScope(command, claim.Scope);
            command.Parameters.AddWithValue("claim", claim.ClaimId);
            command.Parameters.AddWithValue("derivedFrom", derivedFrom);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task AcquireScopeLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        WorldScope scope,
        CancellationToken cancellationToken)
    {
        // One advisory lock per project serializes remember, supersede and delete.
        // The derived-parent check rejects a child whose parent is missing or
        // deleted, so the lock cannot resurrect a claim under a deleting parent.
        var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            connection,
            transaction);
        command.Parameters.AddWithValue(
            "key",
            $"{scope.OwnerUserId}|{scope.AgentId:N}|{scope.ProjectId}");
        return ExecuteAsync(command, cancellationToken);
    }

    private static async Task ExecuteAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using (command)
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> DerivedParentsAreUsableAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        WorldClaim claim,
        CancellationToken cancellationToken)
    {
        foreach (Guid derivedFrom in claim.DerivedFrom)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT status
                FROM sereinwhile.world_claim
                WHERE owner_user_id = @owner AND agent_id = @agent AND project_id = @project
                  AND claim_id = @claim
                """,
                connection,
                transaction);
            AddScope(command, claim.Scope);
            command.Parameters.AddWithValue("claim", derivedFrom);
            object? status = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (status is not string value || string.Equals(value, nameof(ClaimStatus.Deleted), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static WorldClaim Map(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(3),
            new WorldScope(reader.GetString(0), reader.GetGuid(1), reader.GetString(2)),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            ToOffset(reader.GetDateTime(7)),
            reader.IsDBNull(8) ? null : ToOffset(reader.GetDateTime(8)),
            new WorldSource(
                reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11),
                ToOffset(reader.GetDateTime(12))),
            Enum.Parse<ClaimStatus>(reader.GetString(13)),
            reader.GetFieldValue<Guid[]>(16),
            reader.GetInt64(14),
            ToOffset(reader.GetDateTime(15)));

    private static void AddScope(NpgsqlCommand command, WorldScope scope)
    {
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
        command.Parameters.AddWithValue("project", scope.ProjectId);
    }

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private static WorldResult Error(WorldError error, string detail) =>
        new(error, null, null, detail);

    private static bool ValidateClaim(WorldClaim claim) =>
        claim is not null
        && claim.ClaimId != Guid.Empty
        && ValidateScope(claim.Scope)
        && !string.IsNullOrWhiteSpace(claim.Subject)
        && claim.Subject.Length <= 512
        && !string.IsNullOrWhiteSpace(claim.Predicate)
        && claim.Predicate.Length <= 128
        && !string.IsNullOrWhiteSpace(claim.Value)
        && claim.Value.Length <= 4_096
        && claim.ValidFrom != default
        && (claim.ValidUntil is null || claim.ValidUntil > claim.ValidFrom)
        && claim.Source is not null
        && !string.IsNullOrWhiteSpace(claim.Source.Kind)
        && claim.Source.Kind.Length <= 128
        && !string.IsNullOrWhiteSpace(claim.Source.Reference)
        && claim.Source.Reference.Length <= 512
        && claim.Source.ObservedAt != default
        && claim.DerivedFrom is not null
        && claim.DerivedFrom.Count <= 32
        && claim.DerivedFrom.Distinct().Count() == claim.DerivedFrom.Count
        && claim.DerivedFrom.All(id => id != Guid.Empty && id != claim.ClaimId);

    private static bool ValidateFileEvent(WorldFileEvent fileEvent) =>
        fileEvent is not null
        && fileEvent.EventId != Guid.Empty
        && ValidateScope(fileEvent.Scope)
        && IsSafeRelativePath(fileEvent.RelativePath)
        && !string.IsNullOrWhiteSpace(fileEvent.Kind)
        && fileEvent.Kind.Length <= 128
        && fileEvent.ContentHash is { Length: >= 32 and <= 128 }
        && fileEvent.ContentHash.All(char.IsAsciiHexDigit)
        && fileEvent.ObservedAt != default
        && (fileEvent.ValidUntil is null || fileEvent.ValidUntil > fileEvent.ObservedAt);

    private static bool ValidateScope(WorldScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty
        && !string.IsNullOrWhiteSpace(scope.ProjectId)
        && scope.ProjectId.Length <= 128;

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512)
        {
            return false;
        }

        string replaced = path.Replace('\\', '/');
        if (replaced.StartsWith('/') || replaced.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        return replaced.Split('/').All(segment =>
            segment.Length > 0
            && segment is not ("." or "..")
            && !segment.EndsWith(' ')
            && !segment.EndsWith('.'));
    }
}
