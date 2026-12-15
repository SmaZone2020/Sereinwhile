using System.Globalization;
using System.Net;
using System.Text;
using Sereinwhile.Communication;
using Sereinwhile.Exploration;
using Sereinwhile.Workspace;

const string Owner = "owner-sw0072-unit";
Guid agent = Guid.Parse("a1f6c0e0-0d1b-4a6e-9a51-000000007200");
DateTimeOffset now = DateTimeOffset.Parse("2026-12-15T12:00:00Z", CultureInfo.InvariantCulture);
TimeZoneInfo china = TimeZoneInfo.CreateCustomTimeZone("SW0072-China", TimeSpan.FromHours(8), "China", "China");
TimeZoneInfo eastern = TimeZoneInfo.CreateCustomTimeZone("SW0072-Eastern", TimeSpan.FromHours(-5), "Eastern", "Eastern");
var service = new InboxService();

void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"SW-0072 check failed: {message}");
    }
}

MessageScore Score(double baseValue = 1, double interruption = 0, double redundancy = 0) =>
    new(baseValue, baseValue, baseValue, baseValue, baseValue, baseValue, interruption, redundancy);

ProactiveMessage Message(string id, string dedupe, string? topic = "radar", MessageScore? score = null) =>
    new(
        Guid.Parse(id),
        Owner,
        agent,
        InboxItemKind.Discovery,
        "SW-0072 title",
        "SW-0072 body",
        ["https://evidence.example/1"],
        dedupe,
        topic,
        now.AddHours(-1),
        now.AddDays(1),
        score ?? Score());

CommunicationPolicy Policy(
    bool enabled = true,
    TimeZoneInfo? zone = null,
    QuietHours? quiet = null,
    int dailyLimit = 3,
    TimeSpan? interval = null,
    double minimumValue = 0.55,
    IReadOnlyList<string>? muted = null) =>
    new(
        "1",
        enabled,
        zone ?? TimeZoneInfo.Utc,
        quiet,
        dailyLimit,
        interval ?? TimeSpan.Zero,
        minimumValue,
        [CommunicationPolicyDefaults.LocalInboxChannel],
        muted ?? []);

const string Id1 = "a1f6c0e0-0d1b-4a6e-9a51-000000007201";
const string Id2 = "a1f6c0e0-0d1b-4a6e-9a51-000000007202";
const string Id3 = "a1f6c0e0-0d1b-4a6e-9a51-000000007203";
const string Id4 = "a1f6c0e0-0d1b-4a6e-9a51-000000007204";

// Value formula and threshold.
Check(Math.Abs(InboxService.Value(Score()) - 1.0) < 1e-9, "max value clamps to 1");
Check(InboxService.Value(Score(0, 1, 1)) == 0, "interruption/redundancy floor at 0");
Check(
    Math.Abs(InboxService.Value(new MessageScore(0.7, 0.8, 0.9, 0.6, 0.5, 0.9, 0.2, 0.1)) - 0.66) < 1e-9,
    "documented weights are preserved");
CommunicationResult low = service.Evaluate(
    Message(Id1, "low", score: Score(0.5)),
    Policy(),
    [],
    now);
Check(low.Decision == CommunicationDecision.Inbox && low.Reason == "below value threshold", "low value goes to Inbox");
Check(
    service.Evaluate(Message(Id1, "high"), Policy(minimumValue: 0.55), [], now).Decision == CommunicationDecision.Send,
    "value above threshold is eligible");

// Quiet hours cross-midnight and timezone deferral.
CommunicationResult quietChina = service.Evaluate(
    Message(Id1, "quiet-1"),
    Policy(zone: china, quiet: new QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0))),
    [],
    DateTimeOffset.Parse("2026-12-15T15:00:00Z", CultureInfo.InvariantCulture));
Check(quietChina.Decision == CommunicationDecision.Defer && quietChina.Reason == "quiet hours", "quiet hours defer");
Check(
    quietChina.DeferUntil == DateTimeOffset.Parse("2026-12-15T23:00:00Z", CultureInfo.InvariantCulture),
    "cross-midnight quiet hours end at local 07:00 (UTC+8)");

CommunicationResult quietEastern = service.Evaluate(
    Message(Id2, "quiet-2"),
    Policy(zone: eastern, quiet: new QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0))),
    [],
    DateTimeOffset.Parse("2026-12-15T03:00:00Z", CultureInfo.InvariantCulture));
Check(quietEastern.Decision == CommunicationDecision.Defer, "negative-offset quiet hours defer");
Check(
    quietEastern.DeferUntil == DateTimeOffset.Parse("2026-12-15T12:00:00Z", CultureInfo.InvariantCulture),
    "quiet hours use configured negative-offset timezone");

