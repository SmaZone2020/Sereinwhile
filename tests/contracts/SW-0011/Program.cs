using SW0011.MotivationChecks;

var checks = new (string Name, Action Check)[]
{
    ("Virtual-clock decay, growth, saturation, satisfaction and catch-up cap", MotivationChecks.TimeEvolution),
    ("Deterministic utility scoring, penalties and tie-breaks", MotivationChecks.Scoring),
    ("Rest, threshold and hard-denial filtering", MotivationChecks.Rest),
    ("Bounded parameter, snapshot and assessment validation", MotivationChecks.Validation),
    ("Deterministic repeated evolution and selection", MotivationChecks.Determinism),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0011 motivation checks passed ({checks.Length} groups).");
