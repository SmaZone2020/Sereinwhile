using Sereinwhile.Exploration.Postgres;
using SW0014.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0014_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0014_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; applying the embedded resource again proves
// the Host path is present and idempotent.
await RadarSchema.ApplyAsync(connectionString);
await RadarSchema.ApplyAsync(connectionString);

await RadarChecks.SaveListAndRestartAsync(connectionString);
Console.WriteLine("PASS Durable save, ordering and restart");
await RadarChecks.DedupeAndReplayAsync(connectionString);
Console.WriteLine("PASS Durable dedupe and replay");
await RadarChecks.ScopeAndValidationAsync(connectionString);
Console.WriteLine("PASS Durable scope and validation");
Console.WriteLine("SW-0014 PostgreSQL Radar checks passed (3 groups).");
return 0;