CommunicationResult quietWrap = service.Evaluate(
    Message(Id3, "quiet-3"),
    Policy(quiet: new QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0))),
    [],
    DateTimeOffset.Parse("2026-12-15T01:30:00Z", CultureInfo.InvariantCulture));
Check(
    quietWrap.DeferUntil == DateTimeOffset.Parse("2026-12-15T07:00:00Z", CultureInfo.InvariantCulture),
    "quiet window after midnight ends the same local morning");

// Daily limit uses delivered receipts in the policy timezone day.
var sameDayReceipt = new DeliveryReceipt(
    Guid.Parse(Id1),
    CommunicationPolicyDefaults.LocalInboxChannel,
    "1",
    DeliveryStatus.Delivered,
    DateTimeOffset.Parse("2026-12-15T10:00:00Z", CultureInfo.InvariantCulture),
    1,
    null);
CommunicationResult daily = service.Evaluate(
    Message(Id2, "daily"),
    Policy(zone: china, dailyLimit: 1),
    [sameDayReceipt],
    DateTimeOffset.Parse("2026-12-15T15:00:00Z", CultureInfo.InvariantCulture));
Check(daily.Decision == CommunicationDecision.Defer && daily.Reason == "daily limit", "daily limit defers");
Check(
    daily.DeferUntil == DateTimeOffset.Parse("2026-12-15T16:00:00Z", CultureInfo.InvariantCulture),
    "daily limit defers to next local midnight");
var previousDayReceipt = sameDayReceipt with
{
    At = DateTimeOffset.Parse("2026-12-14T15:00:00Z", CultureInfo.InvariantCulture),
};
Check(
    service.Evaluate(Message(Id2, "daily"), Policy(zone: china, dailyLimit: 1), [previousDayReceipt],
        DateTimeOffset.Parse("2026-12-15T15:00:00Z", CultureInfo.InvariantCulture)).Decision
        == CommunicationDecision.Send,
    "previous local day receipt does not consume today's limit");

// Minimum interval.
CommunicationResult interval = service.Evaluate(
    Message(Id2, "interval"),
    Policy(interval: TimeSpan.FromMinutes(60)),
    [sameDayReceipt],
    DateTimeOffset.Parse("2026-12-15T10:30:00Z", CultureInfo.InvariantCulture));
Check(interval.Decision == CommunicationDecision.Defer && interval.Reason == "minimum interval", "interval defers");
Check(
    interval.DeferUntil == DateTimeOffset.Parse("2026-12-15T11:00:00Z", CultureInfo.InvariantCulture),
    "interval defer time is last delivery plus interval");

// Disabled/muted/expired/invalid policies and messages.
Check(
    service.Evaluate(Message(Id2, "off"), Policy(enabled: false), [], now).Decision == CommunicationDecision.Inbox,
    "proactive disabled returns Inbox decision");
Check(
    service.Evaluate(Message(Id2, "muted"), Policy(muted: ["radar"]), [], now).Decision == CommunicationDecision.Suppress,
    "muted topic suppresses");
Check(
    service.Evaluate(Message(Id2, "expired") with { ExpiresAt = now.AddMinutes(-1) }, Policy(), [], now).Decision
        == CommunicationDecision.Suppress,
    "expired message suppresses");
Check(
    service.Evaluate(Message(Id2, "invalid"), Policy(minimumValue: 2), [], now).Decision
        == CommunicationDecision.Suppress,
    "invalid policy fails closed");
Check(!InboxService.ValidatePolicy(Policy(dailyLimit: -1)), "invalid policy rejected");
Check(!InboxService.ValidatePolicy(Policy(muted: [""])), "empty muted topic rejected");
Check(CommunicationPolicyDefaults.SupportedChannels.Contains(CommunicationPolicyDefaults.LocalInboxChannel),
    "explicit local-inbox channel is supported");

// Local channel delivery is explicit and never called when unauthorized or deferred.
var channel = new RecordingChannel();
CommunicationResult send = service.Evaluate(Message(Id4, "deliver"), Policy(), [], now);
Check(send.Decision == CommunicationDecision.Send, "eligible message sends");
DeliveryResult delivered = await service.DeliverAsync(Message(Id4, "deliver"), Policy(), channel, now, CancellationToken.None);
Check(delivered.Outcome == DeliveryOutcome.Delivered && channel.Calls == 1, "explicit local channel delivery");
DeliveryResult duplicate = await service.DeliverAsync(Message(Id4, "deliver"), Policy(), channel, now.AddMinutes(1), CancellationToken.None);
Check(duplicate.Outcome == DeliveryOutcome.AlreadyDelivered && channel.Calls == 1, "duplicate delivery suppressed");
var unauthorizedChannel = new RecordingChannel("email");
DeliveryResult unauthorized = await service.DeliverAsync(
    Message(Id4, "deliver-2"),
    Policy(),
    unauthorizedChannel,
    now,
    CancellationToken.None);
