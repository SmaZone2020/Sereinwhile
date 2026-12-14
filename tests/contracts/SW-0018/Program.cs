using SW0018.WorkspaceChecks;

var checks = new (string Name, Action Check)[]
{
    ("Scoped grant, operations and owner/Agent isolation", WorkspaceChecks.ScopedGrantAndOperations),
    ("Directory escape and prefix containment", WorkspaceChecks.DirectoryEscapeIsDenied),
    ("Lock, offline and expiry", WorkspaceChecks.LockOfflineAndExpiry),
    ("Revocation and invalid requests", WorkspaceChecks.RevocationAndInvalidRequests),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0018 workspace checks passed ({checks.Length} groups).");
