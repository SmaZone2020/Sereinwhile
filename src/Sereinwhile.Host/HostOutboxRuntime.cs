using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Sereinwhile.Communication;
using Sereinwhile.Communication.Postgres;
using Sereinwhile.Outbox;

namespace Sereinwhile.Host;

/// <summary>
/// Deterministic tenant identity for the single local owner. The owner string is
/// never stored in the outbox; only the derived UUID is used as the tenant key.
/// </summary>
public static class HostTenant
{
    public static Guid ForOwner(string ownerUserId)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId) || ownerUserId.Length > 128)
        {
            throw new ArgumentException("A bounded owner id is required.", nameof(ownerUserId));
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"sereinwhile-tenant:{ownerUserId}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public static async Task EnsureTenantAsync(
        string connectionString,
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        Guid tenantId = ForOwner(ownerUserId);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.tenant (tenant_id, name)
            VALUES (@id, @name)
            ON CONFLICT DO NOTHING
            """,
            connection);
        command.Parameters.AddWithValue("id", tenantId);
        command.Parameters.AddWithValue("name", $"local-owner:{tenantId:N}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed record HostEventPayload(
    string OwnerUserId,
    Guid AgentId,
    string Kind,
    string Title,
    string Body,
    IReadOnlyList<string> EvidenceRefs,
    string? Topic);

/// <summary>
/// Writes bounded domain events to the durable outbox. Publish failures are logged
/// without payload content and never break the originating user operation.
/// </summary>
public sealed class HostEventPublisher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly PostgresOutboxWriter _writer;
    private readonly HostConfiguration _configuration;
    private readonly ILogger<HostEventPublisher> _logger;
    private readonly Guid _tenantId;

    public HostEventPublisher(
        HostConfiguration configuration,
        ILogger<HostEventPublisher> logger)
    {
        _configuration = configuration;
        _logger = logger;
        _writer = new PostgresOutboxWriter(configuration.ConnectionString);
        _tenantId = HostTenant.ForOwner(configuration.OwnerUserId);
    }

    public async Task PublishAsync(
        Guid eventId,
        string eventType,
        Guid agentId,
        string kind,
        string title,
        string body,
        IReadOnlyList<string> evidenceRefs,
        string? topic,
        CancellationToken cancellationToken)
    {
        if (eventId == Guid.Empty || agentId == Guid.Empty || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        var payload = new HostEventPayload(
            _configuration.OwnerUserId,
            agentId,
            kind,
            title,
            body,
            evidenceRefs,
            topic);
        var envelope = new OutboxEnvelope(
            _tenantId,
            eventId,
            eventType,
            JsonSerializer.Serialize(payload, JsonOptions),
            DateTimeOffset.UtcNow);
        OutboxWriteResult result;
        try
        {
            result = await _writer.WriteAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            _logger.LogWarning("Outbox publish failed for event type {EventType}.", eventType);
            return;
        }

        if (result.Error is not (OutboxWriteError.None or OutboxWriteError.Duplicate))
        {
            _logger.LogWarning(
                "Outbox publish failed for event type {EventType} ({Error}).",
                eventType,
                result.Error);
        }
    }
}

/// <summary>
/// Projects durable outbox approval/evolution events into the owner-scoped local
/// Inbox. Payload validation is strict; invalid or unsupported events are
/// acknowledged without creating an item so they cannot block the queue.
/// </summary>
public sealed class HostInboxProjectionHandler : IOutboxHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "task.approval.requested",
        "task.approval.decided",
        "evolution.reviewed",
        "radar.discovery",
    };

    private static readonly MessageScore DefaultScore = new(
        Relevance: 0.8,
        Novelty: 0.5,
        Importance: 0.9,
        Actionability: 0.8,
        Timeliness: 0.8,
        Confidence: 1.0,
        Interruption: 0.2,
        Redundancy: 0.0);

    private readonly PostgresInboxStore _inbox;
    private readonly HostConfiguration _configuration;
    private readonly ILogger<HostInboxProjectionHandler> _logger;

    public HostInboxProjectionHandler(
        PostgresInboxStore inbox,
        HostConfiguration configuration,
        ILogger<HostInboxProjectionHandler> logger)
    {
        _inbox = inbox;
        _configuration = configuration;
        _logger = logger;
    }

    public async ValueTask<IReadOnlyList<string>> HandleAsync(
        OutboxEnvelope envelope,
        CancellationToken cancellationToken)
    {
        if (!SupportedTypes.Contains(envelope.EventType))
        {
            return Array.Empty<string>();
        }

        HostEventPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<HostEventPayload>(envelope.Payload, JsonOptions);
        }
        catch (JsonException)
        {
            _logger.LogWarning("Inbox projection skipped a malformed payload for event type {EventType}.", envelope.EventType);
            return Array.Empty<string>();
        }

        if (payload is null
            || !string.Equals(payload.OwnerUserId, _configuration.OwnerUserId, StringComparison.Ordinal)
            || HostTenant.ForOwner(payload.OwnerUserId) != envelope.TenantId
            || payload.AgentId == Guid.Empty
            || payload.EvidenceRefs is null
            || !Enum.TryParse(payload.Kind, ignoreCase: false, out InboxItemKind kind)
            || !Enum.IsDefined(kind))
        {
            _logger.LogWarning("Inbox projection skipped an invalid event of type {EventType}.", envelope.EventType);
            return Array.Empty<string>();
        }

        var message = new ProactiveMessage(
            envelope.EventId,
            payload.OwnerUserId,
            payload.AgentId,
            kind,
            payload.Title ?? string.Empty,
            payload.Body ?? string.Empty,
            payload.EvidenceRefs,
            $"{envelope.EventType}:{envelope.EventId:N}",
            payload.Topic,
            envelope.OccurredAt,
            ExpiresAt: null,
            DefaultScore);
        if (!InboxService.ValidateMessage(message))
        {
            _logger.LogWarning("Inbox projection skipped an invalid message for event type {EventType}.", envelope.EventType);
            return Array.Empty<string>();
        }

        InboxResult result = await _inbox.PublishLocalAsync(
            message,
            "inbox",
            "host-inbox-v1",
            DateTimeOffset.UtcNow,
            cancellationToken).ConfigureAwait(false);
        if (result.Error == CommunicationError.InvalidRequest)
        {
            _logger.LogWarning("Inbox projection rejected event type {EventType}.", envelope.EventType);
            return Array.Empty<string>();
        }

        return [$"inbox:{envelope.EventId:N}"];
    }
}

/// <summary>
/// Consumes durable outbox events into local projections. This loop never calls a
/// model, tool or external network service and logs only typed outcomes.
/// </summary>
public sealed class HostOutboxHostedService : BackgroundService
{
    private readonly PostgresOutboxConsumer _consumer;
    private readonly HostInboxProjectionHandler _handler;
    private readonly ILogger<HostOutboxHostedService> _logger;

    public HostOutboxHostedService(
        PostgresOutboxConsumer consumer,
        HostInboxProjectionHandler handler,
        ILogger<HostOutboxHostedService> logger)
    {
        _consumer = consumer;
        _handler = handler;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                OutboxBatchResult result = await _consumer.ConsumeBatchAsync(
                    20,
                    DateTimeOffset.UtcNow,
                    _handler,
                    stoppingToken).ConfigureAwait(false);
                if (result.Error != OutboxError.None)
                {
                    _logger.LogWarning(
                        "Outbox projection batch failed ({Error}).",
                        result.Error);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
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
}
