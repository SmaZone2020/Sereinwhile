namespace Sereinwhile.Communication;

/// <summary>
/// In-memory, single-process proactive Inbox. It evaluates the documented value
/// formula, enforces quiet hours, the daily limit, the minimum interval, topic
/// mute and deduplication, and records delivery receipts. Delivery never focuses
/// or opens a window; it is only an explicit channel send.
/// </summary>
public sealed class InboxService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<OwnerKey, Dictionary<Guid, InboxItem>> _items = [];
    private readonly Dictionary<OwnerKey, List<DeliveryReceipt>> _receipts = [];
    private readonly Dictionary<OwnerKey, Dictionary<string, Guid>> _dedupeKeys = [];

    public static double Value(MessageScore score) =>
        Math.Clamp(
            (0.25 * score.Relevance)
            + (0.20 * score.Novelty)
            + (0.20 * score.Importance)
            + (0.15 * score.Actionability)
            + (0.10 * score.Timeliness)
            + (0.10 * score.Confidence)
            - (0.30 * score.Interruption)
            - (0.25 * score.Redundancy),
            0,
            1);

    public InboxResult Submit(ProactiveMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _gate.Wait();
        try
        {
            OwnerKey key = Key(message.OwnerUserId, message.AgentId);
            Dictionary<Guid, InboxItem> items = Items(key);
            if (items.TryGetValue(message.MessageId, out InboxItem? existing))
            {
                return new InboxResult(CommunicationError.Duplicate, existing);
            }

            Dictionary<string, Guid> dedupe = Dedupe(key);
            if (dedupe.TryGetValue(message.DedupeKey, out Guid priorId) && priorId != message.MessageId)
            {
                items.TryGetValue(priorId, out InboxItem? prior);
                return new InboxResult(CommunicationError.Duplicate, prior);
            }

            if (!ValidateMessage(message))
            {
                return new InboxResult(CommunicationError.InvalidRequest, null);
            }

            var item = new InboxItem(message, InboxStatus.Queued, Reason: null, message.CreatedAt, Receipt: null);
            items.Add(message.MessageId, item);
            dedupe[message.DedupeKey] = message.MessageId;
            return new InboxResult(CommunicationError.None, item);
        }
        finally
        {
            _gate.Release();
        }
    }

    public CommunicationResult Evaluate(
        ProactiveMessage message,
        CommunicationPolicy policy,
        IReadOnlyList<DeliveryReceipt> history,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(history);
        if (!ValidateMessage(message) || !ValidatePolicy(policy))
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "invalid");
        }

        if (message.ExpiresAt is not null && now >= message.ExpiresAt)
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "expired");
        }

        OwnerKey key = Key(message.OwnerUserId, message.AgentId);
        _gate.Wait();
        try
        {
            if (Dedupe(key).TryGetValue(message.DedupeKey, out Guid priorId) && priorId != message.MessageId)
            {
                return new CommunicationResult(CommunicationDecision.Suppress, 0, "duplicate");
            }

            if (message.Topic is not null && policy.MutedTopics.Contains(message.Topic, StringComparer.Ordinal))
            {
                return new CommunicationResult(CommunicationDecision.Suppress, 0, "muted topic");
            }

            if (!policy.ProactiveEnabled)
            {
                return new CommunicationResult(CommunicationDecision.Inbox, Value(message.Score), "proactive disabled");
            }

            DateTime localNow = TimeZoneInfo.ConvertTime(now, policy.TimeZone).DateTime;
            TimeOnly localTime = TimeOnly.FromDateTime(localNow);
            DateTimeOffset? deferUntil = null;
            string deferReason = string.Empty;

            if (policy.QuietHours is not null && IsQuiet(localTime, policy.QuietHours))
            {
                deferUntil = QuietEnd(localNow, policy);
                deferReason = "quiet hours";
            }

            IReadOnlyList<DeliveryReceipt> receipts = history;
            int deliveredToday = receipts.Count(receipt =>
                receipt.Status == DeliveryStatus.Delivered
                && TimeZoneInfo.ConvertTime(receipt.At, policy.TimeZone).Date == localNow.Date);
            if (deliveredToday >= policy.DailyLimit)
            {
                DateTime nextMidnight = localNow.Date.AddDays(1);
                DateTimeOffset until = FromLocal(nextMidnight, policy.TimeZone);
                if (deferUntil is null || until > deferUntil)
                {
                    deferUntil = until;
                    deferReason = "daily limit";
                }
            }

            DeliveryReceipt? last = receipts
                .Where(receipt => receipt.Status == DeliveryStatus.Delivered)
                .MaxBy(receipt => receipt.At);
            if (last is not null && last.At + policy.MinimumInterval > now)
            {
                DateTimeOffset until = last.At + policy.MinimumInterval;
                if (deferUntil is null || until > deferUntil)
                {
                    deferUntil = until;
                    deferReason = "minimum interval";
                }
            }

            if (deferUntil is not null)
            {
                return new CommunicationResult(
                    CommunicationDecision.Defer,
                    Value(message.Score),
                    deferReason,
                    deferUntil);
            }

            double value = Value(message.Score);
            if (value < policy.MinimumValue)
            {
                return new CommunicationResult(CommunicationDecision.Inbox, value, "below value threshold");
            }

            return new CommunicationResult(CommunicationDecision.Send, value, "eligible");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<DeliveryResult> DeliverAsync(
        ProactiveMessage message,
        CommunicationPolicy policy,
        ICommunicationChannel channel,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(channel);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ValidatePolicy(policy) || !policy.AllowedChannels.Contains(channel.Channel, StringComparer.Ordinal))
            {
                return Record(
                    message,
                    policy,
                    channel.Channel,
                    DeliveryStatus.Suppressed,
                    0,
                    "channel not authorized",
                    now,
                    cancellationToken,
                    delivered: false,
                    deferred: false);
            }

            DeliveryReceipt? existing = Receipts(Key(message.OwnerUserId, message.AgentId))
                .FirstOrDefault(receipt => receipt.MessageId == message.MessageId && receipt.Status == DeliveryStatus.Delivered);
            if (existing is not null)
            {
                return new DeliveryResult(DeliveryOutcome.AlreadyDelivered, existing);
            }

            CommunicationResult evaluation = EvaluateUnlocked(message, policy, now, ignoreDedupe: true);
            if (evaluation.Decision != CommunicationDecision.Send)
            {
                return Record(
                    message,
                    policy,
                    channel.Channel,
                    DeliveryStatus.Suppressed,
                    0,
                    evaluation.Reason,
                    now,
                    cancellationToken,
                    delivered: false,
                    deferred: evaluation.Decision == CommunicationDecision.Defer);
            }

            int attempts = 0;
            bool sent = false;
            while (attempts < 2)
            {
                attempts++;
                try
                {
                    sent = await channel.SendAsync(message, cancellationToken).ConfigureAwait(false);
                }
                catch (CommunicationChannelException)
                {
                    sent = false;
                }

                if (sent)
                {
                    break;
                }
            }

            return Record(
                message,
                policy,
                channel.Channel,
                sent ? DeliveryStatus.Delivered : DeliveryStatus.Failed,
                attempts,
                sent ? null : "channel failed",
                now,
                cancellationToken,
                delivered: sent,
                deferred: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public InboxResult MarkRead(string ownerUserId, Guid agentId, Guid messageId, DateTimeOffset now)
    {
        _gate.Wait();
        try
        {
            if (!Items(Key(ownerUserId, agentId)).TryGetValue(messageId, out InboxItem? item))
            {
                return new InboxResult(CommunicationError.NotFound, null);
            }

            if (item.Status != InboxStatus.Delivered)
            {
                return new InboxResult(CommunicationError.NotDelivered, item);
            }

            InboxItem read = item with { Status = InboxStatus.Read, UpdatedAt = now };
            Items(Key(ownerUserId, agentId))[messageId] = read;
            return new InboxResult(CommunicationError.None, read);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<InboxItem> List(string ownerUserId, Guid agentId)
    {
        _gate.Wait();
        try
        {
            return Items(Key(ownerUserId, agentId)).Values
                .OrderBy(item => item.Message.CreatedAt)
                .ThenBy(item => item.Message.MessageId)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    private CommunicationResult EvaluateUnlocked(ProactiveMessage message, CommunicationPolicy policy, DateTimeOffset now, bool ignoreDedupe = false)
    {
        if (!ValidateMessage(message) || !ValidatePolicy(policy))
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "invalid");
        }

        OwnerKey key = Key(message.OwnerUserId, message.AgentId);
        if (message.ExpiresAt is not null && now >= message.ExpiresAt)
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "expired");
        }

        if (!ignoreDedupe
            && Dedupe(key).TryGetValue(message.DedupeKey, out Guid priorId)
            && priorId != message.MessageId)
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "duplicate");
        }

        if (message.Topic is not null && policy.MutedTopics.Contains(message.Topic, StringComparer.Ordinal))
        {
            return new CommunicationResult(CommunicationDecision.Suppress, 0, "muted topic");
        }

        if (!policy.ProactiveEnabled)
        {
            return new CommunicationResult(CommunicationDecision.Inbox, Value(message.Score), "proactive disabled");
        }

        DateTime localNow = TimeZoneInfo.ConvertTime(now, policy.TimeZone).DateTime;
        TimeOnly localTime = TimeOnly.FromDateTime(localNow);
        DateTimeOffset? deferUntil = null;
        string deferReason = string.Empty;

        if (policy.QuietHours is not null && IsQuiet(localTime, policy.QuietHours))
        {
            deferUntil = QuietEnd(localNow, policy);
            deferReason = "quiet hours";
        }

        List<DeliveryReceipt> receipts = Receipts(key);
        int deliveredToday = receipts.Count(receipt =>
            receipt.Status == DeliveryStatus.Delivered
            && TimeZoneInfo.ConvertTime(receipt.At, policy.TimeZone).Date == localNow.Date);
        if (deliveredToday >= policy.DailyLimit)
        {
            DateTimeOffset until = FromLocal(localNow.Date.AddDays(1), policy.TimeZone);
            if (deferUntil is null || until > deferUntil)
            {
                deferUntil = until;
                deferReason = "daily limit";
            }
        }

        DeliveryReceipt? last = receipts
            .Where(receipt => receipt.Status == DeliveryStatus.Delivered)
            .MaxBy(receipt => receipt.At);
        if (last is not null && last.At + policy.MinimumInterval > now)
        {
            DateTimeOffset until = last.At + policy.MinimumInterval;
            if (deferUntil is null || until > deferUntil)
            {
                deferUntil = until;
                deferReason = "minimum interval";
            }
        }

        if (deferUntil is not null)
        {
            return new CommunicationResult(
                CommunicationDecision.Defer,
                Value(message.Score),
                deferReason,
                deferUntil);
        }

        double value = Value(message.Score);
        if (value < policy.MinimumValue)
        {
            return new CommunicationResult(CommunicationDecision.Inbox, value, "below value threshold");
        }

        return new CommunicationResult(CommunicationDecision.Send, value, "eligible");
    }

    private DeliveryResult Record(
        ProactiveMessage message,
        CommunicationPolicy policy,
        string channel,
        DeliveryStatus status,
        int attempts,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        bool delivered,
        bool deferred)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OwnerKey key = Key(message.OwnerUserId, message.AgentId);
        var receipt = new DeliveryReceipt(
            message.MessageId,
            channel,
            policy.PolicyVersion,
            status,
            now,
            attempts,
            reason);
        Receipts(key).Add(receipt);

        Dictionary<Guid, InboxItem> items = Items(key);
        if (items.TryGetValue(message.MessageId, out InboxItem? item))
        {
            items[message.MessageId] = item with
            {
                Status = status switch
                {
                    DeliveryStatus.Delivered => InboxStatus.Delivered,
                    DeliveryStatus.Failed => InboxStatus.Queued,
                    _ => deferred ? InboxStatus.Deferred : InboxStatus.Suppressed,
                },
                Reason = reason,
                UpdatedAt = now,
                Receipt = receipt,
            };
        }

        DeliveryOutcome outcome = status switch
        {
            DeliveryStatus.Delivered => DeliveryOutcome.Delivered,
            DeliveryStatus.Failed => DeliveryOutcome.Failed,
            _ => deferred ? DeliveryOutcome.Deferred : DeliveryOutcome.Suppressed,
        };
        return new DeliveryResult(outcome, receipt);
    }

    private static bool IsQuiet(TimeOnly localTime, QuietHours quiet) =>
        quiet.Start <= quiet.End
            ? localTime >= quiet.Start && localTime < quiet.End
            : localTime >= quiet.Start || localTime < quiet.End;

    private static DateTimeOffset QuietEnd(DateTime localNow, CommunicationPolicy policy)
    {
        QuietHours quiet = policy.QuietHours!;
        DateTime end = localNow.Date + quiet.End.ToTimeSpan();
        if (end <= localNow)
        {
            end = end.AddDays(1);
        }

        return FromLocal(end, policy.TimeZone);
    }

    private static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo timeZone) =>
        new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), timeZone.GetUtcOffset(local));

    public static bool ValidateMessage(ProactiveMessage message)
    {
        return message.MessageId != Guid.Empty
            && !string.IsNullOrWhiteSpace(message.OwnerUserId)
            && message.OwnerUserId.Length <= 128
            && message.AgentId != Guid.Empty
            && Enum.IsDefined(message.Kind)
            && !string.IsNullOrWhiteSpace(message.Title)
            && message.Title.Length <= 256
            && !string.IsNullOrWhiteSpace(message.Body)
            && message.Body.Length <= 4_096
            && message.EvidenceRefs is not null
            && message.EvidenceRefs.Count is > 0 and <= 16
            && message.EvidenceRefs.All(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 512)
            && !string.IsNullOrWhiteSpace(message.DedupeKey)
            && message.DedupeKey.Length <= 256
            && (message.Topic is null || message.Topic.Length <= 256)
            && message.CreatedAt != default
            && (message.ExpiresAt is null || message.ExpiresAt > message.CreatedAt)
            && ValidateScore(message.Score);
    }

    private static bool ValidateScore(MessageScore score) =>
        score is not null
        && IsUnit(score.Relevance)
        && IsUnit(score.Novelty)
        && IsUnit(score.Importance)
        && IsUnit(score.Actionability)
        && IsUnit(score.Timeliness)
        && IsUnit(score.Confidence)
        && IsUnit(score.Interruption)
        && IsUnit(score.Redundancy);

    private static bool IsUnit(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

    public static bool ValidatePolicy(CommunicationPolicy policy)
    {
        return policy is not null
            && !string.IsNullOrWhiteSpace(policy.PolicyVersion)
            && policy.PolicyVersion.Length <= 128
            && policy.TimeZone is not null
            && policy.DailyLimit is >= 0 and <= 100
            && policy.MinimumInterval >= TimeSpan.Zero
            && policy.MinimumInterval <= TimeSpan.FromDays(7)
            && double.IsFinite(policy.MinimumValue)
            && policy.MinimumValue is >= 0 and <= 1
            && (policy.QuietHours is null || policy.QuietHours.Start != policy.QuietHours.End)
            && policy.AllowedChannels is not null
            && policy.AllowedChannels.Count is > 0 and <= 16
            && policy.AllowedChannels.All(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 64)
            && policy.MutedTopics is not null
            && policy.MutedTopics.Count <= 64
            && policy.MutedTopics.All(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 256);
    }

    private Dictionary<Guid, InboxItem> Items(OwnerKey key)
    {
        if (_items.TryGetValue(key, out Dictionary<Guid, InboxItem>? items))
        {
            return items;
        }

        items = [];
        _items.Add(key, items);
        return items;
    }

    private List<DeliveryReceipt> Receipts(OwnerKey key)
    {
        if (_receipts.TryGetValue(key, out List<DeliveryReceipt>? receipts))
        {
            return receipts;
        }

        receipts = [];
        _receipts.Add(key, receipts);
        return receipts;
    }

    private Dictionary<string, Guid> Dedupe(OwnerKey key)
    {
        if (_dedupeKeys.TryGetValue(key, out Dictionary<string, Guid>? dedupe))
        {
            return dedupe;
        }

        dedupe = new Dictionary<string, Guid>(StringComparer.Ordinal);
        _dedupeKeys.Add(key, dedupe);
        return dedupe;
    }

    private static OwnerKey Key(string ownerUserId, Guid agentId) => new(ownerUserId, agentId);

    private readonly record struct OwnerKey(string OwnerUserId, Guid AgentId);
}

public enum DeliveryOutcome
{
    Delivered = 0,
    Failed,
    Suppressed,
    AlreadyDelivered,
    Deferred,
}

public sealed record DeliveryResult(DeliveryOutcome Outcome, DeliveryReceipt Receipt);
