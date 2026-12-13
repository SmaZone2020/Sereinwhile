using SW0022.MindChecks;

var checks = new (string Name, Action Check)[]
{
    ("Versioned mind state and rollback", MindChecks.StateVersioningAndRollback),
    ("Journal privacy and redaction", MindChecks.JournalPrivacyAndRedaction),
    ("Prompt draft review and activation", MindChecks.PromptReviewAndActivation),
    ("Prompt diff and rollback", MindChecks.PromptDiffAndRollback),
    ("Validation and not-found behavior", MindChecks.Validation),
};

foreach ((string name, Action check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0022 mind checks passed ({checks.Length} groups).");
