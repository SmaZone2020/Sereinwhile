using System.Net;
using System.Text;
using Sereinwhile.Exploration;

namespace Sereinwhile.Contracts.SW0058;

internal sealed class CapturingHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

    public CapturingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public List<CapturedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(new CapturedRequest(
            request.Method.Method,
            request.RequestUri?.AbsoluteUri ?? string.Empty,
            request.Headers.UserAgent.ToString(),
            request.Headers.Accept.ToString(),
            request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.MediaType));
        return await _handler(request, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record CapturedRequest(
    string Method,
    string Uri,
    string UserAgent,
    string Accept,
    string? Authorization,
    string? ContentType);

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal static class RadarHttpChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        await RssParsingAsync().ConfigureAwait(false);
        await AtomParsingAsync().ConfigureAwait(false);
        await JsonFeedParsingAsync().ConfigureAwait(false);
        await ConstructionAndInactiveTopicChecksAsync().ConfigureAwait(false);
        await FailureChecksAsync().ConfigureAwait(false);
    }

    private static async Task RssParsingAsync()
    {
        const string body = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0"><channel><title>Synthetic feed</title>
              <item>
                <title>Release launch notes</title>
                <link>https://example.org/post-1</link>
                <description><![CDATA[<p>New release details</p>]]></description>
                <pubDate>Mon, 14 Dec 2026 10:00:00 GMT</pubDate>
              </item>
              <item>
                <title>Weather update</title>
                <link>https://example.org/weather</link>
                <description>Nothing relevant.</description>
                <pubDate>Mon, 14 Dec 2026 10:00:00 GMT</pubDate>
              </item>
              <item>
                <title>Release launch insecure</title>
                <link>http://example.org/insecure</link>
                <description>Release</description>
              </item>
              <item>
                <title>Release launch off-host</title>
                <link>https://evil.example.net/phish</link>
                <description>Release</description>
              </item>
              <item>
                <title>Release launch credentials</title>
                <link>https://user:pass@example.org/creds</link>
                <description>Release</description>
              </item>
              <item>
                <title>Release launch duplicate</title>
                <link>https://example.org/post-1</link>
                <description>Release duplicate</description>
              </item>
              <item>
                <title>Release launch future</title>
                <link>https://example.org/future</link>
                <description>Release future</description>
                <pubDate>Fri, 15 Dec 2028 10:00:00 GMT</pubDate>
              </item>
            </channel></rss>
            """;
        using var handler = new CapturingHandler((request, _) =>
        {
            HttpResponseMessage response = TextResponse(HttpStatusCode.OK, body, "application/rss+xml");
            response.RequestMessage = request;
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var policy = Policy();
        var options = Options();
        var source = new RadarHttpSource(client, policy, options, new FixedTimeProvider(Now));

        IReadOnlyList<DiscoveryCandidate> candidates = await source
            .ReadAsync(Topic(), CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(2, candidates.Count, "RSS feed returns only allowlisted, relevant, unique items");
        DiscoveryCandidate first = candidates[0];
        Check.Equal("https://example.org/post-1", first.Url, "RSS link resolved");
        Check.Equal("Release launch notes", first.Title, "RSS title trimmed");
        string expectedHash = RadarEvidence.HashContent(
            "https://example.org/post-1\nRelease launch notes\nNew release details");
        Check.Equal(expectedHash, first.ContentHash, "RSS content hash covers URL, title and markup-stripped summary");
        Check.Equal(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero), first.PublishedAt, "RSS pubDate parsed");
        Check.Equal(0.75, first.Confidence, "feed confidence carried");
        Check.Equal("web-feed", first.SourceClass, "source class carried");
        DiscoveryCandidate second = candidates[1];
        Check.Equal("https://example.org/future", second.Url, "second valid RSS item kept");
        Check.Equal(Now, second.PublishedAt, "future publish date is clamped to now");

        Check.Equal(1, handler.Requests.Count, "one outbound feed request");
        CapturedRequest request = handler.Requests[0];
        Check.Equal("GET", request.Method, "feed uses GET");
        Check.Equal("https://feeds.example.org/rss.xml", request.Uri, "feed URL used exactly");
        Check.Contains("Sereinwhile-Radar/1.0", request.UserAgent, "Radar user agent sent");
        Check.Contains("application/rss+xml", request.Accept, "feed content types accepted");
        Check.True(request.Authorization is null, "no authorization header is sent to feeds");
    }

    private static async Task AtomParsingAsync()
    {
        const string body = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Synthetic Atom</title>
              <entry>
                <title>Launch Atom entry</title>
                <link rel="alternate" href="https://example.org/atom-1" />
                <link rel="self" href="https://example.org/self" />
                <summary>Launch summary &amp; detail</summary>
                <published>2026-12-14T10:00:00Z</published>
              </entry>
            </feed>
            """;
        using var handler = new CapturingHandler((request, _) =>
        {
            HttpResponseMessage response = TextResponse(HttpStatusCode.OK, body, "application/atom+xml");
            response.RequestMessage = request;
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var source = new RadarHttpSource(client, Policy(), Options(), new FixedTimeProvider(Now));

        IReadOnlyList<DiscoveryCandidate> candidates = await source
            .ReadAsync(Topic(), CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(1, candidates.Count, "Atom entry parsed");
        Check.Equal("https://example.org/atom-1", candidates[0].Url, "Atom alternate link used");
        Check.Equal(
            RadarEvidence.HashContent("https://example.org/atom-1\nLaunch Atom entry\nLaunch summary & detail"),
            candidates[0].ContentHash,
            "Atom hash uses parsed summary");
        Check.Equal(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero), candidates[0].PublishedAt, "Atom published date parsed");
    }

    private static async Task JsonFeedParsingAsync()
    {
        const string body = """
            {
              "version": "https://jsonfeed.org/version/1.1",
              "title": "Synthetic JSON Feed",
              "items": [
                {
                  "url": "https://example.org/json-1",
                  "title": "Launch JSON text",
                  "content_text": "Launch text body",
                  "date_published": "2026-12-13T00:00:00Z"
                },
                {
                  "external_url": "https://example.org/json-2",
                  "title": "Launch JSON html",
                  "content_html": "<p>Launch html body</p>",
                  "date_modified": "not-a-date"
                },
                {
                  "url": "https://example.org/json-1",
                  "title": "Launch duplicate",
                  "content_text": "Launch",
                  "date_published": "2026-12-13T00:00:00Z"
                }
              ]
            }
            """;
        using var handler = new CapturingHandler((request, _) =>
        {
            HttpResponseMessage response = TextResponse(HttpStatusCode.OK, body, "application/feed+json");
            response.RequestMessage = request;
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var source = new RadarHttpSource(client, Policy(), Options(), new FixedTimeProvider(Now));

        IReadOnlyList<DiscoveryCandidate> candidates = await source
            .ReadAsync(Topic(), CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(2, candidates.Count, "JSON feed item filter");
        Check.Equal("https://example.org/json-1", candidates[0].Url, "JSON url read");
        Check.Equal(
            new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero),
            candidates[0].PublishedAt,
            "JSON date_published parsed");
        Check.Equal(
            RadarEvidence.HashContent("https://example.org/json-1\nLaunch JSON text\nLaunch text body"),
            candidates[0].ContentHash,
            "JSON content_text preferred");
        Check.Equal("https://example.org/json-2", candidates[1].Url, "JSON external_url read");
        Check.Equal(Now, candidates[1].PublishedAt, "invalid JSON date falls back to now");
        Check.Equal(
            RadarEvidence.HashContent("https://example.org/json-2\nLaunch JSON html\nLaunch html body"),
            candidates[1].ContentHash,
            "JSON content_html markup stripped");
    }

    private static async Task ConstructionAndInactiveTopicChecksAsync()
    {
        using var client = new HttpClient(new CapturingHandler((_, _) =>
            Task.FromResult(TextResponse(HttpStatusCode.OK, "<rss/>", "application/rss+xml"))));
        RadarPolicy policy = Policy();
        RadarPolicy narrowPolicy = new(["feed-a"], ["other-class"], ["example.org"]);
        RadarPolicy hostPolicy = new(["feed-a"], ["web-feed"], ["example.net"]);

        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options("http://feeds.example.org/rss.xml")),
            "HTTP feed URL is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options("https://user:pass@feeds.example.org/rss.xml")),
            "credentialed feed URL is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, hostPolicy, Options()),
            "feed host outside policy is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options(sourceId: "feed-b")),
            "source id outside policy is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, narrowPolicy, Options()),
            "source class outside policy is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options(confidence: 1.1)),
            "confidence above one is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options(maxBytes: 512)),
            "undersized feed byte cap is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options(timeout: TimeSpan.Zero)),
            "zero feed timeout is rejected");
        Check.Throws<ArgumentException>(
            () => new RadarHttpSource(client, policy, Options(timeout: TimeSpan.FromSeconds(31))),
            "oversized feed timeout is rejected");

        var handler = new CapturingHandler((_, _) =>
            Task.FromResult(TextResponse(HttpStatusCode.OK, "<rss/>", "application/rss+xml")));
        using var inactiveClient = new HttpClient(handler);
        var source2 = new RadarHttpSource(inactiveClient, policy, Options(), new FixedTimeProvider(Now));
        IReadOnlyList<DiscoveryCandidate> inactive = await source2
            .ReadAsync(Topic(optedIn: false), CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, inactive.Count, "opted-out topic returns no candidates");
        IReadOnlyList<DiscoveryCandidate> wrongClass = await source2
            .ReadAsync(Topic(classes: ["other-class"]), CancellationToken.None)
            .ConfigureAwait(false);
        Check.Equal(0, wrongClass.Count, "topic without source class returns no candidates");
        Check.Equal(0, handler.Requests.Count, "inactive topics make no outbound request");
    }

    private static async Task FailureChecksAsync()
    {
        RadarPolicy policy = Policy();
        ResearchTopic topic = Topic();

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                HttpResponseMessage response = new(HttpStatusCode.InternalServerError);
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "non-success HTTP status").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (_, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<rss/>", Encoding.UTF8, "application/rss+xml"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://evil.example.net/feed")),
                };
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "redirected final host").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                HttpResponseMessage response = TextResponse(HttpStatusCode.OK, new string('a', 2_048), "application/xml");
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(maxBytes: 1024),
            "oversized feed body").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                HttpResponseMessage response = TextResponse(HttpStatusCode.OK, " \n\t", "application/xml");
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "empty feed body").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                HttpResponseMessage response = TextResponse(HttpStatusCode.OK, "<rss><channel><item>", "application/xml");
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "malformed XML").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                const string xxe = """
                    <!DOCTYPE rss [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
                    <rss><channel><item><title>&xxe;</title><link>https://example.org/x</link></item></channel></rss>
                    """;
                HttpResponseMessage response = TextResponse(HttpStatusCode.OK, xxe, "application/xml");
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "XML DTD/XXE payload").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (request, _) =>
            {
                HttpResponseMessage response = TextResponse(HttpStatusCode.OK, "{\"items\":\"no\"}", "application/json");
                response.RequestMessage = request;
                return Task.FromResult(response);
            },
            policy,
            Options(),
            "malformed JSON feed").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            (_, _) => throw new HttpRequestException("synthetic offline failure"),
            policy,
            Options(),
            "transport exception").ConfigureAwait(false);

        await ExpectSourceFailureAsync(
            async (_, cancellationToken) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            policy,
            Options(timeout: TimeSpan.FromMilliseconds(50)),
            "feed timeout").ConfigureAwait(false);

        using var cancelHandler = new CapturingHandler(async (request, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
        });
        using var cancelClient = new HttpClient(cancelHandler) { Timeout = Timeout.InfiniteTimeSpan };
        var cancelSource = new RadarHttpSource(cancelClient, policy, Options(), new FixedTimeProvider(Now));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(
            async () => await cancelSource.ReadAsync(topic, cts.Token).ConfigureAwait(false),
            "caller cancellation propagates as cancellation").ConfigureAwait(false);
    }

    private static async Task ExpectSourceFailureAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        RadarPolicy policy,
        RadarFeedOptions options,
        string label)
    {
        using var handler = new CapturingHandler(responder);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var source = new RadarHttpSource(client, policy, options, new FixedTimeProvider(Now));
        await Check.ThrowsAsync<ExplorationSourceException>(
            async () => await source.ReadAsync(Topic(), CancellationToken.None).ConfigureAwait(false),
            label).ConfigureAwait(false);
    }

    private static RadarPolicy Policy() => new(["feed-a"], ["web-feed"], ["example.org"]);

    private static RadarFeedOptions Options(
        string feedUrl = "https://feeds.example.org/rss.xml",
        string sourceId = "feed-a",
        double confidence = 0.75,
        int maxBytes = 1_000_000,
        TimeSpan? timeout = null) =>
        new(
            sourceId,
            "web-feed",
            new Uri(feedUrl),
            confidence,
            maxBytes,
            timeout ?? TimeSpan.FromSeconds(5));

    private static ResearchTopic Topic(bool optedIn = true, string[]? classes = null) =>
        new(
            Guid.Parse("8a9d2f4e-1b6c-4d3e-9f10-112233445566"),
            "owner-sw0058-unit",
            Guid.Parse("2b6d8e4f-3a1c-4d5e-8f90-66778899aabb"),
            "release launch",
            classes ?? ["web-feed"],
            new ExplorationBudget(1, 10, Now.AddDays(1), 0.5),
            optedIn,
            Now.AddDays(1));

    private static HttpResponseMessage TextResponse(HttpStatusCode status, string body, string mediaType) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType),
        };
}
