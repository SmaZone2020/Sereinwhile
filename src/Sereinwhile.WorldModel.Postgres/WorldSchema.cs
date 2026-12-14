using System.Text;
using Npgsql;

namespace Sereinwhile.WorldModel.Postgres;

/// <summary>
/// Applies the SW-0020 durable world schema. The SQL is idempotent and
/// forward-only; it creates no EF-managed tables.
/// </summary>
public static class WorldSchema
{
    private const string ResourceName = "Sereinwhile.WorldModel.Postgres.Sql.0001-world.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(WorldSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded world schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
