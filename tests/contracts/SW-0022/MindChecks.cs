using Sereinwhile.Mind;

namespace SW0022.MindChecks;

internal static class MindChecks
{
    private const string Owner = "owner-mind";
    private static readonly Guid AgentId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid PromptId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void StateVersioningAndRollback()
    {
        var runtime = new MindRuntime();
        MindScope scope = Scope();
        MindResult created = runtime.CreateState(scope, Values("calm"), Now);
        Check.Equal(MindError.None, created.Error, "A mind state is created.");
        Check.Equal(1L, created.Snapshot?.Version, "The first state version is 1.");

        MindResult updated = runtime.UpdateState(scope, Values("focused"), 1, Now.AddMinutes(1));
        Check.Equal(MindError.None, updated.Error, "An optimistic update succeeds.");
        Check.Equal(2L, updated.Snapshot?.Version, "The update version increments.");
        Check.Equal("focused", runtime.GetState(scope)?.Values["mood"], "The new value is current.");

        MindResult stale = runtime.UpdateState(scope, Values("tired"), 1, Now.AddMinutes(2));
        Check.Equal(MindError.Conflict, stale.Error, "A stale version is rejected.");

        MindResult rollback = runtime.RollbackState(scope, 1, Now.AddMinutes(3));
        Check.Equal(MindError.None, rollback.Error, "A state can be rolled back.");
        Check.Equal(3L, rollback.Snapshot?.Version, "Rollback creates a new version.");
        Check.Equal("calm", rollback.Snapshot?.Values["mood"], "Rollback restores the target values.");

        Check.Equal(0, runtime.ListJournal(new MindScope("other-owner", AgentId)).Count, "Another owner has no journal.");
    }

    public static void JournalPrivacyAndRedaction()
    {
        var runtime = new MindRuntime();
        MindScope scope = Scope();
        Guid entryId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000024");
        MindResult added = runtime.AddJournal(
            scope,
            entryId,
            "token sk-test-123 should not leak",
            ["work"],
            JournalVisibility.Private,
            Now);
        Check.Equal(MindError.None, added.Error, "A private journal entry is stored.");
        Check.Equal(1, runtime.ListJournal(scope).Count, "The owner can list the entry.");
        Check.Equal(0, runtime.ListJournal(new MindScope("other-owner", AgentId)).Count, "Another owner cannot list the entry.");
        Check.Equal(
            "token [redacted] should not leak",
            MindRuntime.RedactJournal(added.Journal!, ["sk-test-123"]),
            "The log-safe view redacts the secret.");

        MindResult duplicate = runtime.AddJournal(scope, entryId, "x", [], JournalVisibility.Private, Now.AddMinutes(1));
        Check.Equal(MindError.Conflict, duplicate.Error, "A duplicate journal id is rejected.");
        Check.Equal(
            MindError.InvalidRequest,
            runtime.AddJournal(scope, Guid.NewGuid(), " ", [], JournalVisibility.Private, Now).Error,
            "Empty journal content is rejected.");
    }

