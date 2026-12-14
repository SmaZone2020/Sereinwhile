using SW0016.MemoryChecks;

var checks = new (string Name, Func<Task> Check)[]
{
    ("Remember and recall with source, validity and owner isolation", MemoryChecks.RememberAndRecallAsync),
    ("Conflict detection, non-overlapping history and supersession", MemoryChecks.ConflictAndSupersedeAsync),
    ("Temporary exclusion, expiry and permanent deletion", MemoryChecks.ExclusionAndDeletionAsync),
    ("Deletion propagation to derived facts", MemoryChecks.DeletionPropagationAsync),
    ("Bounded validation and not-found behavior", MemoryChecks.ValidationAsync),
    ("Dreaming consolidation, idempotency and deletion propagation", MemoryChecks.DreamingConsolidationAsync),
    ("Lexical retrieval ranking, metadata filters and budgets", MemoryChecks.RetrievalRankingAsync),
    ("Dreaming worker lease, checkpoint and task filtering", MemoryChecks.DreamingWorkerAsync),
};

foreach ((string name, Func<Task> check) in checks)
{
    await check().ConfigureAwait(false);
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0016 memory checks passed ({checks.Length} groups).");
