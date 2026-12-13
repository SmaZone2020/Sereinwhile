using Sereinwhile.Exploration;
using Sereinwhile.Exploration.Postgres;

namespace SW0014.PostgresChecks;

internal static class RadarChecks
{
    private const string Owner = "owner-radar-pg";
    private static readonly Guid AgentId = Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000014");
    private static readonly Guid TopicId = Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000015");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task SaveListAndRestartAsync(string connectionString)
    {
        Discovery[] discoveries =
        [
            Discovery(
                Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000016"),
                "https://example.com/newer",
                Now.AddHours(-1),
                0.9),
            Discovery(
                Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000017"),
                "https://example.com/older",
                Now.AddHours(-2),
                0.7),
        ];

        await using (var store = new PostgresDiscoveryStore(connectionString))
        {
            DiscoveryWriteResult write = await store.SaveAsync(discoveries, CancellationToken.None);
            Check.Equal(2, write.Inserted, "Two durable discoveries are inserted.");
            Check.Equal(0, write.Skipped, "No durable discovery is skipped.");

            IReadOnlyList<Discovery> listed = await store.ListAsync(Owner, AgentId, TopicId, CancellationToken.None);
            Check.Equal(2, listed.Count, "Both durable discoveries are listed.");
            Check.Equal("https://example.com/older", listed[0].Url, "Durable discoveries are ordered by publication time.");
            Check.Equal(0.7, listed[0].Confidence, "The durable confidence is retained.");
            Check.Equal("https://example.com/newer", listed[1].Url, "The newer durable discovery is second.");
        }

        await using (var restarted = new PostgresDiscoveryStore(connectionString))
        {
            IReadOnlyList<Discovery> listed = await restarted.ListAsync(Owner, AgentId, TopicId, CancellationToken.None);
            Check.Equal(2, listed.Count, "The durable discoveries survive a store restart.");
            Check.Equal(RadarEngine.HashContent("https://example.com/older"), listed[0].ContentHash, "The durable content hash is retained.");
            Check.Equal("public-web", listed[0].SourceClass, "The durable source class survives a restart.");
        }
    }

    public static async Task DedupeAndReplayAsync(string connectionString)
    {
        await using var store = new PostgresDiscoveryStore(connectionString);
        Discovery[] discoveries =
        [
            Discovery(
                Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000016"),
                "https://example.com/newer",
                Now.AddHours(-1),
                0.9),
        ];

        DiscoveryWriteResult replay = await store.SaveAsync(discoveries, CancellationToken.None);
        Check.Equal(0, replay.Inserted, "A replayed discovery is not inserted.");
        Check.Equal(1, replay.Skipped, "A replayed discovery is skipped.");

        Discovery sameUrl = Discovery(
            Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000018"),
            "https://example.com/newer",
            Now.AddHours(-1),
            0.8);
        DiscoveryWriteResult duplicateUrl = await store.SaveAsync([sameUrl], CancellationToken.None);
        Check.Equal(0, duplicateUrl.Inserted, "A different id for the same URL is not inserted.");
        Check.Equal(1, duplicateUrl.Skipped, "A different id for the same URL is skipped.");

        Check.Equal(
            2,
            (await store.ListAsync(Owner, AgentId, TopicId, CancellationToken.None)).Count,
            "Dedupe leaves the stored discovery count unchanged.");
    }

