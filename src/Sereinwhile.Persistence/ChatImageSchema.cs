using System.Text;
using Npgsql;

namespace Sereinwhile.Persistence;

/// <summary>
/// Applies the SW-0061 owner/Agent/conversation/message-scoped chat image schema.
/// The SQL is idempotent and forward-only; it does not alter any EF-managed table.
/// </summary>
public static class ChatImageSchema
{
    private const string ResourceName = "Sereinwhile.Persistence.Sql.0004-chat-images.sql";

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(connectionString));
        }

        await using Stream stream = typeof(ChatImageSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded chat image schema resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
