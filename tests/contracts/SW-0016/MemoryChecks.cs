using Sereinwhile.Memory;

namespace SW0016.MemoryChecks;

internal static class MemoryChecks
{
    private const string Owner = "owner-memory";
    private static readonly Guid AgentId = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000015");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task RememberAndRecallAsync()
    {
        var store = new InMemoryMemoryStore();
        MemoryCandidate candidate = Candidate(
            "memory-1",
            "user.location",
            "lives_in",
            "Shanghai",
            Now.AddHours(-1),
            validUntil: null);
        MemoryWriteResult write = await store.RememberAsync(candidate, Now, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, write.Error, "A valid fact is remembered.");
        Check.Equal(MemoryStatus.Active, write.Fact?.Status, "The fact is active.");
        Check.Equal(1L, write.Fact?.Version, "The first fact version is 1.");
        Check.Equal("source-1", write.Fact?.Source.SourceId, "The source is preserved.");

        IReadOnlyList<MemoryFact> recalled = await store.RecallAsync(
                Owner,
                AgentId,
                Now,
                subject: "user.location",
                predicate: "lives_in",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1, recalled.Count, "The fact is visible at the current time.");
        Check.Equal("Shanghai", recalled[0].Value, "The value round-trips.");

        IReadOnlyList<MemoryFact> earlier = await store.RecallAsync(
                Owner,
                AgentId,
                Now.AddHours(-2),
                subject: null,
                predicate: null,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, earlier.Count, "A fact is not visible before ValidFrom.");

        IReadOnlyList<MemoryFact> isolated = await store.RecallAsync(
                "other-owner",
                AgentId,
                Now,
                subject: null,
                predicate: null,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, isolated.Count, "Memory recall is owner-isolated.");

        MemoryFact? read = await store.ReadAsync(Owner, AgentId, write.Fact!.MemoryId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal("Shanghai", read?.Value, "A fact is readable by id.");
    }

    public static async Task ConflictAndSupersedeAsync()
    {
        var store = new InMemoryMemoryStore();
        MemoryWriteResult first = await store.RememberAsync(
                Candidate("memory-a", "user.timezone", "is", "UTC", Now.AddHours(-1), Now.AddHours(1)),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, first.Error, "The first value is stored.");

        MemoryWriteResult conflict = await store.RememberAsync(
                Candidate("memory-b", "user.timezone", "is", "PST", Now, Now.AddHours(2)),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.Conflict, conflict.Error, "Overlapping different values conflict.");
        Check.Equal<Guid?>(
            Guid.Parse("10000000-0000-4000-8000-000000000002"),
            conflict.Conflict?.MemoryId,
            "The conflicting fact is returned.");

        MemoryWriteResult later = await store.RememberAsync(
                Candidate("memory-c", "user.timezone", "is", "PST", Now.AddHours(1), Now.AddHours(3)),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, later.Error, "A non-overlapping later value is stored.");

        IReadOnlyList<MemoryFact> atNow = await store.RecallAsync(
                Owner,
                AgentId,
                Now,
                "user.timezone",
                "is",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal("UTC", atNow.Single().Value, "The current value is recalled.");

        MemoryActionResult superseded = await store.SupersedeAsync(
                Owner,
                AgentId,
                first.Fact!.MemoryId,
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, superseded.Error, "A fact can be superseded.");
        MemoryFact? oldFact = await store.ReadAsync(Owner, AgentId, first.Fact.MemoryId, CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryStatus.Superseded, oldFact?.Status, "The superseded fact keeps its history.");

        MemoryWriteResult duplicate = await store.RememberAsync(
                Candidate("memory-a", "user.timezone", "is", "UTC", Now.AddHours(-1), Now.AddHours(1)),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.Duplicate, duplicate.Error, "A duplicate memory id is rejected.");
    }

    public static async Task ExclusionAndDeletionAsync()
    {
        var store = new InMemoryMemoryStore();
        MemoryWriteResult write = await store.RememberAsync(
                Candidate("memory-exclude", "project.status", "is", "green", Now.AddHours(-1), null),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        MemoryActionResult excluded = await store.ExcludeAsync(
                Owner,
                AgentId,
                write.Fact!.MemoryId,
                Now.AddHours(1),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, excluded.Error, "A temporary exclusion is accepted.");
        Check.Equal(1, excluded.Affected, "One fact is affected.");

        IReadOnlyList<MemoryFact> hidden = await store.RecallAsync(
                Owner,
                AgentId,
                Now,
                "project.status",
                "is",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, hidden.Count, "An excluded fact is hidden.");
        IReadOnlyList<MemoryFact> after = await store.RecallAsync(
                Owner,
                AgentId,
                Now.AddHours(2),
                "project.status",
                "is",
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1, after.Count, "The exclusion expires.");

        MemoryActionResult deleted = await store.DeleteAsync(
                Owner,
                AgentId,
                write.Fact.MemoryId,
                Now.AddHours(2),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, deleted.Error, "The fact is deleted.");
        Check.Equal(1, deleted.Affected, "One fact is deleted.");
        IReadOnlyList<MemoryFact> none = await store.RecallAsync(
                Owner,
                AgentId,
                Now.AddHours(2),
                null,
                null,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, none.Count, "A deleted fact is not recalled.");
        MemoryActionResult missing = await store.ExcludeAsync(
                Owner,
                AgentId,
                write.Fact.MemoryId,
                Now.AddHours(3),
                Now.AddHours(2),
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.NotFound, missing.Error, "A deleted fact cannot be temporarily excluded.");
    }

    public static async Task DeletionPropagationAsync()
    {
        var store = new InMemoryMemoryStore();
        MemoryWriteResult root = await store.RememberAsync(
                Candidate("memory-root", "source.document", "id", "doc-1", Now.AddHours(-2), null),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        MemoryWriteResult derived = await store.RememberAsync(
                Candidate(
                    "memory-derived",
                    "derived.summary",
                    "mentions",
                    "doc-1 summary",
                    Now.AddHours(-1),
                    null,
                    derivedFrom: [root.Fact!.MemoryId]),
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, derived.Error, "A derived fact is stored.");

        MemoryActionResult deleted = await store.DeleteAsync(
                Owner,
                AgentId,
                root.Fact.MemoryId,
                Now,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryError.None, deleted.Error, "The root deletion succeeds.");
        Check.Equal(2, deleted.Affected, "Deletion propagates to the derived fact.");
        MemoryFact? derivedAfter = await store.ReadAsync(
                Owner,
                AgentId,
                derived.Fact!.MemoryId,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(MemoryStatus.Deleted, derivedAfter?.Status, "The derived fact is deleted.");
        IReadOnlyList<MemoryFact> recall = await store.RecallAsync(
                Owner,
                AgentId,
                Now,
                null,
                null,
                CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, recall.Count, "Deleted facts are not recalled.");
    }

    public static async Task ValidationAsync()
    {
        var store = new InMemoryMemoryStore();
        Check.Equal(
            MemoryError.InvalidRequest,
            (await store.RememberAsync(
                Candidate("invalid-time", "a", "b", "c", Now, Now.AddHours(-1)),
                Now,
                CancellationToken.None).ConfigureAwait(false)).Error,
            "A reversed validity interval is rejected.");
        Check.Equal(
            MemoryError.InvalidRequest,
            (await store.RememberAsync(
                Candidate("invalid-confidence", "a", "b", "c", Now, null, confidence: 2),
                Now,
                CancellationToken.None).ConfigureAwait(false)).Error,
            "An out-of-range confidence is rejected.");
        Check.Equal(
            MemoryError.InvalidRequest,
            (await store.RememberAsync(
                Candidate("invalid-subject", string.Empty, "b", "c", Now, null),
                Now,
                CancellationToken.None).ConfigureAwait(false)).Error,
            "A missing subject is rejected.");
        Check.Equal(
            MemoryError.NotFound,
            (await store.SupersedeAsync(Owner, AgentId, Guid.NewGuid(), Now, CancellationToken.None).ConfigureAwait(false)).Error,
            "An unknown fact cannot be superseded.");
    }

    private static MemoryCandidate Candidate(
        string id,
        string subject,
        string predicate,
        string value,
        DateTimeOffset validFrom,
        DateTimeOffset? validUntil,
        double confidence = 0.9,
        IReadOnlyList<Guid>? derivedFrom = null) =>
        new(
            Guid.Parse(id switch
            {
                "memory-1" => "10000000-0000-4000-8000-000000000001",
                "memory-a" => "10000000-0000-4000-8000-000000000002",
                "memory-b" => "10000000-0000-4000-8000-000000000003",
                "memory-c" => "10000000-0000-4000-8000-000000000004",
                "memory-exclude" => "10000000-0000-4000-8000-000000000005",
                "memory-root" => "10000000-0000-4000-8000-000000000006",
                "memory-derived" => "10000000-0000-4000-8000-000000000007",
                "invalid-time" => "10000000-0000-4000-8000-000000000008",
                "invalid-confidence" => "10000000-0000-4000-8000-000000000009",
                "invalid-subject" => "10000000-0000-4000-8000-00000000000a",
                "dream-a" => "10000000-0000-4000-8000-00000000000b",
                "dream-b" => "10000000-0000-4000-8000-00000000000c",
                "dream-c" => "10000000-0000-4000-8000-00000000000d",
                _ => throw new ArgumentException($"Unknown candidate '{id}'."),
            }),
            Owner,
            AgentId,
            subject,
            predicate,
            value,
            validFrom,
            validUntil,
            new MemorySource("source-1", "conversation", "turn-1", Now.AddHours(-2), confidence),
            derivedFrom);

    public static async Task DreamingConsolidationAsync()
    {
        var store = new InMemoryMemoryStore();
        MemoryWriteResult first = await store.RememberAsync(
            Candidate("dream-a", "user.timezone", "is", "UTC", Now.AddHours(-2), Now.AddHours(-1)),
            Now,
            CancellationToken.None).ConfigureAwait(false);
        MemoryWriteResult second = await store.RememberAsync(
            Candidate("dream-b", "user.timezone", "is", "PST", Now.AddHours(-1), null),
            Now,
            CancellationToken.None).ConfigureAwait(false);
        Check.Equal(MemoryError.None, first.Error, "The first source fact is stored.");
        Check.Equal(MemoryError.None, second.Error, "The second source fact is stored.");

        var dreaming = new DreamingEngine();
        DreamingRun run = await dreaming.ConsolidateAsync(store, Owner, AgentId, Now, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        Check.Equal(1, run.Created, "One summary is created.");
        MemoryFact summary = run.CreatedFacts.Single();
        Check.Equal("is.summary", summary.Predicate, "The summary predicate is derived.");
        Check.Equal(2, summary.DerivedFrom.Count, "Both source facts are linked.");

        DreamingRun repeat = await dreaming.ConsolidateAsync(store, Owner, AgentId, Now, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        Check.Equal(0, repeat.Created, "A repeat pass is idempotent.");
        Check.True(repeat.Skipped > 0, "The existing summary is skipped.");

        MemoryActionResult deleted = await store.DeleteAsync(Owner, AgentId, first.Fact!.MemoryId, Now.AddMinutes(1), CancellationToken.None).ConfigureAwait(false);
        Check.Equal(MemoryError.None, deleted.Error, "A source fact can be deleted.");
        Check.Equal(
            MemoryStatus.Deleted,
            (await store.ReadAsync(Owner, AgentId, summary.MemoryId, CancellationToken.None).ConfigureAwait(false))?.Status,
            "Deleting a source propagates to the dreaming summary.");

        var excludedStore = new InMemoryMemoryStore();
        MemoryWriteResult excluded = await excludedStore.RememberAsync(
            Candidate("dream-c", "user.excluded", "is", "one", Now.AddHours(-2), null),
            Now,
            CancellationToken.None).ConfigureAwait(false);
        Check.Equal(MemoryError.None, excluded.Error, "The excluded source is stored.");
        Check.Equal(
            MemoryError.None,
            (await excludedStore.ExcludeAsync(Owner, AgentId, excluded.Fact!.MemoryId, Now.AddHours(1), Now, CancellationToken.None).ConfigureAwait(false)).Error,
            "The source is temporarily excluded.");
        DreamingRun excludedRun = await new DreamingEngine().ConsolidateAsync(excludedStore, Owner, AgentId, Now, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        Check.Equal(0, excludedRun.Created, "An excluded fact is not consolidated.");
    }}
