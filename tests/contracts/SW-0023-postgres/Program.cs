using Sereinwhile.Evolution.Postgres;
using SW0023.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0023_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0023_CONNECTION_STRING is not set.");
    return 1;
}

// The runner applies the file schema; applying the embedded resource again proves
// the Host path is present and idempotent.
await EvolutionSchema.ApplyAsync(connectionString);
await EvolutionSchema.ApplyAsync(connectionString);

await EvolutionChecks.ProposalReviewAndRestartAsync(connectionString);
Console.WriteLine("PASS Durable proposal review and restart");
await EvolutionChecks.ExperimentGatingAndLifecycleAsync(connectionString);
Console.WriteLine("PASS Durable experiment gating and lifecycle");
await EvolutionChecks.ScopeAndValidationAsync(connectionString);
Console.WriteLine("PASS Durable scope and validation");
Console.WriteLine("SW-0023 PostgreSQL evolution checks passed (3 groups).");
return 0;
