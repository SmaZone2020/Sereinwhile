using Sereinwhile.Exploration;

namespace SW0014.RadarChecks;

internal static class RadarChecks
{
    private const string Owner = "owner-radar";
    private static readonly Guid AgentId = Guid.Parse("7c1f3c0e-0d1b-4a6e-9a51-000000000014");
    private static readonly Guid TopicId = Guid.Parse("7c1f3c0e-0d1b-4a6e-9a51-000000000015");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task VerifiedDiscoveriesAsync()
    {
        string hash = RadarEvidence.HashContent("alpha");
        ResearchTopic topic = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1));
        RadarPolicy policy = Policy("src-a");
        var source = new FakeSource("src-a", "public-web", Candidate("https://research.example.com/a", hash));
        var engine = new RadarEngine(policy);

        ExplorationRun run = await engine.ExploreAsync(topic, [source], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.Completed, run.StopReason, "An opted-in run completes.");
        Check.Equal(1, run.Discoveries.Count, "One verifiable discovery is recorded.");
        Discovery discovery = run.Discoveries[0];
        Check.Equal(Owner, discovery.OwnerUserId, "The discovery is owner-scoped.");
        Check.Equal(AgentId, discovery.AgentId, "The discovery is Agent-scoped.");
        Check.Equal(topic.TopicId, discovery.TopicId, "The discovery carries its topic.");
        Check.Equal("https://research.example.com/a", discovery.Url, "The source URL is preserved.");
        Check.Equal(hash, discovery.ContentHash, "The content hash is preserved.");
        Check.Equal(Now, discovery.ObservedAt, "The observation time uses the injected clock.");
        Check.Equal(0.9, discovery.Confidence, "Confidence is preserved.");
        Check.Equal("public-web", discovery.SourceClass, "The source class is preserved.");
        Check.Equal(RadarEvidence.HashContent("alpha"), RadarEvidence.HashContent("alpha"), "Hashing is deterministic.");

        ExplorationRun repeat = await engine.ExploreAsync(topic, [source], run.Discoveries, Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, repeat.StopReason, "Known evidence is not rediscovered.");
        Check.Equal(0, repeat.Discoveries.Count, "A repeat run adds nothing.");

        ExplorationRun deterministic = await engine.ExploreAsync(topic, [source], [], Now, CancellationToken.None);
        Check.Equal(discovery.DiscoveryId, deterministic.Discoveries[0].DiscoveryId, "Discovery ids are deterministic.");
    }

    public static async Task DedupeAndQualityAsync()
    {
        string hash = RadarEvidence.HashContent("beta");
        ResearchTopic topic = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1));
        var engine = new RadarEngine(Policy("src-a"));
        var source = new FakeSource("src-a", "public-web", Candidate("https://research.example.com/beta", hash));

        var known = new Discovery(
            Guid.Parse("7c1f3c0e-0d1b-4a6e-9a51-000000000099"),
            TopicId,
            Owner,
            AgentId,
            "https://research.example.com/old",
            "old",
            hash,
            Now.AddHours(-2),
            Now.AddHours(-1),
            0.8,
            "public-web");
        ExplorationRun duplicate = await engine.ExploreAsync(topic, [source], [known], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, duplicate.StopReason, "A known content hash is skipped.");

        var sameUrl = known with
        {
            Url = "https://research.example.com/beta",
            ContentHash = RadarEvidence.HashContent("other"),
        };
        ExplorationRun urlDuplicate = await engine.ExploreAsync(topic, [source], [sameUrl], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, urlDuplicate.StopReason, "A known URL is skipped.");

        ResearchTopic strict = topic with { Budget = topic.Budget with { MinConfidence = 0.95 } };
        ExplorationRun weak = await engine.ExploreAsync(strict, [source], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, weak.StopReason, "Evidence below the minimum confidence is not a discovery.");
        Check.Equal(0, weak.Discoveries.Count, "Weak evidence is not stored.");
    }

    public static async Task BudgetAndDeadlineAsync()
    {
        var engine = new RadarEngine(Policy("src-a", "src-b"));
        var first = new FakeSource("src-a", "public-web", Candidate("https://research.example.com/one", RadarEvidence.HashContent("one")));
        var second = new FakeSource("src-b", "public-web", Candidate("https://research.example.com/two", RadarEvidence.HashContent("two")));

        ResearchTopic oneItem = Topic(maxDiscoveries: 1, deadline: Now.AddHours(1)) with
        {
            Budget = new ExplorationBudget(2, 1, Now.AddHours(1)),
        };
        ExplorationRun itemBudget = await engine.ExploreAsync(oneItem, [first, second], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.BudgetExhausted, itemBudget.StopReason, "The discovery budget stops the run.");
        Check.Equal(1, itemBudget.Discoveries.Count, "The discovery cap is respected.");

        ResearchTopic oneSource = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1)) with
        {
            Budget = new ExplorationBudget(1, 5, Now.AddHours(1)),
        };
        ExplorationRun sourceBudget = await engine.ExploreAsync(oneSource, [first, second], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.BudgetExhausted, sourceBudget.StopReason, "The source budget stops the run.");
        Check.Equal(1, sourceBudget.SourcesRead, "Only the allowed number of sources is read.");

        ResearchTopic expired = Topic(maxDiscoveries: 5, deadline: Now.AddHours(-1));
        ExplorationRun deadline = await engine.ExploreAsync(expired, [first], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.BudgetExhausted, deadline.StopReason, "A past deadline stops the run.");
        Check.Equal(0, deadline.Discoveries.Count, "A stopped run returns no unverified evidence.");

        ResearchTopic expiredTopic = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1)) with { ExpiresAt = Now.AddHours(-1) };
        ExplorationRun expiredRun = await engine.ExploreAsync(expiredTopic, [first], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.Expired, expiredRun.StopReason, "An expired topic is not explored.");

        ResearchTopic notOptedIn = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1)) with { OptedIn = false };
        ExplorationRun optIn = await engine.ExploreAsync(notOptedIn, [first], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NotOptedIn, optIn.StopReason, "Exploration requires explicit opt-in.");
    }

    public static async Task PolicyAndEvidenceAsync()
    {
        var engine = new RadarEngine(Policy("src-a"));
        var disallowedSource = new FakeSource("src-x", "public-web", Candidate("https://research.example.com/a", RadarEvidence.HashContent("alpha")));
        ResearchTopic topic = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1));

        ExplorationRun source = await engine.ExploreAsync(topic, [disallowedSource], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceNotAllowed, source.StopReason, "An unlisted source is not read.");

        var classSource = new FakeSource("src-a", "private-data", Candidate("https://research.example.com/a", RadarEvidence.HashContent("alpha")));
        ExplorationRun sourceClass = await engine.ExploreAsync(topic, [classSource], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceNotAllowed, sourceClass.StopReason, "A source class outside the topic is not read.");

        var badHost = new FakeSource("src-a", "public-web", Candidate("https://evil.example.org/a", RadarEvidence.HashContent("alpha")));
        ExplorationRun host = await engine.ExploreAsync(topic, [badHost], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceFailed, host.StopReason, "A host outside the allowlist is rejected.");

        var http = new FakeSource("src-a", "public-web", Candidate("http://research.example.com/a", RadarEvidence.HashContent("alpha")));
        ExplorationRun insecure = await engine.ExploreAsync(topic, [http], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceFailed, insecure.StopReason, "Plain HTTP is rejected.");

        var userInfo = new FakeSource("src-a", "public-web", Candidate("https://user:secret@research.example.com/a", RadarEvidence.HashContent("alpha")));
        ExplorationRun credentials = await engine.ExploreAsync(topic, [userInfo], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceFailed, credentials.StopReason, "A URL with user information is rejected.");

        var future = new FakeSource(
            "src-a",
            "public-web",
            Candidate("https://research.example.com/a", RadarEvidence.HashContent("alpha")) with { PublishedAt = Now.AddHours(1) });
        ExplorationRun futureEvidence = await engine.ExploreAsync(topic, [future], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceFailed, futureEvidence.StopReason, "Future-dated evidence is rejected.");

        ResearchTopic invalid = topic with { Question = " " };
        ExplorationRun invalidTopic = await engine.ExploreAsync(invalid, [new FakeSource("src-a", "public-web")], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.InvalidTopic, invalidTopic.StopReason, "An invalid topic is rejected.");
    }

    public static async Task CancellationAndFailureAsync()
    {
        ResearchTopic topic = Topic(maxDiscoveries: 5, deadline: Now.AddHours(1));
        var engine = new RadarEngine(Policy("src-a"));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var cancelledSource = new CancellingSource();
        ExplorationRun cancelled = await engine.ExploreAsync(topic, [cancelledSource], [], Now, cancellation.Token);
        Check.Equal(ExplorationStopReason.Cancelled, cancelled.StopReason, "Cancellation is typed.");

        var failingSource = new FailingSource();
        ExplorationRun failed = await engine.ExploreAsync(topic, [failingSource], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceFailed, failed.StopReason, "A failing source is typed.");

        var emptySource = new FakeSource("src-a", "public-web");
        ExplorationRun empty = await engine.ExploreAsync(topic, [emptySource], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, empty.StopReason, "An empty source adds no evidence.");

        ExplorationRun noSources = await engine.ExploreAsync(topic, [], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.SourceNotAllowed, noSources.StopReason, "A run without allowed sources stops typed.");
    }

    private static ResearchTopic Topic(int maxDiscoveries, DateTimeOffset deadline) =>
        new(
            TopicId,
            Owner,
            AgentId,
            "What changed in the allowed public sources?",
            ["public-web"],
            new ExplorationBudget(2, maxDiscoveries, deadline),
            OptedIn: true,
            ExpiresAt: Now.AddDays(1));

    private static RadarPolicy Policy(params string[] sourceIds) =>
        new(sourceIds, ["public-web"], ["example.com"]);

    private static DiscoveryCandidate Candidate(string url, string hash) =>
        new(url, "A verified article", hash, Now.AddHours(-1), 0.9, "public-web");

    private sealed class FakeSource(string sourceId, string sourceClass, params DiscoveryCandidate[] candidates) : IExplorationSource
    {
        public string SourceId => sourceId;

        public string SourceClass => sourceClass;

        public ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(ResearchTopic topic, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DiscoveryCandidate>>(candidates);
    }

    private sealed class CancellingSource : IExplorationSource
    {
        public string SourceId => "src-a";

        public string SourceClass => "public-web";

        public ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(ResearchTopic topic, CancellationToken cancellationToken) =>
            throw new OperationCanceledException();
    }

    private sealed class FailingSource : IExplorationSource
    {
        public string SourceId => "src-a";

        public string SourceClass => "public-web";

        public ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(ResearchTopic topic, CancellationToken cancellationToken) =>
            throw new ExplorationSourceException("unavailable");
    }
}
