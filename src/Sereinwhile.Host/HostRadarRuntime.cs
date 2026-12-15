using System.Net;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Exploration;
using Sereinwhile.Exploration.Postgres;

namespace Sereinwhile.Host;

/// <summary>
/// Opt-in local Radar loop over host-configured HTTPS feeds. Disabled by default;
/// enabling requires an interval and at least one allowlisted feed URL. It reads
/// only opted-in, unexpired topics for Available Agents, respects each topic's
/// source/discovery/deadline budget, persists new discoveries, and projects them
/// into the durable Inbox through the outbox. No model or tool is called.
/// </summary>
public sealed class RadarHostedService : BackgroundService
{
    private readonly PostgresRadarTopicStore _topics;
    private readonly PostgresDiscoveryStore _discoveries;
    private readonly AgentControlService _control;
    private readonly PostgresAutonomyStore _autonomy;
    private readonly HostConfiguration _configuration;
    private readonly HostEventPublisher _publisher;
    private readonly ILogger<RadarHostedService> _logger;
    private readonly HttpClient _client;
    private readonly RadarEngine _engine;
    private readonly IReadOnlyList<IExplorationSource> _sources;

    public RadarHostedService(
        PostgresRadarTopicStore topics,
        PostgresDiscoveryStore discoveries,
        AgentControlService control,
        PostgresAutonomyStore autonomy,
        HostConfiguration configuration,
        HostEventPublisher publisher,
        ILogger<RadarHostedService> logger)
    {
        _topics = topics;
        _discoveries = discoveries;
        _control = control;
        _autonomy = autonomy;
        _configuration = configuration;
        _publisher = publisher;
        _logger = logger;
        _client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        string[] sourceIds = configuration.RadarFeeds
            .Select((_, index) => $"feed-{index}")
            .ToArray();
        var policy = new RadarPolicy(
            sourceIds,
            ["web-feed"],
            configuration.RadarAllowedHostSuffixes);
        _engine = new RadarEngine(policy);
        _sources = configuration.RadarFeeds
            .Select((feed, index) => (IExplorationSource)new RadarHttpSource(
                _client,
                policy,
                new RadarFeedOptions(
                    $"feed-{index}",
                    "web-feed",
                    feed,
                    Confidence: 0.75,
                    MaxBytes: 1_000_000,
                    Timeout: TimeSpan.FromSeconds(10),
                    AllowLoopbackHttp: configuration.RadarAllowLoopbackHttp)))
            .ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int interval = _configuration.RadarIntervalSeconds ?? 900;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(interval));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunPassAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (NpgsqlException)
            {
                _logger.LogWarning("Radar pass skipped because Radar storage is unavailable.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Radar pass failed unexpectedly ({ExceptionType}).",
                    exception.GetType().Name);
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunPassAsync(CancellationToken cancellationToken)
    {
        AgentListResult roster = await _control.ListAgentsAsync(
            _configuration.OwnerUserId,
            cancellationToken).ConfigureAwait(false);
        if (!roster.Succeeded)
        {
            _logger.LogWarning(
                "Radar pass skipped because the Agent roster is unavailable ({Error}).",
                roster.Error);
            return;
        }

        var statuses = roster.Agents.ToDictionary(agent => agent.AgentId, agent => agent.Status);
        IReadOnlyList<ResearchTopic> topics = await _topics
            .ListOptedInAsync(_configuration.OwnerUserId, cancellationToken)
            .ConfigureAwait(false);
        foreach (ResearchTopic topic in topics)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!statuses.TryGetValue(topic.AgentId, out AgentStatus status) || status != AgentStatus.Available)
            {
                continue;
            }

            AgentAutonomyState autonomy = await _autonomy
                .GetAsync(_configuration.OwnerUserId, topic.AgentId, cancellationToken)
                .ConfigureAwait(false);
            if (!autonomy.Settings.Radar)
            {
                continue;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (topic.ExpiresAt is not null && topic.ExpiresAt <= now)
            {
                continue;
            }

            if (now >= topic.Budget.Deadline)
            {
                continue;
            }

            IReadOnlyList<Discovery> known = await _discoveries
                .ListAsync(topic.OwnerUserId, topic.AgentId, topic.TopicId, cancellationToken)
                .ConfigureAwait(false);
            ExplorationRun run = await _engine
                .ExploreAsync(topic, _sources, known, now, cancellationToken)
                .ConfigureAwait(false);
            if (run.StopReason is ExplorationStopReason.SourceFailed or ExplorationStopReason.InvalidPolicy)
            {
                _logger.LogWarning(
                    "Radar run ended for topic {TopicId} ({StopReason}).",
                    topic.TopicId,
                    run.StopReason);
            }

            if (run.Discoveries.Count > 0)
            {
                DiscoveryWriteResult saved = await _discoveries
                    .SaveAsync(run.Discoveries, cancellationToken)
                    .ConfigureAwait(false);
                foreach (Discovery discovery in run.Discoveries)
                {
                    await _publisher.PublishAsync(
                        discovery.DiscoveryId,
                        "radar.discovery",
                        topic.AgentId,
                        "Discovery",
                        Truncate(discovery.Title, 256),
                        $"New Radar evidence for topic: {Truncate(topic.Question, 1_800)}",
                        [$"topic:{topic.TopicId:D}", $"radar:{discovery.DiscoveryId:D}"],
                        "radar",
                        cancellationToken).ConfigureAwait(false);
                }

                if (saved.Inserted > 0)
                {
                    _logger.LogInformation(
                        "Radar topic {TopicId}: inserted {Inserted}, skipped {Skipped}.",
                        topic.TopicId,
                        saved.Inserted,
                        saved.Skipped);
                }
            }

            await _topics.MarkExploredAsync(
                topic.OwnerUserId,
                topic.AgentId,
                topic.TopicId,
                now,
                cancellationToken).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        _client.Dispose();
        base.Dispose();
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        int length = maxLength;
        if (length > 0 && char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length];
    }
}
