using System.Text;
using Npgsql;

namespace Sereinwhile.Memory.Postgres;

/// <summary>
/// Applies the SW-0016 memory schema. The SQL is idempotent and forward-only;
/// the Host may call it at startup, and the disposable-cluster runner also uses
/// the same resource. It does not create or alter any EF-managed table.
/// </summary>
public static class MemorySchema
{
    private const string ResourceName = "Sereinwhile.Memory.Postgres.Sql.0001-memory.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(MemorySchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded memory schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
