using SW0021.ProfileChecks;

var checks = new (string Name, Action Check)[]
{
    ("Persona replacement without permission escalation", ProfileChecks.PersonaHasNoPermissions),
    ("Versioned, scoped profile facts", ProfileChecks.FactsAreVersionedAndScoped),
    ("Plugin review, protocol and capability gates", ProfileChecks.PluginReviewProtocolAndCapabilityGates),
    ("Plugin lifecycle and capability isolation", ProfileChecks.PluginLifecycleAndIsolation),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0021 profile checks passed ({checks.Length} groups).");
