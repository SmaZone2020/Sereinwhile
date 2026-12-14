using SW0014.RadarChecks;

var checks = new (string Name, Func<Task> Check)[]
{
    ("Opt-in allowed sources and verifiable deterministic discoveries", RadarChecks.VerifiedDiscoveriesAsync),
    ("Content-hash and URL dedupe plus quality thresholds", RadarChecks.DedupeAndQualityAsync),
    ("Discovery/source budgets, deadlines and opt-in stops", RadarChecks.BudgetAndDeadlineAsync),
    ("Source/host policy and evidence validation", RadarChecks.PolicyAndEvidenceAsync),
    ("Cancellation, source failure, empty sources and no-source stops", RadarChecks.CancellationAndFailureAsync),
};

foreach ((string name, Func<Task> check) in checks)
{
    await check().ConfigureAwait(false);
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0014 exploration checks passed ({checks.Length} groups).");
