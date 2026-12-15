using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using Sereinwhile.Communication;
using Sereinwhile.Communication.Postgres;
using Sereinwhile.ControlPlane;

namespace Sereinwhile.Host;

public sealed record CommunicationPolicyDto(
    long Version,
    bool ProactiveEnabled,
    string TimeZone,
    string? QuietStart,
    string? QuietEnd,
    int DailyLimit,
    int MinimumIntervalMinutes,
    double MinimumValue,
    IReadOnlyList<string> AllowedChannels,
    IReadOnlyList<string> MutedTopics,
    IReadOnlyList<string> SupportedChannels,
    DateTimeOffset? UpdatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateCommunicationPolicyRequest(
    long? ExpectedVersion,
    bool? ProactiveEnabled,
    string? TimeZone,
    string? QuietStart,
    string? QuietEnd,
    int? DailyLimit,
    int? MinimumIntervalMinutes,
    double? MinimumValue,
    IReadOnlyList<string>? AllowedChannels,
    IReadOnlyList<string>? MutedTopics);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MessageScoreDto(
    double Relevance,
    double Novelty,
    double Importance,
    double Actionability,
    double Timeliness,
    double Confidence,
    double Interruption,
    double Redundancy);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EvaluateCommunicationRequest(
    Guid? MessageId,
    string? Kind,
    string? Title,
    string? Body,
    IReadOnlyList<string>? EvidenceRefs,
    string? Topic,
    string? DedupeKey,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? ExpiresAt,
    MessageScoreDto? Score,
    string? Channel);

public sealed record CommunicationReceiptDto(
    Guid MessageId,
    string Channel,
    string PolicyVersion,
    string Status,
    DateTimeOffset At,
    int Attempts,
    string? Reason);

public sealed record LocalNotificationDto(
    Guid NotificationId,
    Guid MessageId,
    string Kind,
    string Title,
    string Body,
    IReadOnlyList<string> EvidenceRefs,
    string? Topic,
    string Channel,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    CommunicationReceiptDto Receipt);

public sealed record LocalNotificationListDto(IReadOnlyList<LocalNotificationDto> Notifications);

public sealed record CommunicationEvaluationDto(
    Guid EvaluationId,
    Guid MessageId,
    string DedupeKey,
    string Decision,
    double Value,
    string Reason,
    DateTimeOffset? DeferUntil,
    string PolicyVersion,
    DateTimeOffset EvaluatedAt,
    LocalNotificationDto? Notification);

public sealed record CommunicationEvaluationListDto(IReadOnlyList<CommunicationEvaluationDto> Evaluations);

public sealed record CommunicationReceiptListDto(IReadOnlyList<CommunicationReceiptDto> Receipts);

internal static class HostCommunicationEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/communication/policy",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresCommunicationStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    StoredCommunicationPolicy stored = await store
                        .GetPolicyAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(ToPolicyDto(stored));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/communication/policy",
            async (
                HttpContext context,
                Guid agentId,
                UpdateCommunicationPolicyRequest request,
                AgentControlService control,
                PostgresCommunicationStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                if (!TryBuildPolicy(request, out long expectedVersion, out CommunicationPolicy? policy))
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "The communication policy request is invalid."));
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "management",
                    "communication.policy.update",
                    "communication_policy",
                    agentId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                DateTimeOffset now = clock.GetUtcNow();
                CommunicationPolicySaveResult saved = await store
                    .SavePolicyAsync(
                        configuration.OwnerUserId,
                        agentId,
                        expectedVersion,
                        policy!,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (saved.Error != CommunicationPolicySaveError.None || saved.Stored is null)
                {
                    string code = saved.Error switch
                    {
                        CommunicationPolicySaveError.VersionConflict => "VersionConflict",
                        CommunicationPolicySaveError.InvalidRequest => "InvalidRequest",
                        _ => "StoreFailure",
                    };
                    await audit.CompleteBestEffortAsync(handle, "Failed", code).ConfigureAwait(false);
                    return saved.Error switch
                    {
                        CommunicationPolicySaveError.VersionConflict =>
                            Results.Conflict(new ApiError(
                                "VersionConflict",
                                "The communication policy version does not match expectedVersion.")),
                        CommunicationPolicySaveError.InvalidRequest =>
                            Results.BadRequest(new ApiError(
                                "InvalidRequest",
                                "The communication policy request is invalid.")),
                        _ => StoreUnavailable(),
                    };
                }

                try
                {
                    await audit.CompleteRequiredAsync(handle, "Succeeded", null, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (HostAuditUnavailableException)
                {
                    return AuditUnavailable();
                }

                return Results.Ok(ToPolicyDto(saved.Stored));
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/communication/evaluate",
            async (
                HttpContext context,
                Guid agentId,
                EvaluateCommunicationRequest request,
                AgentControlService control,
                PostgresCommunicationStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                (AgentSnapshot? agent, IResult? agentError) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken).ConfigureAwait(false);
                if (agentError is not null || agent is null)
                {
                    return agentError!;
                }

                DateTimeOffset now = clock.GetUtcNow();
                if (!TryBuildMessage(
                    request,
                    configuration.OwnerUserId,
                    agentId,
                    now,
                    out ProactiveMessage? message,
                    out string channel))
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "The communication message is invalid."));
                }

                StoredCommunicationPolicy stored;
                IReadOnlyList<DeliveryReceipt> history;
                bool duplicate;
                try
                {
                    stored = await store
                        .GetPolicyAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    history = await store
                        .ListDeliveredReceiptsAsync(configuration.OwnerUserId, agentId, cancellationToken)
                        .ConfigureAwait(false);
                    duplicate = await store
                        .HasPriorAcceptedAsync(
                            configuration.OwnerUserId,
                            agentId,
                            message!.MessageId,
                            message.DedupeKey,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }

                CommunicationResult result;
                if (duplicate)
                {
                    result = new CommunicationResult(CommunicationDecision.Suppress, 0, "duplicate");
                }
                else
                {
                    try
                    {
                        result = new InboxService().Evaluate(message!, stored.Policy, history, now);
                    }
                    catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                    {
                        return Results.BadRequest(new ApiError(
                            "InvalidRequest",
                            "The communication message is invalid."));
                    }
                }

                if (result.Decision == CommunicationDecision.Send)
                {
                    if (agent.Status != AgentStatus.Available)
                    {
                        result = new CommunicationResult(
                            CommunicationDecision.Suppress,
                            result.Value,
                            agent.Status switch
                            {
                                AgentStatus.Paused => "agent paused",
                                AgentStatus.Revoked => "agent revoked",
                                _ => "agent unavailable",
                            });
                    }
                    else if (!string.Equals(channel, CommunicationPolicyDefaults.LocalInboxChannel, StringComparison.Ordinal)
                        || !stored.Policy.AllowedChannels.Contains(channel, StringComparer.Ordinal))
                    {
                        result = new CommunicationResult(
                            CommunicationDecision.Suppress,
                            result.Value,
                            "channel not authorized");
                    }
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "communication",
                    "communication.evaluate",
                    "communication_message",
                    message!.MessageId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                try
                {
                    if (result.Decision == CommunicationDecision.Send)
                    {
                        CommunicationLocalDeliveryResult delivered = await store
                            .DeliverLocalAsync(
                                configuration.OwnerUserId,
                                agentId,
                                message,
                                result.Value,
                                stored.Version,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (delivered.Outcome == LocalDeliveryOutcome.Delivered
                            && delivered.Evaluation is not null
                            && delivered.Notification is not null)
                        {
                            await audit.CompleteBestEffortAsync(handle, "Succeeded", null).ConfigureAwait(false);
                            return Results.Ok(ToEvaluationDto(delivered.Evaluation, delivered.Notification));
                        }

                        result = new CommunicationResult(CommunicationDecision.Suppress, result.Value, "duplicate");
                    }

                    CommunicationEvaluationRecord evaluation = await store
                        .InsertEvaluationAsync(
                            configuration.OwnerUserId,
                            agentId,
                            message,
                            result,
                            stored.Version,
                            now,
                            cancellationToken)
                        .ConfigureAwait(false);
                    await audit.CompleteBestEffortAsync(handle, "Succeeded", null).ConfigureAwait(false);
                    return Results.Ok(ToEvaluationDto(evaluation, null));
                }
                catch (ArgumentException)
                {
                    await audit.CompleteBestEffortAsync(handle, "Failed", "InvalidRequest").ConfigureAwait(false);
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "The communication message is invalid."));
                }
                catch (NpgsqlException)
                {
                    await audit.CompleteBestEffortAsync(handle, "Failed", "StoreFailure").ConfigureAwait(false);
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/communication/notifications",
            async (
                HttpContext context,
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresCommunicationStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                int pageSize = limit ?? 50;
                if (pageSize is < 1 or > 100)
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "limit must be between 1 and 100."));
                }

                try
                {
                    IReadOnlyList<CommunicationNotificationRecord> items = await store
                        .ListNotificationsAsync(
                            configuration.OwnerUserId,
                            agentId,
                            pageSize,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new LocalNotificationListDto(
                        items.Select(ToNotificationDto).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/communication/notifications/{notificationId:guid}/read",
            async (
                HttpContext context,
                Guid agentId,
                Guid notificationId,
                AgentControlService control,
                PostgresCommunicationStore store,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.ManagementMutation)
                    is { } limited)
                {
                    return limited;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                HostAuditHandle? handle = await BeginAuditAsync(
                    audit,
                    agentId,
                    "communication",
                    "communication.notification.read",
                    "local_notification",
                    notificationId.ToString("D", CultureInfo.InvariantCulture),
                    cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    return AuditUnavailable();
                }

                try
                {
                    NotificationReadResult result = await store
                        .MarkNotificationReadAsync(
                            configuration.OwnerUserId,
                            agentId,
                            notificationId,
                            clock.GetUtcNow(),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Error != NotificationReadError.None || result.Notification is null)
                    {
                        await audit.CompleteBestEffortAsync(handle, "Failed", result.Error.ToString())
                            .ConfigureAwait(false);
                        return result.Error == NotificationReadError.NotFound
                            ? Results.NotFound(new ApiError("NotFound", "The notification was not found."))
                            : Results.BadRequest(new ApiError("InvalidRequest", "The notification request is invalid."));
                    }

                    await audit.CompleteBestEffortAsync(handle, "Succeeded", null).ConfigureAwait(false);
                    return Results.Ok(ToNotificationDto(result.Notification));
                }
                catch (NpgsqlException)
                {
                    await audit.CompleteBestEffortAsync(handle, "Failed", "StoreFailure").ConfigureAwait(false);
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/communication/evaluations",
            async (
                HttpContext context,
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresCommunicationStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                int pageSize = limit ?? 20;
                if (pageSize is < 1 or > 100)
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "limit must be between 1 and 100."));
                }

                try
                {
                    IReadOnlyList<CommunicationEvaluationRecord> items = await store
                        .ListEvaluationsAsync(
                            configuration.OwnerUserId,
                            agentId,
                            pageSize,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new CommunicationEvaluationListDto(
                        items.Select(record => ToEvaluationDto(record, null)).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/communication/receipts",
            async (
                HttpContext context,
                Guid agentId,
                int? limit,
                AgentControlService control,
                PostgresCommunicationStore store,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RequireAgentAsync(control, configuration, agentId, cancellationToken)
                    .ConfigureAwait(false) is { } agentError)
                {
                    return agentError;
                }

                int pageSize = limit ?? 50;
                if (pageSize is < 1 or > 100)
                {
                    return Results.BadRequest(new ApiError(
                        "InvalidRequest",
                        "limit must be between 1 and 100."));
                }

                try
                {
                    IReadOnlyList<DeliveryReceipt> receipts = await store
                        .ListReceiptsAsync(
                            configuration.OwnerUserId,
                            agentId,
                            pageSize,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new CommunicationReceiptListDto(
                        receipts.Select(receipt => ToReceiptDto(receipt.MessageId, receipt)).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
                catch (InvalidOperationException)
                {
                    return StoreUnavailable();
                }
            });
    }

    private static bool TryBuildPolicy(
        UpdateCommunicationPolicyRequest? request,
        out long expectedVersion,
        out CommunicationPolicy? policy)
    {
        expectedVersion = 0;
        policy = null;
        if (request is null
            || request.ExpectedVersion is not { } version
            || version < 0
            || request.ProactiveEnabled is not { } enabled
            || request.TimeZone is null
            || string.IsNullOrWhiteSpace(request.TimeZone)
            || request.TimeZone.Length > 128
            || request.TimeZone.Any(char.IsControl)
            || request.DailyLimit is not { } dailyLimit
            || request.MinimumIntervalMinutes is not { } intervalMinutes
            || request.MinimumValue is not { } minimumValue
            || request.AllowedChannels is null
            || request.AllowedChannels.Any(value => value is null)
            || request.MutedTopics is null
            || request.MutedTopics.Any(value => value is null))
        {
            return false;
        }

        TimeZoneInfo timeZone;
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone.Trim());
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }

        QuietHours? quiet = null;
        bool hasStart = !string.IsNullOrWhiteSpace(request.QuietStart);
        bool hasEnd = !string.IsNullOrWhiteSpace(request.QuietEnd);
        if (hasStart != hasEnd)
        {
            return false;
        }

        if (hasStart && hasEnd)
        {
            if (!TryParseTime(request.QuietStart!, out TimeOnly start)
                || !TryParseTime(request.QuietEnd!, out TimeOnly end)
                || start == end)
            {
                return false;
            }

            quiet = new QuietHours(start, end);
        }

        if (dailyLimit is < 0 or > 100
            || intervalMinutes is < 0 or > 10_080
            || !double.IsFinite(minimumValue)
            || minimumValue is < 0 or > 1
            || request.AllowedChannels.Count is < 1 or > 16)
        {
            return false;
        }

        var channels = new List<string>(request.AllowedChannels.Count);
        foreach (string? channel in request.AllowedChannels)
        {
            if (string.IsNullOrWhiteSpace(channel)
                || channel.Length > 64
                || !CommunicationPolicyDefaults.SupportedChannels.Contains(channel, StringComparer.Ordinal)
                || channels.Contains(channel, StringComparer.Ordinal))
            {
                return false;
            }

            channels.Add(channel);
        }

        if (request.MutedTopics.Count > 64)
        {
            return false;
        }

        var muted = new List<string>(request.MutedTopics.Count);
        foreach (string? topic in request.MutedTopics)
        {
            if (string.IsNullOrWhiteSpace(topic)
                || topic.Length > 256
                || topic.Any(char.IsControl)
                || muted.Contains(topic, StringComparer.Ordinal))
            {
                return false;
            }

            muted.Add(topic);
        }

        var candidate = new CommunicationPolicy(
            "next",
            enabled,
            timeZone,
            quiet,
            dailyLimit,
            TimeSpan.FromMinutes(intervalMinutes),
            minimumValue,
            channels,
            muted);
        if (!InboxService.ValidatePolicy(candidate))
        {
            return false;
        }

        expectedVersion = version;
        policy = candidate;
        return true;
    }

    private static bool TryBuildMessage(
        EvaluateCommunicationRequest? request,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        out ProactiveMessage? message,
        out string channel)
    {
        message = null;
        channel = CommunicationPolicyDefaults.LocalInboxChannel;
        if (request is null
            || request.Kind is null
            || int.TryParse(request.Kind, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            || !Enum.TryParse(request.Kind, ignoreCase: false, out InboxItemKind kind)
            || !Enum.IsDefined(kind)
            || request.Title is null
            || request.Body is null
            || request.EvidenceRefs is null
            || request.EvidenceRefs.Any(value => value is null)
            || request.DedupeKey is null
            || request.Score is null
            || (request.CreatedAt is { } createdAt && createdAt > now)
            || (request.ExpiresAt is { } expiresAt && expiresAt <= (request.CreatedAt ?? now)))
        {
            return false;
        }

        Guid messageId = request.MessageId ?? Guid.NewGuid();
        if (messageId == Guid.Empty)
        {
            return false;
        }

        channel = string.IsNullOrWhiteSpace(request.Channel)
            ? CommunicationPolicyDefaults.LocalInboxChannel
            : request.Channel.Trim();
        if (channel.Length > 64 || channel.Any(char.IsControl))
        {
            return false;
        }

        DateTimeOffset created = request.CreatedAt ?? now;
        var candidate = new ProactiveMessage(
            messageId,
            ownerUserId,
            agentId,
            kind,
            request.Title,
            request.Body,
            request.EvidenceRefs.ToArray(),
            request.DedupeKey,
            request.Topic,
            created,
            request.ExpiresAt,
            new MessageScore(
                request.Score.Relevance,
                request.Score.Novelty,
                request.Score.Importance,
                request.Score.Actionability,
                request.Score.Timeliness,
                request.Score.Confidence,
                request.Score.Interruption,
                request.Score.Redundancy));
        if (!InboxService.ValidateMessage(candidate))
        {
            return false;
        }

        message = candidate;
        return true;
    }

    private static bool TryParseTime(string value, out TimeOnly time)
    {
        time = default;
        string trimmed = value.Trim();
        return trimmed.Length == 5
            && TimeOnly.TryParseExact(
                trimmed,
                "HH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out time);
    }

    private static CommunicationPolicyDto ToPolicyDto(StoredCommunicationPolicy stored)
    {
        CommunicationPolicy policy = stored.Policy;
        return new CommunicationPolicyDto(
            stored.Version,
            policy.ProactiveEnabled,
            policy.TimeZone.Id,
            policy.QuietHours?.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
            policy.QuietHours?.End.ToString("HH:mm", CultureInfo.InvariantCulture),
            policy.DailyLimit,
            checked((int)Math.Round(policy.MinimumInterval.TotalMinutes)),
            policy.MinimumValue,
            policy.AllowedChannels.ToArray(),
            policy.MutedTopics.ToArray(),
            CommunicationPolicyDefaults.SupportedChannels.ToArray(),
            stored.UpdatedAt);
    }

    private static CommunicationReceiptDto ToReceiptDto(Guid messageId, DeliveryReceipt receipt) =>
        new(
            messageId,
            receipt.Channel,
            receipt.PolicyVersion,
            receipt.Status.ToString(),
            receipt.At,
            receipt.Attempts,
            receipt.Reason);

    private static LocalNotificationDto ToNotificationDto(CommunicationNotificationRecord item) =>
        new(
            item.NotificationId,
            item.MessageId,
            item.Kind.ToString(),
            item.Title,
            item.Body,
            item.EvidenceRefs.ToArray(),
            item.Topic,
            item.Channel,
            item.Status,
            item.CreatedAt,
            item.ReadAt,
            ToReceiptDto(item.MessageId, item.Receipt));

    private static CommunicationEvaluationDto ToEvaluationDto(
        CommunicationEvaluationRecord record,
        CommunicationNotificationRecord? notification) =>
        new(
            record.EvaluationId,
            record.MessageId,
            record.DedupeKey,
            record.Decision.ToString(),
            record.Value,
            record.Reason,
            record.DeferUntil,
            record.PolicyVersion.ToString(CultureInfo.InvariantCulture),
            record.EvaluatedAt,
            notification is null ? null : ToNotificationDto(notification));

    private static async Task<IResult?> RequireManagementAsync(
        HttpContext context,
        HostConfiguration configuration,
        OwnerAuthService authService,
        CancellationToken cancellationToken) =>
        await HostManagementEndpoints.RequireManagementAsync(
            context,
            configuration,
            authService,
            cancellationToken).ConfigureAwait(false);

    private static async Task<IResult?> RequireAgentAsync(
        AgentControlService control,
        HostConfiguration configuration,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        (_, IResult? error) = await HostAgentGuard.RequireAsync(
            control,
            configuration.OwnerUserId,
            agentId,
            cancellationToken).ConfigureAwait(false);
        return error;
    }

    private static async Task<HostAuditHandle?> BeginAuditAsync(
        HostAuditRecorder audit,
        Guid agentId,
        string category,
        string action,
        string targetKind,
        string targetId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await audit.BeginRequiredAsync(
                agentId,
                category,
                action,
                targetKind,
                targetId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostAuditUnavailableException)
        {
            return null;
        }
    }

    private static IResult AuditUnavailable() =>
        Results.Json(
            new ApiError(
                "AuditUnavailable",
                "The communication mutation cannot be recorded because the host audit store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The communication store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
