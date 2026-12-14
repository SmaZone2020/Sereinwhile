using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Sereinwhile.Schema;

/// <summary>
/// Applies ordered SQL-managed migrations and records them in
/// <c>sereinwhile.schema_migration</c>. EF Core migrations remain tracked in
/// <c>public.__EFMigrationsHistory</c>. Already-applied rows are verified by name
/// and SQL checksum; unknown, mismatched or out-of-order state fails closed.
/// Existing idempotent scripts are re-applied once on adoption and then recorded.
/// </summary>
public static class SchemaMigrationRunner
{
    private const string LockKey = "sereinwhile.schema_migration";
    private const string TrackingTableSql =
        """
        CREATE SCHEMA IF NOT EXISTS sereinwhile;

        CREATE TABLE IF NOT EXISTS sereinwhile.schema_migration (
            version    integer     NOT NULL,
            name       text        NOT NULL,
            checksum   text        NOT NULL,
            applied_at timestamptz NOT NULL,
            CONSTRAINT schema_migration_pkey PRIMARY KEY (version),
            CONSTRAINT schema_migration_name_uk UNIQUE (name),
            CONSTRAINT schema_migration_name_ck CHECK (char_length(name) > 0),
            CONSTRAINT schema_migration_checksum_ck CHECK (char_length(checksum) = 64)
        );
        """;

    public static async Task<SchemaMigrationResult> ApplyAsync(
        string connectionString,
        IReadOnlyList<SchemaMigrationDefinition> migrations,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        ArgumentNullException.ThrowIfNull(migrations);
        ValidatePlan(migrations);

        var loaded = new List<LoadedMigration>(migrations.Count);
        foreach (SchemaMigrationDefinition migration in migrations)
        {
            string sql = await migration.LoadSqlAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new SchemaMigrationException(
                    $"Schema migration {migration.Version} '{migration.Name}' has no SQL script.");
            }

            loaded.Add(new LoadedMigration(
                migration.Version,
                migration.Name,
                sql,
                ComputeChecksum(sql)));
        }

        // A session advisory lock on a non-pooled connection serializes concurrent
        // starters; disposing the connection releases the lock even if a script
        // commits its own transaction.
        var lockBuilder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
        };
        await using var lockConnection = new NpgsqlConnection(lockBuilder.ConnectionString);
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var lockCommand = new NpgsqlCommand(
            "SELECT pg_advisory_lock(hashtextextended(@key, 0))",
            lockConnection))
        {
            lockCommand.Parameters.AddWithValue("key", LockKey);
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var tracking = new NpgsqlCommand(TrackingTableSql, connection))
        {
            await tracking.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Dictionary<int, AppliedMigration> applied = await ReadAppliedAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        ValidateApplied(loaded, applied);

        int appliedCount = 0;
        var appliedNames = new List<string>();
        int maxAppliedVersion = applied.Count == 0 ? 0 : applied.Keys.Max();
        foreach (LoadedMigration migration in loaded)
        {
            if (applied.ContainsKey(migration.Version))
            {
                continue;
            }

            if (migration.Version < maxAppliedVersion)
            {
                throw new SchemaMigrationException(
                    $"Schema migration {migration.Version} '{migration.Name}' cannot be applied out of order.");
            }

            try
            {
                await using (var execute = new NpgsqlCommand(migration.Sql, connection))
                {
                    await execute.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using var record = new NpgsqlCommand(
                    """
                    INSERT INTO sereinwhile.schema_migration (version, name, checksum, applied_at)
                    VALUES (@version, @name, @checksum, @appliedAt)
                    """,
                    connection);
                record.Parameters.AddWithValue("version", migration.Version);
                record.Parameters.AddWithValue("name", migration.Name);
                record.Parameters.AddWithValue("checksum", migration.Checksum);
                record.Parameters.AddWithValue("appliedAt", DateTimeOffset.UtcNow);
                await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is not SchemaMigrationException)
            {
                throw new SchemaMigrationException(
                    $"Schema migration {migration.Version} '{migration.Name}' failed; no migration record was written.",
                    exception);
            }

            appliedCount++;
            appliedNames.Add(migration.Name);
            maxAppliedVersion = Math.Max(maxAppliedVersion, migration.Version);
        }

        return new SchemaMigrationResult(loaded.Count, appliedCount, appliedNames);
    }

    private static void ValidatePlan(IReadOnlyList<SchemaMigrationDefinition> migrations)
    {
        if (migrations.Count == 0)
        {
            throw new SchemaMigrationException("At least one schema migration is required.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        int previousVersion = 0;
        foreach (SchemaMigrationDefinition migration in migrations)
        {
            if (migration.Version <= previousVersion)
            {
                throw new SchemaMigrationException(
                    "Schema migration versions must be positive and strictly increasing.");
            }

            if (string.IsNullOrWhiteSpace(migration.Name)
                || migration.Name.Length > 128
                || !string.Equals(migration.Name, migration.Name.Trim(), StringComparison.Ordinal)
                || migration.Name.Any(char.IsControl))
            {
                throw new SchemaMigrationException(
                    $"Schema migration {migration.Version} has an invalid name.");
            }

            if (!names.Add(migration.Name))
            {
                throw new SchemaMigrationException(
                    $"Schema migration name '{migration.Name}' is duplicated.");
            }

            previousVersion = migration.Version;
        }
    }

    private static async Task<Dictionary<int, AppliedMigration>> ReadAppliedAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        var applied = new Dictionary<int, AppliedMigration>();
        await using var command = new NpgsqlCommand(
            "SELECT version, name, checksum FROM sereinwhile.schema_migration ORDER BY version",
            connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            applied.Add(reader.GetInt32(0), new AppliedMigration(reader.GetString(1), reader.GetString(2)));
        }

        return applied;
    }

    private static void ValidateApplied(
        IReadOnlyList<LoadedMigration> migrations,
        Dictionary<int, AppliedMigration> applied)
    {
        foreach ((int version, AppliedMigration row) in applied)
        {
            LoadedMigration? configured = migrations.FirstOrDefault(migration => migration.Version == version);
            if (configured is null)
            {
                throw new SchemaMigrationException(
                    $"Applied schema migration {version} '{row.Name}' is unknown to this binary.");
            }

            if (!string.Equals(row.Name, configured.Name, StringComparison.Ordinal))
            {
                throw new SchemaMigrationException(
                    $"Applied schema migration {version} is named '{row.Name}' but this binary expects '{configured.Name}'.");
            }

            if (!string.Equals(row.Checksum, configured.Checksum, StringComparison.Ordinal))
            {
                throw new SchemaMigrationException(
                    $"Applied schema migration {version} '{row.Name}' failed checksum verification.");
            }
        }

        int maxAppliedVersion = applied.Count == 0 ? 0 : applied.Keys.Max();
        foreach (LoadedMigration migration in migrations)
        {
            if (!applied.ContainsKey(migration.Version) && migration.Version < maxAppliedVersion)
            {
                throw new SchemaMigrationException(
                    $"Schema migration {migration.Version} '{migration.Name}' is missing while a later migration is recorded; refusing an out-of-order migration state.");
            }
        }
    }

    private static string ComputeChecksum(string sql)
    {
        string normalized = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private sealed record LoadedMigration(int Version, string Name, string Sql, string Checksum);

    private sealed record AppliedMigration(string Name, string Checksum);
}
