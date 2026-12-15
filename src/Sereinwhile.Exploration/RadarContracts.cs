namespace Sereinwhile.Exploration;

/// <summary>
/// One explicitly opted-in research question. The caller owns the budget and the
/// expiry; the engine never widens either.
/// </summary>
public sealed record ResearchTopic(
    Guid TopicId,
    string OwnerUserId,
    Guid AgentId,
    string Question,
    IReadOnlyList<string> AllowedSourceClasses,
    ExplorationBudget Budget,
    bool OptedIn,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastExploredAt = null,
    IReadOnlyList<string>? AllowedSourceIds = null,
    IReadOnlyList<string>? SearchTerms = null,
    long Version = 1);

public sealed record ExplorationBudget(int MaxSources, int MaxDiscoveries, DateTimeOffset Deadline, double MinConfidence = 0.5);

public sealed record DiscoveryCandidate(
    string Url,
    string Title,
    string ContentHash,
    DateTimeOffset PublishedAt,
    double Confidence,
    string SourceClass);

public sealed record Discovery(
    Guid DiscoveryId,
    Guid TopicId,
    string OwnerUserId,
    Guid AgentId,
    string Url,
    string Title,
    string ContentHash,
    DateTimeOffset PublishedAt,
    DateTimeOffset ObservedAt,
    double Confidence,
    string SourceClass);

public enum ExplorationStopReason
{
    None = 0,
    Completed,
    BudgetExhausted,
    NoNewEvidence,
    Cancelled,
    NotOptedIn,
    InvalidTopic,
    InvalidPolicy,
    Expired,
    SourceNotAllowed,
    SourceFailed,
}

public sealed record ExplorationRun(
    ExplorationStopReason StopReason,
    IReadOnlyList<Discovery> Discoveries,
    int SourcesRead);

/// <summary>
/// Read-only public source. Implementations must not bypass access restrictions;
/// the deterministic fixture uses an injected, offline implementation.
/// </summary>
public interface IExplorationSource
{
    string SourceId { get; }

    string SourceClass { get; }

    ValueTask<IReadOnlyList<DiscoveryCandidate>> ReadAsync(
        ResearchTopic topic,
        CancellationToken cancellationToken);
}

/// <summary>
/// Explicit source policy: only opted-in source ids/classes and HTTPS hosts on
/// the policy allowlist may be read. No network implementation is included.
/// </summary>
public sealed record RadarPolicy(
    IReadOnlyList<string> AllowedSourceIds,
    IReadOnlyList<string> AllowedSourceClasses,
    IReadOnlyList<string> AllowedHostSuffixes);
/// <summary>
/// Content hashing for verifiable discovery evidence. The hash is supplied by
/// the caller and must match the evidence the source actually returned.
/// </summary>
public static class RadarEvidence
{
    public static string HashContent(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
    }
}
