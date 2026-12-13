using SW0019.TaskChecks;

var checks = new (string Name, Action Check)[]
{
    ("Bounded checkpoints and task lifecycle", TaskChecks.CheckpointsAndLifecycle),
    ("Explicit tool grants", TaskChecks.ToolGrants),
    ("External approval cards and decisions", TaskChecks.ExternalApprovalFlow),
    ("Revocation, expiration and validation", TaskChecks.RevocationAndValidation),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0019 task checks passed ({checks.Length} groups).");
