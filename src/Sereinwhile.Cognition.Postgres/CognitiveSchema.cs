using System.Text;
using Npgsql;

namespace Sereinwhile.Cognition.Postgres;

/// <summary>
/// Applies the SW-0045 durable cognitive schema. The SQL is idempotent and
/// forward-only; it creates no EF-managed tables.
/// </summary>
public static class CognitiveSchema
{
    private const string ResourceName = "Sereinwhile.Cognition.Postgres.Sql.0001-cognition.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(CognitiveSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded cognitive schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
