using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Sereinwhile.Exploration;

public sealed record RadarFeedOptions(
    string SourceId,
    string SourceClass,
    Uri FeedUrl,
    double Confidence = 0.75,
    int MaxBytes = 1_000_000,
    TimeSpan? Timeout = null,
    bool AllowLoopbackHttp = false);

/// <summary>
/// Bounded read-only HTTPS feed source for Radar. It reads RSS 2.0, Atom and JSON
/// Feed documents from a host-configured URL, verifies every discovered URL
/// against the explicit Radar policy, filters by simple question terms, hashes
/// the item content, and wraps every transport/parse failure in the typed
/// ExplorationSourceException. It never sends credentials or follows redirects
/// to another host (the caller should use a non-redirecting HttpClient).
/// </summary>
public sealed class RadarHttpSource : IExplorationSource
{
    private const int MaximumItems = 50;
    private readonly HttpClient _client;
    private readonly RadarPolicy _policy;
    private readonly RadarFeedOptions _options;
    private readonly TimeProvider _clock;

    public RadarHttpSource(
        HttpClient client,
        RadarPolicy policy,
        RadarFeedOptions options,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.SourceId)
            || options.SourceId.Length > 128
            || string.IsNullOrWhiteSpace(options.SourceClass)
            || options.SourceClass.Length > 128
            || options.FeedUrl is null
            || !options.FeedUrl.IsAbsoluteUri
            || !IsAllowedFeedUri(options.FeedUrl, options.AllowLoopbackHttp)
            || !string.IsNullOrEmpty(options.FeedUrl.UserInfo)
            || !double.IsFinite(options.Confidence)
            || options.Confidence is < 0 or > 1
            || options.MaxBytes is < 1024 or > 4_000_000
            || (options.Timeout is not null && (options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromSeconds(30)))
            || !policy.AllowedSourceIds.Contains(options.SourceId, StringComparer.Ordinal)
            || !policy.AllowedSourceClasses.Contains(options.SourceClass, StringComparer.Ordinal)
            || !IsHostAllowed(policy, options.FeedUrl))
        {
            throw new ArgumentException("The Radar feed options are invalid.", nameof(options));
        }

        _client = client;
        _policy = policy;
        _options = options;
        _clock = clock ?? TimeProvider.System;
    }

    public string SourceId => _options.SourceId;

    public string SourceClass => _options.SourceClass;

    public async ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(
        ResearchTopic topic,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(topic);
        if (!topic.OptedIn
            || topic.AllowedSourceClasses is null
            || !topic.AllowedSourceClasses.Contains(SourceClass, StringComparer.Ordinal)
            || (topic.AllowedSourceIds is { Count: > 0 }
                && !topic.AllowedSourceIds.Contains(SourceId, StringComparer.Ordinal)))
        {
            return Array.Empty<DiscoveryCandidate>();
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.Timeout ?? TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, _options.FeedUrl);
            request.Headers.UserAgent.ParseAdd("Sereinwhile-Radar/1.0");
            request.Headers.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/feed+json, application/json, application/xml, text/xml;q=0.9, */*;q=0.1");
            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ExplorationSourceException("The Radar feed returned a non-success status.");
            }

            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null
                || !IsAllowedFeedUri(finalUri, _options.AllowLoopbackHttp)
                || !string.IsNullOrEmpty(finalUri.UserInfo)
                || !IsHostAllowed(_policy, finalUri))
            {
                throw new ExplorationSourceException("The Radar feed redirected outside the allowed hosts.");
            }

            string body = await ReadBoundedAsync(response.Content, _options.MaxBytes, timeout.Token)
                .ConfigureAwait(false);
            DateTimeOffset now = _clock.GetUtcNow();
            IReadOnlyList<FeedItem> items = ParseItems(body);
            return BuildCandidates(topic, items, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ExplorationSourceException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or InvalidOperationException
            or UriFormatException
            or XmlException
            or JsonException
            or FormatException)
        {
            throw new ExplorationSourceException("The Radar feed could not be read.");
        }
        catch (OperationCanceledException)
        {
            throw new ExplorationSourceException("The Radar feed timed out.");
        }
    }

    private IReadOnlyList<DiscoveryCandidate> BuildCandidates(
        ResearchTopic topic,
        IReadOnlyList<FeedItem> items,
        DateTimeOffset now)
    {
        string[] terms = topic.SearchTerms is { Count: > 0 }
            ? topic.SearchTerms
                .Where(term => !string.IsNullOrWhiteSpace(term))
                .Select(term => term.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(16)
                .ToArray()
            : Tokenize(topic.Question);
        var candidates = new List<DiscoveryCandidate>();
        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (FeedItem item in items)
        {
            if (candidates.Count >= MaximumItems)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(item.Link) || string.IsNullOrWhiteSpace(item.Title))
            {
                continue;
            }

            if (!Uri.TryCreate(_options.FeedUrl, item.Link.Trim(), out Uri? url)
                || !IsAllowedFeedUri(url, _options.AllowLoopbackHttp)
                || !string.IsNullOrEmpty(url.UserInfo)
                || !IsHostAllowed(_policy, url))
            {
                continue;
            }

            string title = item.Title.Trim();
            if (title.Length == 0 || title.Length > 512)
            {
                continue;
            }

            string summary = (item.Summary ?? string.Empty).Trim();
            if (terms.Length > 0)
            {
                string haystack = $"{title} {summary}";
                if (!terms.Any(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            string absoluteUrl = url.AbsoluteUri;
            if (!seenUrls.Add(absoluteUrl))
            {
                continue;
            }

            DateTimeOffset publishedAt = item.PublishedAt is { } published && published <= now
                ? published
                : now;
            string contentHash = RadarEvidence.HashContent($"{absoluteUrl}\n{title}\n{summary}");
            candidates.Add(new DiscoveryCandidate(
                absoluteUrl,
                title,
                contentHash,
                publishedAt,
                _options.Confidence,
                SourceClass));
        }

        return candidates;
    }

    private static async Task<string> ReadBoundedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new ExplorationSourceException("The Radar feed exceeded the size limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    private static IReadOnlyList<FeedItem> ParseItems(string body)
    {
        string trimmed = body.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.Length == 0)
        {
            throw new ExplorationSourceException("The Radar feed was empty.");
        }

        if (trimmed.StartsWith('{'))
        {
            return ParseJsonFeed(trimmed);
        }

        return ParseXmlFeed(body);
    }

    private static IReadOnlyList<FeedItem> ParseJsonFeed(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("items", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            throw new ExplorationSourceException("The Radar JSON feed is invalid.");
        }

        var result = new List<FeedItem>();
        foreach (JsonElement entry in items.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? link = ReadJsonString(entry, "url") ?? ReadJsonString(entry, "external_url");
            string? title = ReadJsonString(entry, "title");
            string? summary = ReadJsonString(entry, "content_text")
                ?? ReadJsonString(entry, "summary")
                ?? StripMarkup(ReadJsonString(entry, "content_html"));
            DateTimeOffset? published = ParseDate(
                ReadJsonString(entry, "date_published") ?? ReadJsonString(entry, "date_modified"));
            result.Add(new FeedItem(link, title, summary, published));
            if (result.Count >= MaximumItems)
            {
                break;
            }
        }

        return result;
    }

    private static IReadOnlyList<FeedItem> ParseXmlFeed(string body)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 4_000_000,
            IgnoreComments = true,
        };
        using var stringReader = new StringReader(body);
        using XmlReader reader = XmlReader.Create(stringReader, settings);
        XDocument document = XDocument.Load(reader, LoadOptions.None);
        XElement? root = document.Root;
        if (root is null)
        {
            throw new ExplorationSourceException("The Radar XML feed is empty.");
        }

        IEnumerable<XElement> entries = root.Name.LocalName.Equals("feed", StringComparison.OrdinalIgnoreCase)
            ? root.Elements().Where(element => element.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase))
            : root.Descendants().Where(element => element.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase));
        var result = new List<FeedItem>();
        foreach (XElement entry in entries)
        {
            string? title = ChildValue(entry, "title");
            string? link = null;
            foreach (XElement linkElement in entry.Elements().Where(element => element.Name.LocalName.Equals("link", StringComparison.OrdinalIgnoreCase)))
            {
                string? href = linkElement.Attribute("href")?.Value;
                string? relation = linkElement.Attribute("rel")?.Value;
                if (!string.IsNullOrWhiteSpace(href) && (relation is null || relation == "alternate"))
                {
                    link = href;
                    break;
                }

                if (!string.IsNullOrWhiteSpace(linkElement.Value))
                {
                    link = linkElement.Value;
                    break;
                }
            }

            string? summary = ChildValue(entry, "description")
                ?? ChildValue(entry, "summary")
                ?? ChildValue(entry, "content");
            DateTimeOffset? published = ParseDate(
                ChildValue(entry, "pubDate")
                ?? ChildValue(entry, "published")
                ?? ChildValue(entry, "updated"));
            result.Add(new FeedItem(link, title, StripMarkup(summary), published));
            if (result.Count >= MaximumItems)
            {
                break;
            }
        }

        return result;
    }

    private static string? ChildValue(XElement parent, string localName) =>
        parent.Elements()
            .FirstOrDefault(element => element.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static string? ReadJsonString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset parsed)
            ? parsed
            : null;
    }

    private static string StripMarkup(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        const int Maximum = 2_000;
        var builder = new StringBuilder(Math.Min(value.Length, Maximum));
        bool inside = false;
        foreach (char character in value)
        {
            if (character == '<')
            {
                inside = true;
                continue;
            }

            if (character == '>')
            {
                inside = false;
                continue;
            }

            if (!inside)
            {
                builder.Append(character);
                if (builder.Length >= Maximum)
                {
                    break;
                }
            }
        }

        return builder.ToString().Trim();
    }

    private static string[] Tokenize(string question)
    {
        var terms = new List<string>();
        var current = new StringBuilder();
        foreach (char character in question)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(char.ToLowerInvariant(character));
            }
            else if (current.Length > 0)
            {
                if (current.Length >= 2)
                {
                    terms.Add(current.ToString());
                }

                current.Clear();
            }
        }

        if (current.Length >= 2)
        {
            terms.Add(current.ToString());
        }

        return terms.Distinct(StringComparer.Ordinal).Take(8).ToArray();
    }

    private static bool IsHostAllowed(RadarPolicy policy, Uri uri)
    {
        string host = uri.Host;
        return policy.AllowedHostSuffixes.Any(suffix =>
            !string.IsNullOrWhiteSpace(suffix)
            && (host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsAllowedFeedUri(Uri uri, bool allowLoopbackHttp) =>
        uri.Scheme == Uri.UriSchemeHttps
        || (allowLoopbackHttp
            && uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host.Equals("127.0.0.1", StringComparison.Ordinal)
                || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("::1", StringComparison.Ordinal)));

    private sealed record FeedItem(
        string? Link,
        string? Title,
        string? Summary,
        DateTimeOffset? PublishedAt);
}
