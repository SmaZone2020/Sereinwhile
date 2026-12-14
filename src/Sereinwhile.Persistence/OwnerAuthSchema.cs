using System.Text;
using Npgsql;

namespace Sereinwhile.Persistence;

/// <summary>
/// Applies the SW-0055 owner credential and session schema. The SQL is
/// idempotent and forward-only; it does not alter any EF-managed table.
/// </summary>
public static class OwnerAuthSchema
{
    private const string ResourceName = "Sereinwhile.Persistence.Sql.0002-owner-auth.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(OwnerAuthSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded owner auth schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
