using Sereinwhile.WorldModel;

namespace SW0020.WorldChecks;

internal static class WorldChecks
{
    private const string Owner = "owner-world";
    private static readonly Guid AgentId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000020");
    private static readonly Guid ClaimId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid SecondId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid OtherId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void TemporalAndScope()
    {
        var store = new WorldStore();
        Check.Equal(WorldError.None, store.Remember(Claim(ClaimId, "Shanghai", Now.AddHours(-1), Now.AddHours(1)), Now).Error, "A claim is stored.");
        Check.Equal(
            WorldError.None,
            store.Remember(Claim(OtherId, "Shanghai", Now.AddHours(2), Now.AddHours(3)), Now).Error,
            "A non-overlapping future claim is stored.");

        IReadOnlyList<WorldClaim> current = store.Recall(Scope(), Now, "project.location", "is");
        Check.Equal(1, current.Count, "Only the currently valid claim is recalled.");
        Check.Equal("Shanghai", current[0].Value, "The current value is returned.");

        Check.Equal(0, store.Recall(Scope(), Now.AddHours(-2), "project.location", "is").Count, "Before validFrom the claim is hidden.");
        Check.Equal(0, store.Recall(new WorldScope("other-owner", AgentId, "project-1"), Now).Count, "Recall is owner-scoped.");
        Check.Equal(0, store.Recall(new WorldScope(Owner, Guid.NewGuid(), "project-1"), Now).Count, "Recall is Agent-scoped.");
        Check.Equal(0, store.Recall(new WorldScope(Owner, AgentId, "project-2"), Now).Count, "Recall is project-scoped.");

        IReadOnlyList<WorldClaim> future = store.Recall(Scope(), Now.AddMinutes(150), "project.location", "is");
        Check.Equal("Shanghai", future.Single().Value, "The later claim becomes valid at its start.");
    }

    public static void ConflictAndDuplicate()
    {
        var store = new WorldStore();
        Check.Equal(WorldError.None, store.Remember(Claim(ClaimId, "UTC", Now.AddHours(-1), Now.AddHours(1)), Now).Error, "The first claim is stored.");

        WorldResult conflict = store.Remember(Claim(SecondId, "PST", Now, Now.AddHours(1)), Now);
        Check.Equal(WorldError.Conflict, conflict.Error, "An overlapping different value conflicts.");
        Check.Equal(ClaimId, conflict.Conflict?.ClaimId, "The conflicting claim is reported.");

        WorldResult duplicate = store.Remember(Claim(SecondId, "UTC", Now, Now.AddHours(1)), Now);
        Check.Equal(WorldError.Duplicate, duplicate.Error, "An overlapping identical value is a duplicate.");

        WorldResult sameId = store.Remember(Claim(ClaimId, "UTC", Now.AddDays(1), null), Now);
        Check.Equal(WorldError.Duplicate, sameId.Error, "A duplicate claim id is rejected.");

        Check.Equal(WorldError.None, store.Remember(Claim(SecondId, "PST", Now.AddHours(2), Now.AddHours(3)), Now).Error, "A disjoint interval can carry another value.");

        Guid otherProjectId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000029");
        WorldClaim otherProject = Claim(otherProjectId, "PST", Now, Now.AddHours(1))
            with
        { Scope = new WorldScope(Owner, AgentId, "project-2") };
        Check.Equal(
            WorldError.None,
            store.Remember(otherProject, Now).Error,
            "An overlapping value in another project does not conflict.");
        Check.Equal(
            1,
            store.Recall(new WorldScope(Owner, AgentId, "project-2"), Now, "project.location", "is").Count,
            "The other project claim is isolated.");
    }

    public static void FileEventProvenance()
    {
        var store = new WorldStore();
        WorldFileEvent fileEvent = new(
            ClaimId,
            Scope(),
            "notes/today.md",
            "modified",
            new string('a', 64),
            Now.AddMinutes(-30),
            ValidUntil: null);
        WorldResult result = store.IngestFileEvent(fileEvent, Now);
        Check.Equal(WorldError.None, result.Error, "A file event produces a claim.");
        Check.Equal("notes/today.md", result.Claim?.Subject, "The file path is the subject.");
        Check.Equal("file.event", result.Claim?.Predicate, "The file-event predicate is fixed.");
        Check.Equal("modified", result.Claim?.Value, "The event kind is the value.");
        Check.Equal("file", result.Claim?.Source.Kind, "The source kind is file.");
        Check.Equal("notes/today.md", result.Claim?.Source.Reference, "The source reference is the path.");
        Check.Equal(new string('a', 64), result.Claim?.Source.ContentHash, "The content hash is preserved.");
        Check.Equal(Now.AddMinutes(-30), result.Claim?.Source.ObservedAt, "The observation time is preserved.");

        IReadOnlyList<WorldClaim> recalled = store.Recall(Scope(), Now, "notes/today.md", "file.event");
        Check.Equal(1, recalled.Count, "The file claim is recalled by path and predicate.");

        WorldFileEvent duplicate = fileEvent with { EventId = ClaimId };
        Check.Equal(WorldError.Duplicate, store.IngestFileEvent(duplicate, Now).Error, "A duplicate file event is rejected.");
        Check.Equal(
            WorldError.InvalidRequest,
            store.IngestFileEvent(fileEvent with { RelativePath = "../secret.md" }, Now).Error,
            "A path escape is rejected.");
        Check.Equal(
            WorldError.InvalidRequest,
            store.IngestFileEvent(fileEvent with { ContentHash = "not-a-hash" }, Now).Error,
            "An invalid content hash is rejected.");
    }

