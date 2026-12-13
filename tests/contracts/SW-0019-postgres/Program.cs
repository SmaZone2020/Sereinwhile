using Sereinwhile.Tasks.Postgres;
using SW0019.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0019_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0019_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; applying the embedded resource again proves
// the Host path is present and idempotent.
await TaskSchema.ApplyAsync(connectionString);
await TaskSchema.ApplyAsync(connectionString);

await TaskChecks.LifecycleAndRestartAsync(connectionString);
Console.WriteLine("PASS Durable lifecycle and restart");
await TaskChecks.ApprovalAndAuthorizationAsync(connectionString);
Console.WriteLine("PASS Durable approval and authorization");
await TaskChecks.ConcurrentWritersAsync(connectionString);
Console.WriteLine("PASS Concurrent writers are serialized");
await TaskChecks.GuardsAndSchemaAsync(connectionString, schemaWasReapplied: true);
Console.WriteLine("PASS Guards and idempotent schema");
Console.WriteLine("SW-0019 PostgreSQL task checks passed (4 groups).");
return 0;
