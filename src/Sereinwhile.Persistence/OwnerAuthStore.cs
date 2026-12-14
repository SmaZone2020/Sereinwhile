using Npgsql;

namespace Sereinwhile.Persistence;

/// <summary>
/// PostgreSQL adapter for the single-owner credential and hashed session tokens.
/// Every value is parameterized; if a connection fails, the provider exception is
/// allowed to surface without containing a credential or token.
/// </summary>
public sealed class OwnerAuthStore
{
    private readonly string _connectionString;

    public OwnerAuthStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task<bool> HasCredentialAsync(
        string ownerUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM sereinwhile.owner_credential
                WHERE owner_user_id = @owner
            )
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async Task<string?> ReadCredentialHashAsync(
        string ownerUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT credential_hash
            FROM sereinwhile.owner_credential
            WHERE owner_user_id = @owner
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value as string;
    }

    public async Task<bool> TryCreateCredentialAsync(
        string ownerUserId,
        string credentialHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.owner_credential
                (owner_user_id, credential_hash, created_at, updated_at)
            VALUES
                (@owner, @hash, @now, @now)
            ON CONFLICT (owner_user_id) DO NOTHING
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("hash", credentialHash);
        command.Parameters.AddWithValue("now", now);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task CreateSessionAsync(
        string tokenHash,
        string ownerUserId,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.owner_session
                (token_hash, owner_user_id, created_at, expires_at)
            VALUES
                (@hash, @owner, @created, @expires)
            """,
            connection);
        command.Parameters.AddWithValue("hash", tokenHash);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("created", createdAt);
        command.Parameters.AddWithValue("expires", expiresAt);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> IsSessionValidAsync(
        string tokenHash,
        string ownerUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM sereinwhile.owner_session
                WHERE token_hash = @hash
                  AND owner_user_id = @owner
                  AND expires_at > @now
            )
            """,
            connection);
        command.Parameters.AddWithValue("hash", tokenHash);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("now", now);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async Task DeleteSessionAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "DELETE FROM sereinwhile.owner_session WHERE token_hash = @hash",
            connection);
        command.Parameters.AddWithValue("hash", tokenHash);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteExpiredSessionsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "DELETE FROM sereinwhile.owner_session WHERE expires_at <= @now",
            connection);
        command.Parameters.AddWithValue("now", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
