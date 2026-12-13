using System.Text;
using Npgsql;

namespace Sereinwhile.Scheduler;

/// <summary>
/// Applies the SW-0012 scheduler schema. The SQL is idempotent and forward-only.
/// It is separate from the EF model; the Host/Admin apply it only when a durable
/// scheduler consumer is enabled.
/// </summary>
public static class SchedulerSchema
{
    private const string ResourceName = "Sereinwhile.Scheduler.Sql.0001-scheduler.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(SchedulerSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded scheduler schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
