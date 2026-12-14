using SW0020.WorldChecks;

var checks = new (string Name, Action Check)[]
{
    ("Temporal validity and owner/Agent/project scope", WorldChecks.TemporalAndScope),
    ("Conflict and duplicate detection", WorldChecks.ConflictAndDuplicate),
    ("File-event provenance and path validation", WorldChecks.FileEventProvenance),
    ("Supersession and deletion propagation", WorldChecks.SupersedeAndDeletePropagation),
    ("Bounded validation and not-found behavior", WorldChecks.Validation),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0020 world checks passed ({checks.Length} groups).");
