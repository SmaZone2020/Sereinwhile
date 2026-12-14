using Sereinwhile.Memory;
using Sereinwhile.Memory.Postgres;

namespace SW0016.PostgresChecks;

internal static class MemoryChecks
{
    private const string Owner = "owner-postgres";
    private static readonly Guid AgentId = Guid.Parse("3a32fe4a-0000-4000-8000-000000000016");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task RememberRecallAndProvenanceAsync(PostgresMemoryStore store)
    {
        MemoryWriteResult write = await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000001"),
                "project.location",
                "is",
                "Shanghai",
                Now.AddHours(-2),
                Now.AddHours(1)),
            Now,
            CancellationToken.None);
        Check.Equal(MemoryError.None, write.Error, "A durable fact is remembered.");
        Check.Equal(MemoryStatus.Active, write.Fact?.Status, "The fact is active.");
        Check.Equal(1L, write.Fact?.Version, "The fact starts at version 1.");
        Check.Equal("source-1", write.Fact?.Source.SourceId, "Provenance is preserved.");

        IReadOnlyList<MemoryFact> recalled = await store.RecallAsync(
            Owner,
            AgentId,
            Now,
            "project.location",
            "is",
            CancellationToken.None);
        Check.Equal(1, recalled.Count, "The fact is recalled.");
        Check.Equal("Shanghai", recalled[0].Value, "The value is durable.");
        Check.Equal(0, (await store.RecallAsync(Owner, AgentId, Now.AddHours(-3), null, null, CancellationToken.None)).Count, "The fact is not visible before ValidFrom.");
        Check.Equal(0, (await store.RecallAsync("other-owner", AgentId, Now, null, null, CancellationToken.None)).Count, "Recall is owner-scoped.");

        MemoryFact? read = await store.ReadAsync(Owner, AgentId, write.Fact!.MemoryId, CancellationToken.None);
        Check.Equal("Shanghai", read?.Value, "The fact is readable by id.");
    }

    public static async Task ConflictDuplicateAndHistoryAsync(PostgresMemoryStore store)
    {
        MemoryCandidate duplicate = Candidate(
            Guid.Parse("3a32fe4a-0000-4000-8000-000000000001"),
            "project.location",
            "is",
            "Shanghai",
            Now.AddHours(-2),
            Now.AddHours(1));
        Check.Equal(MemoryError.Duplicate, (await store.RememberAsync(duplicate, Now, CancellationToken.None)).Error, "A reused memory id is a duplicate.");

        MemoryWriteResult conflict = await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000002"),
                "project.location",
                "is",
                "PST",
                Now,
                Now.AddHours(2)),
            Now,
            CancellationToken.None);
        Check.Equal(MemoryError.Conflict, conflict.Error, "Overlapping different values conflict.");
        Check.Equal("Shanghai", conflict.Conflict?.Value, "The existing conflicting fact is returned.");

        MemoryWriteResult later = await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000003"),
                "project.location",
                "is",
                "PST",
                Now.AddHours(2),
                Now.AddHours(3)),
            Now,
            CancellationToken.None);
        Check.Equal(MemoryError.None, later.Error, "A non-overlapping later fact is stored.");
        IReadOnlyList<MemoryFact> future = await store.RecallAsync(
            Owner,
            AgentId,
            Now.AddMinutes(150),
            "project.location",
            "is",
            CancellationToken.None);
        Check.Equal("PST", future.Single().Value, "The later fact is recalled at its time.");
    }

    public static async Task ExclusionAndSupersessionAsync(PostgresMemoryStore store)
    {
        MemoryFact fact = (await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000004"),
                "project.exclude",
                "is",
                "visible",
                Now.AddHours(-1),
                null),
            Now,
            CancellationToken.None)).Fact!;
        Check.Equal(
            MemoryError.None,
            (await store.ExcludeAsync(Owner, AgentId, fact.MemoryId, Now.AddHours(1), Now, CancellationToken.None)).Error,
            "A fact can be temporarily excluded.");
        Check.Equal(0, (await store.RecallAsync(Owner, AgentId, Now, "project.exclude", "is", CancellationToken.None)).Count, "An excluded fact is hidden.");
        Check.Equal(1, (await store.RecallAsync(Owner, AgentId, Now.AddHours(2), "project.exclude", "is", CancellationToken.None)).Count, "The exclusion expires.");

        Check.Equal(
            MemoryError.None,
            (await store.SupersedeAsync(Owner, AgentId, fact.MemoryId, Now.AddHours(2), CancellationToken.None)).Error,
            "A fact can be superseded.");
        MemoryFact? superseded = await store.ReadAsync(Owner, AgentId, fact.MemoryId, CancellationToken.None);
        Check.Equal(MemoryStatus.Superseded, superseded?.Status, "The superseded status is durable.");
        Check.Equal(0, (await store.RecallAsync(Owner, AgentId, Now.AddHours(3), "project.exclude", "is", CancellationToken.None)).Count, "A superseded fact is not recalled.");
    }

    public static async Task DeletionPropagationAsync(PostgresMemoryStore store)
    {
        MemoryFact root = (await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000005"),
                "source.document",
                "is",
                "doc-1",
                Now.AddHours(-1),
                null),
            Now,
            CancellationToken.None)).Fact!;
        MemoryFact derived = (await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000006"),
                "derived.summary",
                "is",
                "summary",
                Now.AddHours(-1),
                null,
                derivedFrom: [root.MemoryId]),
            Now,
            CancellationToken.None)).Fact!;

        MemoryActionResult deleted = await store.DeleteAsync(Owner, AgentId, root.MemoryId, Now.AddMinutes(1), CancellationToken.None);
        Check.Equal(MemoryError.None, deleted.Error, "The root fact is deleted.");
        Check.Equal(2, deleted.Affected, "Deletion propagates to the derived fact.");
        Check.Equal(MemoryStatus.Deleted, (await store.ReadAsync(Owner, AgentId, derived.MemoryId, CancellationToken.None))?.Status, "The derived fact is deleted.");
        Check.Equal(0, (await store.RecallAsync(Owner, AgentId, Now, "derived.summary", "is", CancellationToken.None)).Count, "Deleted facts are not recalled.");
    }

    public static async Task RestartPersistenceAsync(PostgresMemoryStore store, string connectionString)
    {
        await store.RememberAsync(
            Candidate(
                Guid.Parse("3a32fe4a-0000-4000-8000-000000000007"),
                "restart.check",
                "is",
                "persisted",
                Now.AddHours(-1),
                null),
            Now,
            CancellationToken.None);
        await store.DisposeAsync();

        await using var reopened = new PostgresMemoryStore(connectionString);
        IReadOnlyList<MemoryFact> recalled = await reopened.RecallAsync(Owner, AgentId, Now, "restart.check", "is", CancellationToken.None);
        Check.Equal(1, recalled.Count, "The fact survives a store restart.");
        Check.Equal("persisted", recalled[0].Value, "The persisted value matches.");
    }

    private static MemoryCandidate Candidate(
        Guid id,
        string subject,
        string predicate,
        string value,
        DateTimeOffset validFrom,
        DateTimeOffset? validUntil,
        IReadOnlyList<Guid>? derivedFrom = null) =>
        new(
            id,
            Owner,
            AgentId,
            subject,
            predicate,
            value,
            validFrom,
            validUntil,
            new MemorySource("source-1", "conversation", "turn-1", validFrom, 0.9),
            derivedFrom);
}
