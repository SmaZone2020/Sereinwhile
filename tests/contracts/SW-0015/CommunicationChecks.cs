using Sereinwhile.Communication;

namespace SW0015.CommunicationChecks;

internal static class CommunicationChecks
{
    private const string Owner = "owner-inbox";
    private const string OtherOwner = "owner-other";
    private static readonly Guid AgentId = Guid.Parse("8d1f3c0e-0d1b-4a6e-9a51-000000000015");
    private static readonly Guid MessageId = Guid.Parse("8d1f3c0e-0d1b-4a6e-9a51-000000000016");
    private static readonly Guid OtherMessageId = Guid.Parse("8d1f3c0e-0d1b-4a6e-9a51-000000000017");
    private static readonly Guid ThirdMessageId = Guid.Parse("8d1f3c0e-0d1b-4a6e-9a51-000000000018");
    private static readonly Guid FourthMessageId = Guid.Parse("8d1f3c0e-0d1b-4a6e-9a51-000000000019");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T04:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);
    private static readonly TimeZoneInfo China = TimeZoneInfo.CreateCustomTimeZone(
        "SW0015-China",
        TimeSpan.FromHours(8),
        "China",
        "China");

    public static void ValueAndQuietHours()
    {
        Check.Equal(1.0, InboxService.Value(Score(1, 1, 1, 1, 1, 1, 0, 0)), "The documented value formula clamps to 1.");
        Check.Equal(0.0, InboxService.Value(Score(0, 0, 0, 0, 0, 0, 1, 1)), "Interruption and redundancy cannot make a negative value.");

        CommunicationPolicy policy = Policy(quiet: new QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0)));
        var service = new InboxService();
        ProactiveMessage message = Message(MessageId, "dedupe-quiet");

        CommunicationResult quiet = service.Evaluate(
            message,
            policy,
            [],
            DateTimeOffset.Parse("2026-12-13T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        Check.Equal(CommunicationDecision.Defer, quiet.Decision, "Quiet hours defer delivery.");
        Check.Equal("quiet hours", quiet.Reason, "Quiet hours are the defer reason.");
        Check.Equal(
            DateTimeOffset.Parse("2026-12-13T23:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            quiet.DeferUntil,
            "Quiet hours defer to the next quiet end in the configured zone.");

        CommunicationResult late = service.Evaluate(
            message,
            policy,
            [],
            DateTimeOffset.Parse("2026-12-12T22:30:00Z", System.Globalization.CultureInfo.InvariantCulture));
        Check.Equal(CommunicationDecision.Defer, late.Decision, "A late quiet window defers.");
        Check.Equal(
            DateTimeOffset.Parse("2026-12-12T23:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            late.DeferUntil,
            "A quiet window that wraps midnight ends the same local morning.");

        CommunicationResult noon = service.Evaluate(message, policy, [], Now);
        Check.Equal(CommunicationDecision.Send, noon.Decision, "Outside quiet hours a high-value message is eligible.");
        Check.Equal(1.0, noon.Value, "The send result carries the score.");

        CommunicationResult disabled = service.Evaluate(
            message,
            policy with { ProactiveEnabled = false },
            [],
            Now);
        Check.Equal(CommunicationDecision.Inbox, disabled.Decision, "Disabled proactive push keeps the item in the Inbox.");

        CommunicationResult low = service.Evaluate(
            Message(OtherMessageId, "dedupe-low", score: Score(0, 0, 0, 0, 0, 0, 0, 0)),
            policy,
            [],
            Now);
        Check.Equal(CommunicationDecision.Inbox, low.Decision, "Low value goes to the Inbox instead of a push.");

        CommunicationResult muted = service.Evaluate(
            message,
            policy with { MutedTopics = ["radar"] },
            [],
            Now);
        Check.Equal(CommunicationDecision.Suppress, muted.Decision, "A muted topic is suppressed.");
        Check.Equal("muted topic", muted.Reason, "The mute reason is recorded.");
    }

    public static void SubmitDedupeExpiryAndIsolation()
    {
        var service = new InboxService();
        CommunicationPolicy policy = Policy();
        ProactiveMessage message = Message(MessageId, "dedupe-submit");

        InboxResult first = service.Submit(message);
        Check.Equal(CommunicationError.None, first.Error, "A valid message enters the Inbox.");
        Check.Equal(InboxStatus.Queued, first.Item?.Status, "A submitted message is queued, not delivered.");

        InboxResult replay = service.Submit(message);
        Check.Equal(CommunicationError.Duplicate, replay.Error, "A repeated message id is a duplicate.");
        Check.Equal(first.Item?.Message.MessageId, replay.Item?.Message.MessageId, "The original item is returned.");

        ProactiveMessage sameKey = Message(OtherMessageId, "dedupe-submit");
        InboxResult keyReplay = service.Submit(sameKey);
        Check.Equal(CommunicationError.Duplicate, keyReplay.Error, "A repeated dedupe key is a duplicate.");
        Check.Equal(MessageId, keyReplay.Item?.Message.MessageId, "The prior item with that key is returned.");

        ProactiveMessage invalid = Message(ThirdMessageId, "dedupe-invalid") with { EvidenceRefs = [] };
        Check.Equal(CommunicationError.InvalidRequest, service.Submit(invalid).Error, "A message without evidence is rejected.");

        ProactiveMessage expired = Message(FourthMessageId, "dedupe-expired") with { ExpiresAt = Now.AddHours(-1) };
        CommunicationResult expiredResult = service.Evaluate(expired, policy, [], Now);
        Check.Equal(CommunicationDecision.Suppress, expiredResult.Decision, "An expired message is suppressed.");

        CommunicationResult duplicateEvaluation = service.Evaluate(
            Message(OtherMessageId, "dedupe-submit"),
            policy,
            [],
            Now);
        Check.Equal(CommunicationDecision.Suppress, duplicateEvaluation.Decision, "Evaluate also enforces dedupe.");

        Check.Equal(1, service.List(Owner, AgentId).Count, "Only one owner-scoped item is stored.");
        Check.Equal(0, service.List(OtherOwner, AgentId).Count, "Inbox listing is owner-isolated.");
    }

    public static void DailyLimitAndMinimumInterval()
    {
        var service = new InboxService();
        DateTimeOffset noon = DateTimeOffset.Parse("2026-12-13T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var receipt = new DeliveryReceipt(
            OtherMessageId,
            "inbox",
            "policy-1",
            DeliveryStatus.Delivered,
            noon,
            1,
            null);
        ProactiveMessage message = Message(MessageId, "dedupe-cap");

        CommunicationResult cap = service.Evaluate(
            message,
            Policy(dailyLimit: 1),
            [receipt],
            noon.AddMinutes(30));
        Check.Equal(CommunicationDecision.Defer, cap.Decision, "The daily limit defers delivery.");
        Check.Equal("daily limit", cap.Reason, "The daily limit reason is recorded.");
        Check.Equal(
            DateTimeOffset.Parse("2026-12-13T16:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            cap.DeferUntil,
            "The daily limit defers to the next local midnight.");

        CommunicationPolicy spaced = Policy(dailyLimit: 5, minInterval: TimeSpan.FromMinutes(60));
        CommunicationResult interval = service.Evaluate(message, spaced, [receipt], noon.AddMinutes(30));
        Check.Equal(CommunicationDecision.Defer, interval.Decision, "The minimum interval defers delivery.");
        Check.Equal("minimum interval", interval.Reason, "The minimum interval reason is recorded.");
        Check.Equal(noon.AddMinutes(60), interval.DeferUntil, "Delivery resumes after the interval.");

        CommunicationResult allowed = service.Evaluate(message, spaced, [receipt], noon.AddHours(2));
        Check.Equal(CommunicationDecision.Send, allowed.Decision, "Delivery is allowed after the interval.");
        Check.Equal(0, service.List(Owner, AgentId).Count, "Evaluation alone does not create Inbox items.");
    }

    public static async Task DeliveryReceiptsAndFocusAsync()
    {
        var service = new InboxService();
        CommunicationPolicy policy = Policy(dailyLimit: 3);
        ProactiveMessage message = Message(MessageId, "dedupe-deliver");
        Check.Equal(CommunicationError.None, service.Submit(message).Error, "The message is submitted.");

        var channel = new RecordingChannel("inbox", failures: 1);
        DeliveryResult delivered = await service.DeliverAsync(message, policy, channel, Now, CancellationToken.None);
        Check.Equal(DeliveryOutcome.Delivered, delivered.Outcome, "A retryable channel failure is retried once.");
        Check.Equal(DeliveryStatus.Delivered, delivered.Receipt.Status, "The delivery receipt is delivered.");
        Check.Equal(2, delivered.Receipt.Attempts, "The receipt records both attempts.");
        Check.Equal("policy-1", delivered.Receipt.PolicyVersion, "The receipt carries the policy version.");
        Check.Equal(2, channel.Calls, "The channel was called twice.");

        IReadOnlyList<InboxItem> items = service.List(Owner, AgentId);
        Check.Equal(InboxStatus.Delivered, items.Single().Status, "Delivery marks the Inbox item delivered.");
        Check.Equal(null, items.Single().Reason, "A delivered item has no failure reason.");

        DeliveryResult replay = await service.DeliverAsync(message, policy, channel, Now.AddMinutes(1), CancellationToken.None);
        Check.Equal(DeliveryOutcome.AlreadyDelivered, replay.Outcome, "A delivered message is not sent twice.");
        Check.Equal(2, channel.Calls, "Dedupe prevents a second channel call.");

        InboxResult read = service.MarkRead(Owner, AgentId, MessageId, Now.AddMinutes(2));
        Check.Equal(CommunicationError.None, read.Error, "A delivered item can be marked read.");
        Check.Equal(InboxStatus.Read, read.Item?.Status, "The item is read after the user action.");
        Check.Equal(
            CommunicationError.NotDelivered,
            service.MarkRead(Owner, AgentId, MessageId, Now.AddMinutes(3)).Error,
            "Reading is one-way from Delivered.");
        Check.Equal(
            CommunicationError.NotFound,
            service.MarkRead(Owner, AgentId, Guid.NewGuid(), Now.AddMinutes(3)).Error,
            "An unknown item is not found.");

        var unauthorized = new RecordingChannel("email");
        DeliveryResult blocked = await service.DeliverAsync(
            message,
            policy with { AllowedChannels = ["inbox"] },
            unauthorized,
            Now.AddMinutes(4),
            CancellationToken.None);
        Check.Equal(DeliveryOutcome.Suppressed, blocked.Outcome, "An unauthorized channel is suppressed.");
        Check.Equal(0, unauthorized.Calls, "An unauthorized channel is never called.");

        var quietService = new InboxService();
        CommunicationPolicy quietPolicy = Policy(quiet: new QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0)));
        ProactiveMessage quietMessage = Message(ThirdMessageId, "dedupe-quiet-delivery");
        Check.Equal(CommunicationError.None, quietService.Submit(quietMessage).Error, "The quiet item is submitted.");
        var quietChannel = new RecordingChannel("inbox");
        DeliveryResult deferred = await quietService.DeliverAsync(
            quietMessage,
            quietPolicy,
            quietChannel,
            DateTimeOffset.Parse("2026-12-13T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            CancellationToken.None);
        Check.Equal(DeliveryOutcome.Deferred, deferred.Outcome, "Quiet hours defer delivery.");
        Check.Equal(0, quietChannel.Calls, "Quiet hours make no channel call.");
        Check.Equal(
            InboxStatus.Deferred,
            quietService.List(Owner, AgentId).Single().Status,
            "The deferred item is retained in the Inbox.");

        var failingService = new InboxService();
        ProactiveMessage failingMessage = Message(FourthMessageId, "dedupe-failing-delivery");
        Check.Equal(CommunicationError.None, failingService.Submit(failingMessage).Error, "The failing item is submitted.");
        var failingChannel = new RecordingChannel("inbox", failures: int.MaxValue);
        DeliveryResult failed = await failingService.DeliverAsync(
            failingMessage,
            policy,
            failingChannel,
            Now,
            CancellationToken.None);
        Check.Equal(DeliveryOutcome.Failed, failed.Outcome, "A permanently failing channel is typed.");
        Check.Equal(2, failed.Receipt.Attempts, "A failure is retried once.");
        Check.Equal(InboxStatus.Queued, failingService.List(Owner, AgentId).Single().Status, "A failed item stays queued.");
    }

    public static void ValidationAndNoFocusTheft()
    {
        var service = new InboxService();
        ProactiveMessage message = Message(MessageId, "dedupe-validation");
        Check.Equal(CommunicationError.None, service.Submit(message).Error, "The baseline item is valid.");

        Check.Equal(
            CommunicationError.NotDelivered,
            service.MarkRead(Owner, AgentId, MessageId, Now).Error,
            "A queued item cannot be marked read.");
        Check.Equal(
            CommunicationError.InvalidRequest,
            service.Submit(Message(OtherMessageId, "dedupe-score") with { Score = Score(2, 0, 0, 0, 0, 0, 0, 0) }).Error,
            "An out-of-range score is rejected.");
        Check.Equal(
            CommunicationError.InvalidRequest,
            service.Submit(new ProactiveMessage(
                ThirdMessageId,
                Owner,
                Guid.Empty,
                InboxItemKind.Discovery,
                "title",
                "body",
                ["evidence"],
                "dedupe-agent",
                null,
                Now,
                null,
                Score(1, 1, 1, 1, 1, 1, 0, 0))).Error,
            "An empty Agent id is rejected.");

        CommunicationResult invalidPolicy = service.Evaluate(message, Policy(dailyLimit: -1), [], Now);
        Check.Equal(CommunicationDecision.Suppress, invalidPolicy.Decision, "An invalid policy fails closed.");

        IReadOnlyList<InboxItem> items = service.List(Owner, AgentId);
        Check.Equal(1, items.Count, "Rejected submissions are not stored.");
        Check.Equal(InboxStatus.Queued, items[0].Status, "A delivery never marks an item read.");
        Check.Equal(null, items[0].Receipt, "An unsent item has no receipt.");

        Check.Equal(0, service.List("", AgentId).Count, "An empty owner cannot list items.");
        Check.Equal(0, service.List(Owner, Guid.Empty).Count, "An empty Agent cannot list items.");
    }

    private static CommunicationPolicy Policy(
        bool enabled = true,
        QuietHours? quiet = null,
        int dailyLimit = 3,
        TimeSpan? minInterval = null,
        IReadOnlyList<string>? muted = null) =>
        new(
            "policy-1",
            enabled,
            China,
            quiet,
            dailyLimit,
            minInterval ?? TimeSpan.Zero,
            0.55,
            ["inbox"],
            muted ?? []);

    private static ProactiveMessage Message(Guid id, string dedupe, MessageScore? score = null) =>
        new(
            id,
            Owner,
            AgentId,
            InboxItemKind.Discovery,
            "A verified discovery",
            "The allowed source published new evidence.",
            ["https://research.example.com/a"],
            dedupe,
            "radar",
            Now.AddHours(-1),
            Now.AddDays(1),
            score ?? Score(1, 1, 1, 1, 1, 1, 0, 0));

    private static MessageScore Score(
        double relevance,
        double novelty,
        double importance,
        double actionability,
        double timeliness,
        double confidence,
        double interruption,
        double redundancy) =>
        new(relevance, novelty, importance, actionability, timeliness, confidence, interruption, redundancy);

    private sealed class RecordingChannel(string channel, int failures = 0) : ICommunicationChannel
    {
        public string Channel => channel;

        public int Calls { get; private set; }

        public ValueTask<bool> SendAsync(ProactiveMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls <= failures)
            {
                throw new CommunicationChannelException("test failure");
            }

            return ValueTask.FromResult(true);
        }
    }
}
