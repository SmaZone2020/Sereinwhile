using SW0009.PolicyChecks;

var checks = new (string Name, Action Check)[]
{
    ("Authorization enforces every grant binding and deny-by-default", AuthorizationChecks.Run),
    ("Authorization tickets, revocation and one-time execution permits", ExecutionChecks.Run),
    ("Budget partition isolation, reserve, settle and release", BudgetChecks.RunReservationAndSettlement),
    ("Idempotency, expiry recovery and boundary arithmetic", BudgetChecks.RunRecoveryAndBoundaries),
    ("Concurrent reserve, settlement and revoke races", ConcurrencyChecks.Run),
    ("Identifier generation atomicity and duplicate identifiers", AtomicityChecks.Run),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0009 policy contract checks passed ({checks.Length} groups).");
