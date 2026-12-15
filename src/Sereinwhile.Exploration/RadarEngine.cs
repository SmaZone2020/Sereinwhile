using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.Exploration;

/// <summary>
/// Bounded, deterministic Radar pass. It reads only explicitly allowed sources,
/// deduplicates evidence, records verifiable discoveries and stops on the
/// discovery budget, the deadline, a failing source or the absence of new value.
/// It performs no network I/O itself and never bypasses an access restriction.
/// </summary>
public sealed class RadarEngine(RadarPolicy policy)
{
    private readonly RadarPolicy _policy = policy ?? throw new ArgumentNullException(nameof(policy));

    public async ValueTask<ExplorationRun> ExploreAsync(
        ResearchTopic topic,
        IReadOnlyList<IExplorationSource> sources,
        IReadOnlyCollection<Discovery> known,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!Validate(topic, now, out ExplorationStopReason invalid))
        {
            return new ExplorationRun(invalid, Array.Empty<Discovery>(), 0);
        }

        if (!ValidatePolicy(_policy))
        {
            return new ExplorationRun(ExplorationStopReason.InvalidPolicy, Array.Empty<Discovery>(), 0);
        }

        sources ??= Array.Empty<IExplorationSource>();
        known ??= Array.Empty<Discovery>();
        var knownHashes = new HashSet<string>(
            known.Select(discovery => discovery.ContentHash),
            StringComparer.OrdinalIgnoreCase);
        var knownUrls = new HashSet<string>(
            known.Select(discovery => discovery.Url),
            StringComparer.Ordinal);
        var discoveries = new List<Discovery>();
        int sourcesRead = 0;

        foreach (IExplorationSource source in sources.OrderBy(item => item.SourceId, StringComparer.Ordinal))
        {
            if (sourcesRead >= topic.Budget.MaxSources || discoveries.Count >= topic.Budget.MaxDiscoveries)
            {
                return new ExplorationRun(ExplorationStopReason.BudgetExhausted, discoveries, sourcesRead);
            }

            if (now >= topic.Budget.Deadline)
            {
                return new ExplorationRun(ExplorationStopReason.BudgetExhausted, discoveries, sourcesRead);
            }

            if (!IsSourceAllowed(topic, source))
            {
                continue;
            }

            IReadOnlyList<DiscoveryCandidate> candidates;
            try
            {
                candidates = await source.ReadAsync(topic, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ExplorationRun(ExplorationStopReason.Cancelled, discoveries, sourcesRead);
            }
            catch (ExplorationSourceException)
            {
                return new ExplorationRun(ExplorationStopReason.SourceFailed, discoveries, sourcesRead);
            }

            sourcesRead++;
            foreach (DiscoveryCandidate candidate in candidates.OrderBy(item => item.ContentHash, StringComparer.Ordinal))
            {
                if (discoveries.Count >= topic.Budget.MaxDiscoveries)
                {
                    return new ExplorationRun(ExplorationStopReason.BudgetExhausted, discoveries, sourcesRead);
                }

                if (!IsCandidateAllowed(topic, source, candidate, now))
                {
                    return new ExplorationRun(ExplorationStopReason.SourceFailed, discoveries, sourcesRead);
                }

                if (candidate.Confidence < topic.Budget.MinConfidence
                    || knownHashes.Contains(candidate.ContentHash)
                    || knownUrls.Contains(candidate.Url))
                {
                    continue;
                }

                var discovery = new Discovery(
                    DeterministicId(topic.TopicId, candidate.ContentHash),
                    topic.TopicId,
                    topic.OwnerUserId,
                    topic.AgentId,
                    candidate.Url,
                    candidate.Title,
                    candidate.ContentHash,
                    candidate.PublishedAt,
                    now,
                    candidate.Confidence,
                    candidate.SourceClass);
                discoveries.Add(discovery);
                knownHashes.Add(candidate.ContentHash);
                knownUrls.Add(candidate.Url);
            }
        }

        if (discoveries.Count == 0)
        {
            return new ExplorationRun(
                sourcesRead == 0 ? ExplorationStopReason.SourceNotAllowed : ExplorationStopReason.NoNewEvidence,
                discoveries,
                sourcesRead);
        }

        if (discoveries.Count >= topic.Budget.MaxDiscoveries)
        {
            return new ExplorationRun(ExplorationStopReason.BudgetExhausted, discoveries, sourcesRead);
        }

        return new ExplorationRun(ExplorationStopReason.Completed, discoveries, sourcesRead);
    }

