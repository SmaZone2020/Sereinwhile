using Sereinwhile.WorldModel;
using Sereinwhile.WorldModel.Postgres;

namespace SW0020.PostgresChecks;

internal static class WorldChecks
{
    private const string Owner = "owner-world-pg";
    private static readonly Guid AgentId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000020");
    private static readonly Guid ClaimId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid SecondId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid OtherId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task TemporalAndScopeAsync(string connectionString)
    {
        await using (var store = new PostgresWorldStore(connectionString))
        {
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(ClaimId, "Shanghai", Now.AddHours(-1), Now.AddHours(1)), Now, CancellationToken.None)).Error,
                "A durable claim is stored.");
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(OtherId, "Shanghai", Now.AddHours(2), Now.AddHours(3)), Now, CancellationToken.None)).Error,
                "A non-overlapping future claim is stored.");

            IReadOnlyList<WorldClaim> current = await store.RecallAsync(Scope(), Now, "project.location", "is", CancellationToken.None);
            Check.Equal(1, current.Count, "Only the currently valid claim is recalled.");
            Check.Equal("Shanghai", current[0].Value, "The current value is returned.");
            Check.Equal(0, (await store.RecallAsync(Scope(), Now.AddHours(-2), "project.location", "is", CancellationToken.None)).Count, "Before validFrom the claim is hidden.");
            Check.Equal(0, (await store.RecallAsync(new WorldScope("other-owner", AgentId, "project-1"), Now, null, null, CancellationToken.None)).Count, "Recall is owner-scoped.");
            Check.Equal(0, (await store.RecallAsync(new WorldScope(Owner, Guid.NewGuid(), "project-1"), Now, null, null, CancellationToken.None)).Count, "Recall is Agent-scoped.");
            Check.Equal(0, (await store.RecallAsync(new WorldScope(Owner, AgentId, "project-2"), Now, null, null, CancellationToken.None)).Count, "Recall is project-scoped.");
            Check.Equal(
                "Shanghai",
                (await store.RecallAsync(Scope(), Now.AddMinutes(150), "project.location", "is", CancellationToken.None)).Single().Value,
                "The later claim becomes valid at its start.");
        }

        await using (var restarted = new PostgresWorldStore(connectionString))
        {
            IReadOnlyList<WorldClaim> current = await restarted.RecallAsync(Scope(), Now, "project.location", "is", CancellationToken.None);
            Check.Equal(1, current.Count, "The current claim survives a store restart.");
            Check.Equal("Shanghai", current[0].Value, "The durable value is readable after restart.");
            Check.Equal(ClaimId, current[0].ClaimId, "The claim id is durable.");
            Check.Equal(Now.AddHours(-1), current[0].ValidFrom, "The validity start is durable.");
            Check.Equal("conversation", current[0].Source.Kind, "The provenance survives a restart.");
        }
    }

    public static async Task ConflictAndDuplicateAsync(string connectionString)
    {
        await using var store = new PostgresWorldStore(connectionString);
        Check.Equal(
            WorldError.None,
            (await store.RememberAsync(Claim(ClaimId, "UTC", Now.AddHours(-1), Now.AddHours(1)), Now, CancellationToken.None)).Error,
            "The first durable claim is stored.");

        WorldResult conflict = await store.RememberAsync(
            Claim(SecondId, "PST", Now, Now.AddHours(1)),
            Now,
            CancellationToken.None);
        Check.Equal(WorldError.Conflict, conflict.Error, "An overlapping different value conflicts durably.");
        Check.Equal(ClaimId, conflict.Conflict?.ClaimId, "The conflicting durable claim is reported.");

        WorldResult duplicate = await store.RememberAsync(
            Claim(SecondId, "UTC", Now, Now.AddHours(1)),
            Now,
            CancellationToken.None);
        Check.Equal(WorldError.Duplicate, duplicate.Error, "An overlapping identical value is a duplicate durably.");

        WorldResult sameId = await store.RememberAsync(
            Claim(ClaimId, "UTC", Now.AddDays(1), null),
            Now,
            CancellationToken.None);
        Check.Equal(WorldError.Duplicate, sameId.Error, "A duplicate durable claim id is rejected.");

        Check.Equal(
            WorldError.None,
            (await store.RememberAsync(Claim(SecondId, "PST", Now.AddHours(2), Now.AddHours(3)), Now, CancellationToken.None)).Error,
            "A disjoint durable interval can carry another value.");

        Guid otherProjectId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000029");
        WorldClaim otherProject = Claim(otherProjectId, "PST", Now, Now.AddHours(1))
            with
        { Scope = new WorldScope(Owner, AgentId, "project-2") };
        Check.Equal(
            WorldError.None,
            (await store.RememberAsync(otherProject, Now, CancellationToken.None)).Error,
            "An overlapping value in another project does not conflict durably.");
        Check.Equal(
            1,
            (await store.RecallAsync(new WorldScope(Owner, AgentId, "project-2"), Now, "project.location", "is", CancellationToken.None)).Count,
            "The other durable project claim is isolated.");
    }

    public static async Task FileEventProvenanceAsync(string connectionString)
    {
        await using var store = new PostgresWorldStore(connectionString);
        WorldFileEvent fileEvent = new(
            ClaimId,
            Scope(),
            "notes/today.md",
            "modified",
            new string('a', 64),
            Now.AddMinutes(-30),
            ValidUntil: null);
        WorldResult result = await store.IngestFileEventAsync(fileEvent, Now, CancellationToken.None);
        Check.Equal(WorldError.None, result.Error, "A durable file event produces a claim.");
        Check.Equal("notes/today.md", result.Claim?.Subject, "The file path is the subject.");
        Check.Equal("file.event", result.Claim?.Predicate, "The file-event predicate is fixed.");
        Check.Equal("modified", result.Claim?.Value, "The event kind is the value.");
        Check.Equal("file", result.Claim?.Source.Kind, "The source kind is file.");
        Check.Equal("notes/today.md", result.Claim?.Source.Reference, "The source reference is the path.");
        Check.Equal(new string('a', 64), result.Claim?.Source.ContentHash, "The content hash is preserved.");

        IReadOnlyList<WorldClaim> recalled = await store.RecallAsync(Scope(), Now, "notes/today.md", "file.event", CancellationToken.None);
        Check.Equal(1, recalled.Count, "The durable file claim is recalled by path and predicate.");

        WorldFileEvent duplicate = fileEvent with { EventId = ClaimId };
        Check.Equal(WorldError.Duplicate, (await store.IngestFileEventAsync(duplicate, Now, CancellationToken.None)).Error, "A duplicate file event is rejected durably.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.IngestFileEventAsync(fileEvent with { RelativePath = "../secret.md" }, Now, CancellationToken.None)).Error,
            "A durable path escape is rejected.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.IngestFileEventAsync(fileEvent with { ContentHash = "not-a-hash" }, Now, CancellationToken.None)).Error,
            "An invalid durable content hash is rejected.");
    }

    public static async Task SupersedeAndDeletePropagationAsync(string connectionString)
    {
        await using (var store = new PostgresWorldStore(connectionString))
        {
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(ClaimId, "green", Now.AddHours(-1), null), Now, CancellationToken.None)).Error,
                "The durable root claim is stored.");
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(SecondId, "green-summary", Now.AddHours(-1), null, subject: "derived.summary", derivedFrom: [ClaimId]), Now, CancellationToken.None)).Error,
                "A durable derived claim is stored.");
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(OtherId, "unrelated", Now.AddHours(-1), null, subject: "project.other"), Now, CancellationToken.None)).Error,
                "A durable unrelated claim is stored.");

            WorldResult superseded = await store.SupersedeAsync(ClaimId, Scope(), Now, CancellationToken.None);
            Check.Equal(WorldError.None, superseded.Error, "The durable root can be superseded.");
            Check.Equal(ClaimStatus.Superseded, superseded.Claim?.Status, "The durable root is superseded.");
            Check.Equal(2L, superseded.Claim?.Version, "Superseding increments the durable version.");
            Check.Equal(Now, superseded.Claim?.ValidUntil, "Superseding closes the durable interval.");
            Check.Equal(0, (await store.RecallAsync(Scope(), Now, "project.location", "is", CancellationToken.None)).Count, "A superseded durable claim is not recalled.");

            WorldResult deleted = await store.DeleteAsync(ClaimId, Scope(), Now.AddMinutes(1), CancellationToken.None);
            Check.Equal(WorldError.None, deleted.Error, "The durable root can be deleted.");
            Check.Equal(2, deleted.Affected, "Durable deletion propagates to the derived claim.");
            Check.Equal(ClaimStatus.Deleted, (await store.GetAsync(SecondId, Scope(), CancellationToken.None))?.Status, "The durable derived claim is deleted.");
            Check.Equal(1, (await store.RecallAsync(Scope(), Now, "project.other", "is", CancellationToken.None)).Count, "The unrelated durable claim remains.");

            Check.Equal(
                WorldError.NotFound,
                (await store.SupersedeAsync(OtherId, new WorldScope(Owner, AgentId, "project-2"), Now, CancellationToken.None)).Error,
                "Durable supersede is project-scoped.");
            Check.Equal(
                WorldError.NotFound,
                (await store.DeleteAsync(OtherId, new WorldScope(Owner, AgentId, "project-2"), Now, CancellationToken.None)).Error,
                "Durable delete is project-scoped.");

            Guid futureId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000030");
            Check.Equal(
                WorldError.None,
                (await store.RememberAsync(Claim(futureId, "future", Now.AddHours(2), Now.AddHours(3)), Now, CancellationToken.None)).Error,
                "A future durable claim is stored.");
            Check.Equal(
                WorldError.InvalidRequest,
                (await store.SupersedeAsync(futureId, Scope(), Now, CancellationToken.None)).Error,
                "A durable claim cannot be superseded before it starts.");

            Guid missingParent = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000031");
            Check.Equal(
                WorldError.InvalidRequest,
                (await store.RememberAsync(Claim(missingParent, "orphan", Now, Now.AddHours(1), derivedFrom: [Guid.NewGuid()]), Now, CancellationToken.None)).Error,
                "A durable derived claim needs an existing parent.");
            Check.Equal(
                WorldError.InvalidRequest,
                (await store.RememberAsync(Claim(missingParent, "duplicate links", Now, Now.AddHours(1), derivedFrom: [OtherId, OtherId]), Now, CancellationToken.None)).Error,
                "Duplicate durable derived-from links are rejected.");
        }

        await using (var restarted = new PostgresWorldStore(connectionString))
        {
            Check.Equal(ClaimStatus.Deleted, (await restarted.GetAsync(ClaimId, Scope(), CancellationToken.None))?.Status, "The deletion survives a store restart.");
            Check.Equal(ClaimStatus.Deleted, (await restarted.GetAsync(SecondId, Scope(), CancellationToken.None))?.Status, "The propagated deletion survives a store restart.");
            Check.Equal(ClaimStatus.Active, (await restarted.GetAsync(OtherId, Scope(), CancellationToken.None))?.Status, "The unrelated durable claim remains after restart.");
            Check.Equal(3L, (await restarted.GetAsync(ClaimId, Scope(), CancellationToken.None))?.Version, "The durable deletion version is retained.");
        }
    }

    public static async Task ValidationAsync(string connectionString)
    {
        await using var store = new PostgresWorldStore(connectionString);
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.RememberAsync(Claim(Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000024"), "x", Now.AddHours(-1), null) with { Subject = " " }, Now, CancellationToken.None)).Error,
            "An empty durable subject is invalid.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.RememberAsync(Claim(Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000025"), "x", Now, Now.AddHours(-1)), Now, CancellationToken.None)).Error,
            "A reversed durable interval is invalid.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.RememberAsync(Claim(Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000026"), "x", Now.AddHours(-1), null), default, CancellationToken.None)).Error,
            "A default durable clock is invalid.");
        Check.Equal(
            WorldError.NotFound,
            (await store.SupersedeAsync(ClaimId, Scope(), Now, CancellationToken.None)).Error,
            "An unknown durable claim is not found on supersede.");
        Check.Equal(
            WorldError.NotFound,
            (await store.DeleteAsync(ClaimId, Scope(), Now, CancellationToken.None)).Error,
            "An unknown durable claim is not found on delete.");
        Check.Equal(0, (await store.RecallAsync(Scope(), default, null, null, CancellationToken.None)).Count, "A default durable recall time returns no claims.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.IngestFileEventAsync(new WorldFileEvent(Guid.Empty, Scope(), "a", "x", new string('a', 64), Now, null), Now, CancellationToken.None)).Error,
            "An empty durable event id is invalid.");
        Check.Equal(
            WorldError.InvalidRequest,
            (await store.IngestFileEventAsync(new WorldFileEvent(ClaimId, Scope(), "a", "x", new string('a', 64), default, null), Now, CancellationToken.None)).Error,
            "A default durable observation time is invalid.");
    }

    public static async Task ConcurrentWritersAsync(string connectionString)
    {
        await using var first = new PostgresWorldStore(connectionString);
        await using var second = new PostgresWorldStore(connectionString);
        Guid leftId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000027");
        Guid rightId = Guid.Parse("d4f1f3c0-0d1b-4a6e-9a51-000000000028");

        ValueTask<WorldResult> left = first.RememberAsync(
            Claim(leftId, "left", Now, Now.AddHours(1)),
            Now,
            CancellationToken.None);
        ValueTask<WorldResult> right = second.RememberAsync(
            Claim(rightId, "right", Now, Now.AddHours(1)),
            Now,
            CancellationToken.None);
        WorldResult[] results = await Task.WhenAll(left.AsTask(), right.AsTask());
        Check.Equal(1, results.Count(result => result.Error == WorldError.None), "Exactly one concurrent overlapping claim wins.");
        Check.Equal(1, results.Count(result => result.Error == WorldError.Conflict), "The other concurrent claim conflicts.");

        IReadOnlyList<WorldClaim> recalled = await first.RecallAsync(
            Scope(),
            Now,
            "project.location",
            "is",
            CancellationToken.None);
        Check.Equal(1, recalled.Count, "Only one concurrent overlapping claim is stored.");
    }

    private static WorldScope Scope() => new(Owner, AgentId, "project-1");

    private static WorldClaim Claim(
        Guid id,
        string value,
        DateTimeOffset validFrom,
        DateTimeOffset? validUntil,
        string subject = "project.location",
        IReadOnlyList<Guid>? derivedFrom = null) =>
        new(
            id,
            Scope(),
            subject,
            "is",
            value,
            validFrom,
            validUntil,
            new WorldSource("conversation", "turn-1", new string('b', 64), Now.AddHours(-2)),
            ClaimStatus.Active,
            derivedFrom ?? Array.Empty<Guid>(),
            Version: 1,
            CreatedAt: Now);
}
