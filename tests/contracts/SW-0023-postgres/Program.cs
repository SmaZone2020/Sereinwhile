using Sereinwhile.Evolution.Postgres;
using SW0023.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0023_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0023_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; this also proves the embedded schema
// resource is present and idempotent. The Host does not apply this schema yet.
await EvolutionSchema.ApplyAsync(connectionString);
await EvolutionSchema.ApplyAsync(connectionString);

await EvolutionChecks.ProposalReviewAndRestartAsync(connectionString);
Console.WriteLine("PASS Durable proposal review and restart");
await EvolutionChecks.ExperimentGatingAndLifecycleAsync(connectionString);
Console.WriteLine("PASS Durable experiment gating and lifecycle");
await EvolutionChecks.ScopeAndValidationAsync(connectionString);
Console.WriteLine("PASS Durable scope and validation");
await EvolutionChecks.ConcurrencyAsync(connectionString);
Console.WriteLine("PASS Proposal lock serializes experiment start");
Console.WriteLine("SW-0023 PostgreSQL evolution checks passed (4 groups).");
return 0;