    public static void SupersedeAndDeletePropagation()
    {
        var store = new WorldStore();
        Check.Equal(WorldError.None, store.Remember(Claim(ClaimId, "green", Now.AddHours(-1), null), Now).Error, "The root claim is stored.");
        Check.Equal(WorldError.None, store.Remember(Claim(SecondId, "green-summary", Now.AddHours(-1), null, subject: "derived.summary", derivedFrom: [ClaimId]), Now).Error, "A derived claim is stored.");
        Check.Equal(WorldError.None, store.Remember(Claim(OtherId, "unrelated", Now.AddHours(-1), null, subject: "project.other"), Now).Error, "An unrelated claim is stored.");

        WorldResult superseded = store.Supersede(ClaimId, Scope(), Now);
        Check.Equal(WorldError.None, superseded.Error, "The root can be superseded.");
        Check.Equal(ClaimStatus.Superseded, superseded.Claim?.Status, "The root is superseded.");
        Check.Equal(2L, superseded.Claim?.Version, "Superseding increments the version.");
        Check.Equal(0, store.Recall(Scope(), Now, "project.status", "is").Count, "A superseded claim is not recalled.");

        WorldResult deleted = store.Delete(ClaimId, Scope(), Now.AddMinutes(1));
        Check.Equal(WorldError.None, deleted.Error, "The root can be deleted.");
        Check.Equal(2, deleted.Affected, "Deletion propagates to the derived claim.");
        Check.Equal(ClaimStatus.Deleted, store.Get(SecondId, Scope())?.Status, "The derived claim is deleted.");
        Check.Equal(1, store.Recall(Scope(), Now, "project.other", "is").Count, "The unrelated claim remains.");

        Check.Equal(
            WorldError.NotFound,
            store.Supersede(OtherId, new WorldScope(Owner, AgentId, "project-2"), Now).Error,
            "Supersede is project-scoped.");
        Check.Equal(
            WorldError.NotFound,
            store.Delete(OtherId, new WorldScope(Owner, AgentId, "project-2"), Now).Error,
            "Delete is project-scoped.");

        Guid futureId = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000030");
        Check.Equal(
            WorldError.None,
            store.Remember(Claim(futureId, "future", Now.AddHours(2), Now.AddHours(3)), Now).Error,
            "A future claim is stored.");
        Check.Equal(
            WorldError.InvalidRequest,
            store.Supersede(futureId, Scope(), Now).Error,
            "A claim cannot be superseded before it starts.");

        Guid missingParent = Guid.Parse("b2f1f3c0-0d1b-4a6e-9a51-000000000031");
        Check.Equal(
            WorldError.InvalidRequest,
            store.Remember(Claim(missingParent, "orphan", Now, Now.AddHours(1), derivedFrom: [Guid.NewGuid()]), Now).Error,
            "A derived claim needs an existing parent.");
        Check.Equal(
            WorldError.InvalidRequest,
            store.Remember(Claim(missingParent, "duplicate links", Now, Now.AddHours(1), derivedFrom: [OtherId, OtherId]), Now).Error,
            "Duplicate derived-from links are rejected.");
    }

    public static void Validation()
    {
        var store = new WorldStore();
        Check.Equal(WorldError.InvalidRequest, store.Remember(Claim(ClaimId, "x", Now.AddHours(-1), null) with { Subject = " " }, Now).Error, "An empty subject is invalid.");
        Check.Equal(WorldError.InvalidRequest, store.Remember(Claim(ClaimId, "x", Now, Now.AddHours(-1)), Now).Error, "A reversed interval is invalid.");
        Check.Equal(WorldError.InvalidRequest, store.Remember(Claim(ClaimId, "x", Now.AddHours(-1), null), default).Error, "A default clock is invalid.");
        Check.Equal(WorldError.NotFound, store.Supersede(ClaimId, Scope(), Now).Error, "An unknown claim is not found.");
        Check.Equal(WorldError.NotFound, store.Delete(ClaimId, Scope(), Now).Error, "An unknown claim is not found on delete.");
        Check.Equal(0, store.Recall(Scope(), default).Count, "A default recall time returns no claims.");
        Check.Equal(WorldError.InvalidRequest, store.IngestFileEvent(new WorldFileEvent(Guid.Empty, Scope(), "a", "x", new string('a', 64), Now, null), Now).Error, "An empty event id is invalid.");
        Check.Equal(WorldError.InvalidRequest, store.IngestFileEvent(new WorldFileEvent(ClaimId, Scope(), "a", "x", new string('a', 64), default, null), Now).Error, "A default observation time is invalid.");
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
