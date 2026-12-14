using Sereinwhile.Memory;
using Sereinwhile.Memory.Postgres;
using SW0016.PostgresChecks;

string? connectionString = Environment.GetEnvironmentVariable("SW0016_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("SW0016_CONNECTION_STRING is not set.");
    return 1;
}

// The runner has already applied the file schema; this also proves the embedded
// resource used by the Host is present and idempotent.
await MemorySchema.ApplyAsync(connectionString);

await using var store = new PostgresMemoryStore(connectionString);
await MemoryChecks.RememberRecallAndProvenanceAsync(store);
Console.WriteLine("PASS Remember, recall and provenance");
await MemoryChecks.ConflictDuplicateAndHistoryAsync(store);
Console.WriteLine("PASS Conflict, duplicate and temporal history");
await MemoryChecks.ExclusionAndSupersessionAsync(store);
Console.WriteLine("PASS Exclusion and supersession");
await MemoryChecks.DeletionPropagationAsync(store);
Console.WriteLine("PASS Deletion propagation");
await MemoryChecks.RestartPersistenceAsync(store, connectionString);
Console.WriteLine("PASS Restart persistence");
Console.WriteLine("SW-0016 PostgreSQL memory checks passed (5 groups).");
return 0;
