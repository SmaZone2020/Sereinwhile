using SW0010.CognitiveChecks;

var checks = new (string Name, Func<Task> Check)[]
{
    ("Synthetic event wakes, proposes and commits; replay is idempotent", CognitiveChecks.WakeAndCommitAsync),
    ("Quiet heartbeat, Rest and no-activity cycle", CognitiveChecks.SleepRestAndNoActivityAsync),
    ("Stale version conflicts and reread recovery", CognitiveChecks.VersionConflictAndRereadAsync),
    ("Four worker boundaries and proposal validation", CognitiveChecks.WorkerBoundariesAsync),
    ("Execution grant boundary and latest-commit check", CognitiveChecks.ExecutionBoundaryAsync),
    (
        "Invalid event identifiers fail closed",
        () =>
        {
            CognitiveChecks.EventValidation();
            return Task.CompletedTask;
        }),
};

foreach ((string name, Func<Task> check) in checks)
{
    await check().ConfigureAwait(false);
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0010 cognitive kernel checks passed ({checks.Length} groups).");