    public static async Task ScopeAndValidationAsync(string connectionString)
    {
        await using var store = new PostgresDiscoveryStore(connectionString);
        Check.Equal(
            0,
            (await store.ListAsync("other-owner", AgentId, TopicId, CancellationToken.None)).Count,
            "Durable discoveries are owner-scoped.");
        Check.Equal(
            0,
            (await store.ListAsync(Owner, Guid.NewGuid(), TopicId, CancellationToken.None)).Count,
            "Durable discoveries are Agent-scoped.");
        Check.Equal(
            0,
            (await store.ListAsync(Owner, AgentId, Guid.NewGuid(), CancellationToken.None)).Count,
            "Durable discoveries are topic-scoped.");

        Check.Equal(0, (await store.ListAsync(" ", AgentId, TopicId, CancellationToken.None)).Count, "An invalid durable owner lists nothing.");

        bool badUrl = false;
        try
        {
            await store.SaveAsync(
                [Discovery(Guid.NewGuid(), "http://example.com/insecure", Now, 0.5)],
                CancellationToken.None);
        }
        catch (ArgumentException)
        {
            badUrl = true;
        }

        Check.True(badUrl, "A non-HTTPS durable discovery is rejected.");

        bool badHash = false;
        try
        {
            Discovery invalid = Discovery(Guid.NewGuid(), "https://example.com/bad-hash", Now, 0.5) with { ContentHash = "bad" };
            await store.SaveAsync([invalid], CancellationToken.None);
        }
        catch (ArgumentException)
        {
            badHash = true;
        }

        Check.True(badHash, "An invalid durable content hash is rejected.");

        bool badCredentials = false;
        try
        {
            Discovery invalid = Discovery(Guid.NewGuid(), "https://example.com/ok", Now, 0.5)
                with
            { Url = "https://user:pass@example.com/credentials" };
            await store.SaveAsync([invalid], CancellationToken.None);
        }
        catch (ArgumentException)
        {
            badCredentials = true;
        }

        Check.True(badCredentials, "A durable URL with credentials is rejected.");

        bool futurePublished = false;
        try
        {
            Discovery invalid = Discovery(Guid.NewGuid(), "https://example.com/future", Now, 0.5)
                with
            { PublishedAt = Now.AddHours(1) };
            await store.SaveAsync([invalid], CancellationToken.None);
        }
        catch (ArgumentException)
        {
            futurePublished = true;
        }

        Check.True(futurePublished, "Future-dated durable evidence is rejected.");
    }

    public static async Task EngineRoundTripAsync(string connectionString)
    {
        Guid topicId = Guid.Parse("f6a1f3c0-0d1b-4a6e-9a51-000000000019");
        var topic = new ResearchTopic(
            topicId,
            Owner,
            AgentId,
            "Durable Radar round trip",
            ["public-web"],
            new ExplorationBudget(2, 5, Now.AddHours(1), 0.5),
            OptedIn: true,
            ExpiresAt: null);
        var policy = new RadarPolicy(["static-source"], ["public-web"], ["example.com"]);
        var engine = new RadarEngine(policy);
        var source = new StaticSource(
        [
            new DiscoveryCandidate(
                "https://example.com/round-trip-one",
                "Round trip one",
                RadarEngine.HashContent("round-trip-one"),
                Now.AddHours(-1),
                0.8,
                "public-web"),
            new DiscoveryCandidate(
                "https://example.com/round-trip-two",
                "Round trip two",
                RadarEngine.HashContent("round-trip-two"),
                Now.AddHours(-2),
                0.7,
                "public-web"),
        ]);

        ExplorationRun first = await engine.ExploreAsync(topic, [source], [], Now, CancellationToken.None);
        Check.Equal(ExplorationStopReason.Completed, first.StopReason, "The first durable Radar run completes.");
        Check.Equal(2, first.Discoveries.Count, "The first durable Radar run finds two discoveries.");

        await using var store = new PostgresDiscoveryStore(connectionString);
        DiscoveryWriteResult write = await store.SaveAsync(first.Discoveries, CancellationToken.None);
        Check.Equal(2, write.Inserted, "The engine discoveries are stored durably.");
        IReadOnlyList<Discovery> known = await store.ListAsync(Owner, AgentId, topicId, CancellationToken.None);
        Check.Equal(2, known.Count, "The stored discoveries are listed for the next run.");

        ExplorationRun second = await engine.ExploreAsync(topic, [source], known, Now.AddMinutes(1), CancellationToken.None);
        Check.Equal(ExplorationStopReason.NoNewEvidence, second.StopReason, "A second run treats stored discoveries as known.");
        Check.Equal(0, second.Discoveries.Count, "A second run re-emits no stored discovery.");
    }

    private static Discovery Discovery(Guid id, string url, DateTimeOffset publishedAt, double confidence) =>
        new(
            id,
            TopicId,
            Owner,
            AgentId,
            url,
            "A durable discovery",
            RadarEngine.HashContent(url),
            publishedAt,
            Now,
            confidence,
            "public-web");

    private sealed class StaticSource(DiscoveryCandidate[] candidates) : IExplorationSource
    {
        public string SourceId => "static-source";

        public string SourceClass => "public-web";

        public ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(
            ResearchTopic topic,
            CancellationToken cancellationToken) =>
            new(candidates);
    }
}