    public static string HashContent(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    private bool IsSourceAllowed(ResearchTopic topic, IExplorationSource source) =>
        !string.IsNullOrWhiteSpace(source.SourceId)
        && _policy.AllowedSourceIds.Contains(source.SourceId, StringComparer.Ordinal)
        && _policy.AllowedSourceClasses.Contains(source.SourceClass, StringComparer.Ordinal)
        && topic.AllowedSourceClasses.Contains(source.SourceClass, StringComparer.Ordinal)
        && (topic.AllowedSourceIds is null
            || topic.AllowedSourceIds.Count == 0
            || topic.AllowedSourceIds.Contains(source.SourceId, StringComparer.Ordinal));

    private bool IsCandidateAllowed(
        ResearchTopic topic,
        IExplorationSource source,
        DiscoveryCandidate candidate,
        DateTimeOffset now)
    {
        return !string.IsNullOrWhiteSpace(candidate.Url)
            && !string.IsNullOrWhiteSpace(candidate.Title)
            && candidate.Title.Length <= 512
            && IsHexHash(candidate.ContentHash)
            && candidate.PublishedAt != default
            && candidate.PublishedAt <= now
            && double.IsFinite(candidate.Confidence)
            && candidate.Confidence <= 1
            && string.Equals(candidate.SourceClass, source.SourceClass, StringComparison.Ordinal)
            && topic.AllowedSourceClasses.Contains(candidate.SourceClass, StringComparer.Ordinal)
            && _policy.AllowedSourceClasses.Contains(candidate.SourceClass, StringComparer.Ordinal)
            && Uri.TryCreate(candidate.Url, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo)
            && HostAllowed(uri);
    }

    private bool HostAllowed(Uri uri)
    {
        string host = uri.Host;
        return _policy.AllowedHostSuffixes.Any(suffix =>
            !string.IsNullOrWhiteSpace(suffix)
            && (host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool ValidatePolicy(RadarPolicy policy) =>
        policy is not null
        && policy.AllowedSourceIds is not null
        && policy.AllowedSourceClasses is not null
        && policy.AllowedHostSuffixes is not null
        && policy.AllowedSourceIds.Count is > 0 and <= 32
        && policy.AllowedSourceClasses.Count is > 0 and <= 16
        && policy.AllowedHostSuffixes.Count is > 0 and <= 32
        && policy.AllowedHostSuffixes.All(suffix =>
            !string.IsNullOrWhiteSpace(suffix)
            && suffix.Length <= 253);

    private static bool Validate(ResearchTopic topic, DateTimeOffset now, out ExplorationStopReason reason)
    {
        reason = ExplorationStopReason.None;
        if (topic is null
            || topic.TopicId == Guid.Empty
            || string.IsNullOrWhiteSpace(topic.OwnerUserId)
            || topic.OwnerUserId.Length > 128
            || topic.AgentId == Guid.Empty
            || string.IsNullOrWhiteSpace(topic.Question)
            || topic.Question.Length > 2_000
            || topic.AllowedSourceClasses is null
            || topic.AllowedSourceClasses.Count == 0
            || topic.Budget is null
            || topic.Budget.MaxSources <= 0
            || topic.Budget.MaxDiscoveries <= 0
            || topic.Budget.Deadline == default
            || !double.IsFinite(topic.Budget.MinConfidence)
            || topic.Budget.MinConfidence < 0
            || topic.Budget.MinConfidence > 1)
        {
            reason = ExplorationStopReason.InvalidTopic;
            return false;
        }

        if (!topic.OptedIn)
        {
            reason = ExplorationStopReason.NotOptedIn;
            return false;
        }

        if (topic.ExpiresAt is not null && now >= topic.ExpiresAt)
        {
            reason = ExplorationStopReason.Expired;
            return false;
        }

        if (now >= topic.Budget.Deadline)
        {
            reason = ExplorationStopReason.BudgetExhausted;
            return false;
        }

        return true;
    }

    private static bool IsHexHash(string? value) =>
        value is { Length: >= 32 and <= 128 }
        && value.All(char.IsAsciiHexDigit);

    private static Guid DeterministicId(Guid topicId, string contentHash)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{topicId:N}:{contentHash}"));
        return new Guid(digest.AsSpan(0, 16));
    }
}

/// <summary>
/// A source that cannot be read must fail with this type; arbitrary exceptions
/// are not treated as an exploration result.
/// </summary>
public sealed class ExplorationSourceException(string message) : Exception(message);
