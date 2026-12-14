using Npgsql;
using Sereinwhile.Profile.Postgres;
using SW0021.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0021_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0021_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; applying the embedded resource again proves
// the Host path is present and idempotent.
await ProfileSchema.ApplyAsync(connectionString);
await ProfileSchema.ApplyAsync(connectionString);

await ProfileChecks.PersonaAndPermissionGateAsync(connectionString);
Console.WriteLine("PASS Durable persona and permission gate");
await ResetAsync(connectionString);
await ProfileChecks.FactsAreVersionedAndScopedAsync(connectionString);
Console.WriteLine("PASS Durable versioned and scoped facts");
await ResetAsync(connectionString);
await ProfileChecks.PluginReviewAndCapabilityGatesAsync(connectionString);
Console.WriteLine("PASS Durable plugin review and capability gates");
await ResetAsync(connectionString);
await ProfileChecks.PluginLifecycleAndIsolationAsync(connectionString);
Console.WriteLine("PASS Durable plugin lifecycle and isolation");
Console.WriteLine("SW-0021 PostgreSQL profile checks passed (4 groups).");
return 0;

static async Task ResetAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "TRUNCATE sereinwhile.profile_persona, sereinwhile.profile_fact, sereinwhile.profile_plugin",
        connection);
    await command.ExecuteNonQueryAsync();
}
