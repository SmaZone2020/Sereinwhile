using Npgsql;
using Sereinwhile.WorldModel.Postgres;
using SW0020.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0020_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0020_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; applying the embedded resource again proves
// the Host path is present and idempotent.
await WorldSchema.ApplyAsync(connectionString);
await WorldSchema.ApplyAsync(connectionString);

await WorldChecks.TemporalAndScopeAsync(connectionString);
Console.WriteLine("PASS Durable temporal validity and scope");
await ResetAsync(connectionString);
await WorldChecks.ConflictAndDuplicateAsync(connectionString);
Console.WriteLine("PASS Durable conflict and duplicate detection");
await ResetAsync(connectionString);
await WorldChecks.FileEventProvenanceAsync(connectionString);
Console.WriteLine("PASS Durable file provenance");
await ResetAsync(connectionString);
await WorldChecks.SupersedeAndDeletePropagationAsync(connectionString);
Console.WriteLine("PASS Durable supersession and deletion propagation");
await ResetAsync(connectionString);
await WorldChecks.ValidationAsync(connectionString);
Console.WriteLine("PASS Durable validation");
await ResetAsync(connectionString);
await WorldChecks.ConcurrentWritersAsync(connectionString);
Console.WriteLine("PASS Concurrent world writers are serialized");
Console.WriteLine("SW-0020 PostgreSQL world checks passed (6 groups).");
return 0;

static async Task ResetAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand("TRUNCATE sereinwhile.world_claim CASCADE", connection);
    await command.ExecuteNonQueryAsync();
}
