using SW0023.EvolutionChecks;

var checks = new (string Name, Action Check)[]
{
    ("Draft review and rejection lifecycle", EvolutionChecks.ProposalReviewLifecycle),
    ("Experiment requires approval and never auto-applies", EvolutionChecks.ExperimentRequiresApprovalAndDoesNotApply),
    ("Revocation and experiment abort", EvolutionChecks.RevocationAndAbort),
    ("Validation and scope isolation", EvolutionChecks.ValidationAndScope),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0023 evolution checks passed ({checks.Length} groups).");
