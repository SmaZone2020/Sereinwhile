using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Memory;
using Sereinwhile.Memory.Worker;
using Sereinwhile.Scheduler;

namespace Sereinwhile.Host;

/// <summary>
/// Opt-in local Dreaming loop. On each interval it lists the owner's available
/// Agents, ensures a scheduler-local budget row, enqueues one dreaming task per
/// Agent and runs the one-pass worker. It never calls a model or an external
/// service and logs only counts/typed errors, never memory content.
/// </summary>
public sealed class DreamingHostedService : BackgroundService
{
    private readonly ISchedulerStore _scheduler;
    private readonly IMemoryStore _memory;
    private readonly AgentControlService _control;
    private readonly PostgresAutonomyStore _autonomy;
    private readonly HostConfiguration _configuration;
    private readonly ILogger<DreamingHostedService> _logger;
    private readonly DreamingWorker _worker = new();

    public DreamingHostedService(
        ISchedulerStore scheduler,
        IMemoryStore memory,
        AgentControlService control,
        PostgresAutonomyStore autonomy,
        HostConfiguration configuration,
        ILogger<DreamingHostedService> logger)
    {
        _scheduler = scheduler;
        _memory = memory;
        _control = control;
        _autonomy = autonomy;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int interval = _configuration.DreamingIntervalSeconds ?? 300;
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
                _logger.LogWarning("Dreaming pass skipped because memory or scheduler storage is unavailable.");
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
        AgentListResult agents = await _control.ListAgentsAsync(
            _configuration.OwnerUserId,
            cancellationToken).ConfigureAwait(false);
        if (!agents.Succeeded)
        {
            _logger.LogWarning("Dreaming pass skipped because the Agent roster is unavailable ({Error}).", agents.Error);
            return;
        }

        foreach (AgentSnapshot agent in agents.Agents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (agent.Status != AgentStatus.Available)
            {
                continue;
            }

            AgentAutonomyState autonomy = await _autonomy
                .GetAsync(_configuration.OwnerUserId, agent.AgentId, cancellationToken)
                .ConfigureAwait(false);
            if (!autonomy.Settings.Dreaming)
            {
                continue;
            }

            SchedulerActionResult configured = await _scheduler.ConfigureAgentAsync(
                _configuration.OwnerUserId,
                agent.AgentId,
                10_000,
                available: true,
                cancellationToken).ConfigureAwait(false);
            if (configured.Error != SchedulerErrorCode.None)
            {
                _logger.LogWarning(
                    "Dreaming budget configuration failed for Agent {AgentId} ({Error}).",
                    agent.AgentId,
                    configured.Error);
                continue;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var request = new SchedulerTaskRequest(
                _configuration.OwnerUserId,
                agent.AgentId,
                Guid.NewGuid(),
                $"dreaming:{Guid.NewGuid():N}",
                now,
                "periodic Dreaming",
                0);
            EnqueueResult enqueued = await _scheduler.EnqueueAsync(request, now, cancellationToken)
                .ConfigureAwait(false);
            if (enqueued.Error != SchedulerErrorCode.None)
            {
                _logger.LogWarning(
                    "Dreaming enqueue failed for Agent {AgentId} ({Error}).",
                    agent.AgentId,
                    enqueued.Error);
                continue;
            }

            DreamingWorkerResult result = await _worker.RunOnceAsync(
                _scheduler,
                _memory,
                new DreamingWorkerOptions(
                    _configuration.OwnerUserId,
                    agent.AgentId,
                    "host-dreaming",
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(30)),
                now,
                cancellationToken).ConfigureAwait(false);
            if (result.Error == DreamingWorkerError.None && result.Run is not null)
            {
                if (result.Run.Created > 0)
                {
                    _logger.LogInformation(
                        "Dreaming pass for Agent {AgentId}: considered {Considered}, created {Created}, skipped {Skipped}.",
                        agent.AgentId,
                        result.Run.Considered,
                        result.Run.Created,
                        result.Run.Skipped);
                }
            }
            else
            {
                _logger.LogWarning(
                    "Dreaming pass ended for Agent {AgentId} ({Error}).",
                    agent.AgentId,
                    result.Error);
            }
        }
    }
}