Check(unauthorized.Outcome == DeliveryOutcome.Suppressed && unauthorizedChannel.Calls == 0,
    "unauthorized channel is never called");

// Radar reviewed source selection and search terms.
var policy = new RadarPolicy(["feed-0", "feed-1"], ["web-feed"], ["127.0.0.1"]);
string feedJson = """
    {"items":[
      {"url":"https://127.0.0.1/needle-a","title":"Needle release notes","summary":"contains needle","date_published":"2026-12-01T00:00:00Z"},
      {"url":"https://127.0.0.1/hay","title":"Hay item","summary":"no match","date_published":"2026-12-01T00:00:00Z"}
    ]}
    """;
using var client = new HttpClient(new StubHandler(feedJson));
foreach (bool allowLoopback in new[] { false, true })
{
    Uri feedUri = new(allowLoopback ? "http://127.0.0.1:9/feed.json" : "https://127.0.0.1/feed.json");
    var options = new RadarFeedOptions("feed-1", "web-feed", feedUri, AllowLoopbackHttp: allowLoopback);
    if (!allowLoopback)
    {
        options = options with { AllowLoopbackHttp = true };
    }
    var source = new RadarHttpSource(client, policy, options);
    var topic = new ResearchTopic(
        Guid.Parse("a1f6c0e0-0d1b-4a6e-9a51-000000007210"),
        Owner,
        agent,
        "question words",
        ["web-feed"],
        new ExplorationBudget(2, 5, now.AddDays(1)),
        OptedIn: true,
        ExpiresAt: null,
        LastExploredAt: null,
        AllowedSourceIds: ["feed-1"],
        SearchTerms: ["needle"]);
    IReadOnlyList<DiscoveryCandidate> candidates = await source.ReadAsync(topic, CancellationToken.None);
    Check(candidates.Count == 1 && candidates[0].Title == "Needle release notes",
        "search terms filter feed candidates");
    ResearchTopic wrongSource = topic with { AllowedSourceIds = ["feed-0"] };
    Check((await source.ReadAsync(wrongSource, CancellationToken.None)).Count == 0,
        "topic source selection skips other reviewed sources");
    bool rejected = false;
    try
    {
        _ = new RadarHttpSource(
            client,
            policy,
            new RadarFeedOptions("feed-1", "web-feed", new Uri("http://127.0.0.1:9/feed.json")));
    }
    catch (ArgumentException)
    {
        rejected = true;
    }

    Check(rejected, "loopback HTTP radar feed requires explicit opt-in");
}

// Workspace lexical path checks reject control characters/NUL.
WorkspaceRuntime runtime = new(new WorkspaceScope(
    "workspace-unit",
    "/workspace",
    ["notes"],
    new HashSet<WorkspaceOperation> { WorkspaceOperation.Read, WorkspaceOperation.Write }));
Guid grantId = Guid.Parse("a1f6c0e0-0d1b-4a6e-9a51-000000007220");
WorkspaceGrant grant = runtime.Issue(
    grantId,
    Owner,
    agent,
    ["notes"],
    new HashSet<WorkspaceOperation> { WorkspaceOperation.Read, WorkspaceOperation.Write },
    now);
foreach (string bad in new[] { "../outside.txt", "/absolute.txt", "notes/a\u0001.txt", "notes/a\u0000.txt", "notes\\..\\x", "notes/a:b" })
{
    WorkspaceAuthorization denied = runtime.Authorize(
        grant,
        new WorkspaceRequest(Owner, agent, WorkspaceOperation.Read, bad),
        now);
    Check(denied.Decision == WorkspaceDecision.DeniedInvalid, $"invalid workspace path denied: {bad}");
}

Check(
    runtime.Authorize(grant, new WorkspaceRequest(Owner, agent, WorkspaceOperation.Execute, "notes/a.txt"), now).Decision
        == WorkspaceDecision.DeniedOperation,
    "ungranted workspace Execute denied");
Check(
    runtime.Authorize(grant, new WorkspaceRequest(Owner, agent, WorkspaceOperation.Read, "docs/a.txt"), now).Decision
        == WorkspaceDecision.DeniedEscape,
    "out-of-prefix workspace path denied");

Console.WriteLine("PASS  SW-0072 deterministic communication, radar and workspace checks passed.");
return 0;

sealed class RecordingChannel(string channel = CommunicationPolicyDefaults.LocalInboxChannel) : ICommunicationChannel
{
    public string Channel => channel;

    public int Calls { get; private set; }

    public ValueTask<bool> SendAsync(ProactiveMessage message, CancellationToken cancellationToken)
    {
        Calls++;
        return ValueTask.FromResult(true);
    }
}

sealed class StubHandler(string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        return Task.FromResult(response);
    }
}