    public static void PromptReviewAndActivation()
    {
        var runtime = new MindRuntime();
        MindScope scope = Scope();
        Check.Equal(MindError.None, runtime.CreatePrompt(scope, PromptId, "greeting", "hello", "owner", Now).Error, "A draft is created.");
        Check.Equal(
            MindError.NotReviewed,
            runtime.ActivatePrompt(scope, "greeting", 1, Now.AddMinutes(1)).Error,
            "An unreviewed prompt cannot be active.");
        Check.Equal(
            MindError.None,
            runtime.ReviewPrompt(scope, "greeting", 1, "owner", Now.AddMinutes(2)).Error,
            "A draft can be reviewed.");
        Check.Equal(
            MindError.None,
            runtime.ActivatePrompt(scope, "greeting", 1, Now.AddMinutes(3)).Error,
            "A reviewed prompt can be activated.");
        Check.Equal(PromptStatus.Active, runtime.ListPrompts(scope, "greeting").First().Status, "The prompt is active.");

        Check.Equal(
            MindError.None,
            runtime.CreatePrompt(scope, Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000025"), "greeting", "hello world", "owner", Now.AddMinutes(4)).Error,
            "A second draft is created.");
        Check.Equal(MindError.None, runtime.ReviewPrompt(scope, "greeting", 2, "owner", Now.AddMinutes(5)).Error, "The second draft is reviewed.");
        Check.Equal(MindError.None, runtime.ActivatePrompt(scope, "greeting", 2, Now.AddMinutes(6)).Error, "The second version is activated.");
        IReadOnlyList<PromptVersion> versions = runtime.ListPrompts(scope, "greeting");
        Check.Equal(PromptStatus.Superseded, versions.Single(prompt => prompt.Version == 1).Status, "The old active version is superseded.");
        Check.Equal(PromptStatus.Active, versions.Single(prompt => prompt.Version == 2).Status, "The new version is active.");
    }

    public static void PromptDiffAndRollback()
    {
        var runtime = new MindRuntime();
        MindScope scope = Scope();
        Check.Equal(MindError.None, runtime.CreatePrompt(scope, PromptId, "greeting", "hello\nworld", "owner", Now).Error, "The first draft is created.");
        Check.Equal(MindError.None, runtime.ReviewPrompt(scope, "greeting", 1, "owner", Now.AddMinutes(1)).Error, "The first draft is reviewed.");
        Check.Equal(MindError.None, runtime.ActivatePrompt(scope, "greeting", 1, Now.AddMinutes(2)).Error, "The first version is active.");

        Check.Equal(MindError.None, runtime.CreatePrompt(scope, Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000026"), "greeting", "hello\nthere", "owner", Now.AddMinutes(3)).Error, "The second draft is created.");
        Check.Equal(MindError.None, runtime.ReviewPrompt(scope, "greeting", 2, "owner", Now.AddMinutes(4)).Error, "The second draft is reviewed.");
        Check.Equal(MindError.None, runtime.ActivatePrompt(scope, "greeting", 2, Now.AddMinutes(5)).Error, "The second version is active.");

        PromptDiff? diff = runtime.Diff(scope, "greeting", 1, 2);
        Check.True(diff is not null, "A diff is returned.");
        Check.True(diff!.Lines.Any(line => line.Kind == "remove" && line.Text == "world"), "The removed line is reported.");
        Check.True(diff.Lines.Any(line => line.Kind == "add" && line.Text == "there"), "The added line is reported.");

        MindResult rollback = runtime.RollbackPrompt(scope, "greeting", 1, "owner", Now.AddMinutes(6));
        Check.Equal(MindError.None, rollback.Error, "A prompt can roll back to a prior version.");
        Check.Equal(3, rollback.Prompt?.Version, "Rollback creates a new version.");
        Check.Equal("hello\nworld", rollback.Prompt?.Content, "Rollback restores the target content.");
        Check.Equal(PromptStatus.Active, rollback.Prompt?.Status, "Rollback activates the restored version.");
    }

    public static void Validation()
    {
        var runtime = new MindRuntime();
        MindScope scope = Scope();
        Check.Equal(MindError.InvalidRequest, runtime.CreateState(scope, new Dictionary<string, string> { [" "] = "x" }, Now).Error, "An empty state key is rejected.");
        Check.Equal(MindError.NotFound, runtime.UpdateState(scope, Values("x"), 1, Now).Error, "An unknown state is not found.");
        Check.Equal(MindError.NotFound, runtime.RollbackState(scope, 1, Now).Error, "An unknown state cannot roll back.");
        Check.Equal(MindError.NotFound, runtime.ReviewPrompt(scope, "missing", 1, "owner", Now).Error, "An unknown prompt is not found.");
        Check.Equal(MindError.NotFound, runtime.RollbackPrompt(scope, "missing", 1, "owner", Now).Error, "An unknown prompt cannot roll back.");
        Check.Equal(null, runtime.Diff(scope, "missing", 1, 2), "An unknown prompt has no diff.");
    }

    private static MindScope Scope() => new(Owner, AgentId);

    private static IReadOnlyDictionary<string, string> Values(string mood) =>
        new Dictionary<string, string> { ["mood"] = mood };
}
