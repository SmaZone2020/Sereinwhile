using System.Text;
using Npgsql;

namespace Sereinwhile.Outbox;

/// <summary>
/// Applies the embedded SW-0008 outbox schema (tenant, outbox, receipt and
/// effect tables). The script is forward-only and idempotent. It is the same SQL
/// used by the SW-0038 runner; it is not an EF Core migration yet.
/// </summary>
public static class OutboxSchema
{
    private const string ResourceName = "Sereinwhile.Outbox.Sql.0001-outbox.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(OutboxSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded outbox schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
