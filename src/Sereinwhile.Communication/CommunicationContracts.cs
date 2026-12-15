namespace Sereinwhile.Communication;

/// <summary>
/// Item kinds shown in the cognitive Inbox. Delivery is a separate concern and
/// never opens a window or steals focus.
/// </summary>
public enum InboxItemKind
{
    Discovery = 0,
    Insight,
    Opportunity,
    Proposal,
    Approval,
    Conflict,
    Progress,
    Question,
}

/// <summary>
/// Value factors in [0,1] for the documented proactive-message score. They are
/// supplied by the caller; the engine never invents evidence or urgency.
/// </summary>
public sealed record MessageScore(
    double Relevance,
    double Novelty,
    double Importance,
    double Actionability,
    double Timeliness,
    double Confidence,
    double Interruption,
    double Redundancy);

public sealed record ProactiveMessage(
    Guid MessageId,
    string OwnerUserId,
    Guid AgentId,
    InboxItemKind Kind,
    string Title,
    string Body,
    IReadOnlyList<string> EvidenceRefs,
    string DedupeKey,
    string? Topic,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    MessageScore Score);

public sealed record QuietHours(TimeOnly Start, TimeOnly End);

public sealed record CommunicationPolicy(
    string PolicyVersion,
    bool ProactiveEnabled,
    TimeZoneInfo TimeZone,
    QuietHours? QuietHours,
    int DailyLimit,
    TimeSpan MinimumInterval,
    double MinimumValue,
    IReadOnlyList<string> AllowedChannels,
    IReadOnlyList<string> MutedTopics);

public enum CommunicationDecision
{
    Send = 0,
    Defer,
    Digest,
    Inbox,
    Suppress,
}

public sealed record CommunicationResult(
    CommunicationDecision Decision,
    double Value,
    string Reason,
    DateTimeOffset? DeferUntil = null);

public enum DeliveryStatus
{
    Delivered = 0,
    Failed,
    Suppressed,
}

public sealed record DeliveryReceipt(
    Guid MessageId,
    string Channel,
    string PolicyVersion,
    DeliveryStatus Status,
    DateTimeOffset At,
    int Attempts,
    string? Reason);

public enum InboxStatus
{
    Queued = 0,
    Deferred,
    Delivered,
    Read,
    Suppressed,
}

public sealed record InboxItem(
    ProactiveMessage Message,
    InboxStatus Status,
    string? Reason,
    DateTimeOffset UpdatedAt,
    DeliveryReceipt? Receipt);

public enum CommunicationError
{
    None = 0,
    InvalidRequest,
    Duplicate,
    NotFound,
    NotDelivered,
}

public sealed record InboxResult(CommunicationError Error, InboxItem? Item);

/// <summary>
/// A delivery channel must be explicitly authorized by policy. Only a typed
/// channel failure is retried; other exceptions are not swallowed.
/// </summary>
public interface ICommunicationChannel
{
    string Channel { get; }

    ValueTask<bool> SendAsync(ProactiveMessage message, CancellationToken cancellationToken);
}

public sealed class CommunicationChannelException(string message) : Exception(message);

/// <summary>
/// Explicitly supported proactive channels and the default opt-out policy. The
/// local channel only records an in-app notification; it never opens a window,
/// steals focus or performs an external network call.
/// </summary>
public static class CommunicationPolicyDefaults
{
    public const string LocalInboxChannel = "local-inbox";

    public static IReadOnlyList<string> SupportedChannels { get; } = [LocalInboxChannel];

    public static CommunicationPolicy Default { get; } = new(
        PolicyVersion: "0",
        ProactiveEnabled: false,
        TimeZone: TimeZoneInfo.Utc,
        QuietHours: null,
        DailyLimit: 3,
        MinimumInterval: TimeSpan.FromMinutes(60),
        MinimumValue: 0.55,
        AllowedChannels: [LocalInboxChannel],
        MutedTopics: []);
}
