using System.Text.Json.Serialization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Exploration;
using Sereinwhile.Exploration.Postgres;

namespace Sereinwhile.Host;

public sealed record DiscoveryDto(
    Guid DiscoveryId,
    Guid TopicId,
    string Url,
    string Title,
    string ContentHash,
    DateTimeOffset PublishedAt,
    DateTimeOffset ObservedAt,
    double Confidence,
    string SourceClass);

public sealed record DiscoveryListDto(IReadOnlyList<DiscoveryDto> Discoveries);

public sealed record RadarTopicDto(
    Guid TopicId,
    string Question,
    IReadOnlyList<string> AllowedSourceClasses,
    IReadOnlyList<string> AllowedSourceIds,
    IReadOnlyList<string> SearchTerms,
    int MaxSources,
    int MaxDiscoveries,
    DateTimeOffset Deadline,
    double MinConfidence,
    bool OptedIn,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastExploredAt,
    long Version);

public sealed record RadarTopicListDto(IReadOnlyList<RadarTopicDto> Topics);

public sealed record RadarTopicResponseDto(RadarTopicDto? Topic);

public sealed record RadarSourceDto(string SourceId, string SourceClass, string Host);

public sealed record RadarSourceListDto(IReadOnlyList<RadarSourceDto> Sources);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateRadarTopicRequest(
    Guid? TopicId,
    string Question,
    IReadOnlyList<string> AllowedSourceClasses,
    IReadOnlyList<string>? AllowedSourceIds,
    IReadOnlyList<string>? SearchTerms,
    int MaxSources,
    int MaxDiscoveries,
    DateTimeOffset Deadline,
    double? MinConfidence,
    bool OptedIn,
    DateTimeOffset? ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateRadarTopicRequest(
    long? ExpectedVersion,
    string Question,
    IReadOnlyList<string> AllowedSourceClasses,
    IReadOnlyList<string>? AllowedSourceIds,
    IReadOnlyList<string>? SearchTerms,
    int MaxSources,
    int MaxDiscoveries,
    DateTimeOffset Deadline,
    double? MinConfidence,
    bool OptedIn,
    DateTimeOffset? ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetRadarOptInRequest(bool? OptedIn, long? ExpectedVersion = null);

internal static class HostRadarEndpoints
{
    private const int MaximumSourceIds = 32;
    private const int MaximumSearchTerms = 16;

    public static void Map(WebApplication app, HostConfiguration configuration, OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/radar/sources",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                var sources = configuration.RadarFeeds
                    .Select((feed, index) => new RadarSourceDto(
                        $"feed-{index}",
                        "web-feed",
                        feed.Host))
                    .ToArray();
                return Results.Ok(new RadarSourceListDto(sources));
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/radar/discoveries",
            async (
                HttpContext context,
                Guid agentId,
                Guid? topicId,
                AgentControlService control,
                PostgresDiscoveryStore discoveries,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (topicId is null || topicId == Guid.Empty)
                {
                    return Results.BadRequest(new ApiError("InvalidRequest", "A valid topicId is required."));
                }

                try
                {
                    IReadOnlyList<Discovery> items = await discoveries.ListAsync(
                        configuration.OwnerUserId,
                        agentId,
                        topicId.Value,
                        cancellationToken);
                    return Results.Ok(new DiscoveryListDto(
                        items.Select(item => new DiscoveryDto(
                            item.DiscoveryId,
                            item.TopicId,
                            item.Url,
                            item.Title,
                            item.ContentHash,
                            item.PublishedAt,
                            item.ObservedAt,
                            item.Confidence,
                            item.SourceClass)).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapGet(
            "/api/agents/{agentId:guid}/radar/topics",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresRadarTopicStore topics,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                try
                {
                    IReadOnlyList<ResearchTopic> items = await topics.ListAsync(
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken);
                    return Results.Ok(new RadarTopicListDto(items.Select(FromTopic).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/radar/topics",
            async (
                HttpContext context,
                Guid agentId,
                CreateRadarTopicRequest request,
                AgentControlService control,
                PostgresRadarTopicStore topics,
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

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.RadarTopicWrite) is { } limited)
                {
                    return limited;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null
                    || request.Question is null
                    || request.AllowedSourceClasses is null
                    || request.AllowedSourceClasses.Any(value => value is null)
                    || !TryNormalizeOptionalList(
                        request.AllowedSourceIds,
                        out IReadOnlyList<string> sourceIds,
                        out _)
                    || !TryNormalizeOptionalList(
                        request.SearchTerms,
                        out IReadOnlyList<string> searchTerms,
                        out _)
                    || !IsValidSourceIds(sourceIds)
                    || !IsValidSearchTerms(searchTerms))
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.create",
                        request?.TopicId?.ToString("D"),
                        "Failed",
                        "InvalidRequest",
                        cancellationToken).ConfigureAwait(false);
                    return Results.BadRequest(new ApiError("InvalidRequest", "The Radar topic is invalid."));
                }

                DateTimeOffset now = clock.GetUtcNow();
                var topic = new ResearchTopic(
                    request.TopicId ?? Guid.NewGuid(),
                    configuration.OwnerUserId,
                    agentId,
                    request.Question,
                    request.AllowedSourceClasses.ToArray(),
                    new ExplorationBudget(
                        request.MaxSources,
                        request.MaxDiscoveries,
                        request.Deadline,
                        request.MinConfidence ?? 0.5),
                    request.OptedIn,
                    request.ExpiresAt,
                    null,
                    sourceIds,
                    searchTerms,
                    1);
                try
                {
                    RadarTopicResult result = await topics.CreateAsync(topic, now, cancellationToken);
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.create",
                        topic.TopicId.ToString("D"),
                        result.Error == RadarTopicError.None ? "Succeeded" : "Failed",
                        result.Error == RadarTopicError.None ? null : result.Error.ToString(),
                        cancellationToken).ConfigureAwait(false);
                    return result.Error switch
                    {
                        RadarTopicError.None when result.Topic is not null =>
                            Results.Ok(new RadarTopicResponseDto(FromTopic(result.Topic))),
                        RadarTopicError.Conflict =>
                            Results.Conflict(new ApiError("Conflict", "The Radar topic already exists.")),
                        _ => Results.BadRequest(new ApiError("InvalidRequest", "The Radar topic is invalid.")),
                    };
                }
                catch (NpgsqlException)
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.create",
                        topic.TopicId.ToString("D"),
                        "Failed",
                        "StoreFailure",
                        cancellationToken).ConfigureAwait(false);
                    return StoreUnavailable();
                }
            });

        app.MapPut(
            "/api/agents/{agentId:guid}/radar/topics/{topicId:guid}",
            async (
                HttpContext context,
                Guid agentId,
                Guid topicId,
                UpdateRadarTopicRequest request,
                AgentControlService control,
                PostgresRadarTopicStore topics,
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

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.RadarTopicWrite) is { } limited)
                {
                    return limited;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (topicId == Guid.Empty
                    || request is null
                    || request.ExpectedVersion is not { } expectedVersion
                    || expectedVersion < 1
                    || request.Question is null
                    || request.AllowedSourceClasses is null
                    || request.AllowedSourceClasses.Any(value => value is null)
                    || !TryNormalizeOptionalList(
                        request.AllowedSourceIds,
                        out IReadOnlyList<string> sourceIds,
                        out _)
                    || !TryNormalizeOptionalList(
                        request.SearchTerms,
                        out IReadOnlyList<string> searchTerms,
                        out _)
                    || !IsValidSourceIds(sourceIds)
                    || !IsValidSearchTerms(searchTerms))
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.update",
                        topicId.ToString("D"),
                        "Failed",
                        "InvalidRequest",
                        cancellationToken).ConfigureAwait(false);
                    return Results.BadRequest(new ApiError("InvalidRequest", "The Radar topic is invalid."));
                }

                DateTimeOffset now = clock.GetUtcNow();
                var topic = new ResearchTopic(
                    topicId,
                    configuration.OwnerUserId,
                    agentId,
                    request.Question,
                    request.AllowedSourceClasses.ToArray(),
                    new ExplorationBudget(
                        request.MaxSources,
                        request.MaxDiscoveries,
                        request.Deadline,
                        request.MinConfidence ?? 0.5),
                    request.OptedIn,
                    request.ExpiresAt,
                    null,
                    sourceIds,
                    searchTerms,
                    expectedVersion);
                try
                {
                    RadarTopicResult result = await topics.UpdateAsync(
                        configuration.OwnerUserId,
                        agentId,
                        topicId,
                        expectedVersion,
                        topic,
                        now,
                        cancellationToken);
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.update",
                        topicId.ToString("D"),
                        result.Error == RadarTopicError.None ? "Succeeded" : "Failed",
                        result.Error == RadarTopicError.None ? null : result.Error.ToString(),
                        cancellationToken).ConfigureAwait(false);
                    return result.Error switch
                    {
                        RadarTopicError.None when result.Topic is not null =>
                            Results.Ok(new RadarTopicResponseDto(FromTopic(result.Topic))),
                        RadarTopicError.NotFound =>
                            Results.NotFound(new ApiError("NotFound", "The Radar topic was not found.")),
                        RadarTopicError.VersionConflict =>
                            Results.Conflict(new ApiError(
                                "VersionConflict",
                                "The Radar topic version does not match expectedVersion.")),
                        _ => Results.BadRequest(new ApiError("InvalidRequest", "The Radar topic is invalid.")),
                    };
                }
                catch (NpgsqlException)
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.update",
                        topicId.ToString("D"),
                        "Failed",
                        "StoreFailure",
                        cancellationToken).ConfigureAwait(false);
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/radar/topics/{topicId:guid}/opted-in",
            async (
                HttpContext context,
                Guid agentId,
                Guid topicId,
                SetRadarOptInRequest request,
                AgentControlService control,
                PostgresRadarTopicStore topics,
                HostAuditRecorder audit,
                HostRateLimiter rateLimiter,
                CancellationToken cancellationToken) =>
            {
                if (await RequireManagementAsync(context, configuration, authService, cancellationToken)
                    .ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.RadarTopicWrite) is { } limited)
                {
                    return limited;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null || request.OptedIn is not { } optedIn || request.ExpectedVersion is < 1)
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.opt_in",
                        topicId.ToString("D"),
                        "Failed",
                        "InvalidRequest",
                        cancellationToken).ConfigureAwait(false);
                    return Results.BadRequest(new ApiError("InvalidRequest", "The Radar request is invalid."));
                }

                try
                {
                    RadarTopicResult result = await topics.SetOptedInAsync(
                        configuration.OwnerUserId,
                        agentId,
                        topicId,
                        optedIn,
                        DateTimeOffset.UtcNow,
                        request.ExpectedVersion,
                        cancellationToken);
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.opt_in",
                        topicId.ToString("D"),
                        result.Error == RadarTopicError.None ? "Succeeded" : "Failed",
                        result.Error == RadarTopicError.None ? null : result.Error.ToString(),
                        cancellationToken).ConfigureAwait(false);
                    return result.Error switch
                    {
                        RadarTopicError.None when result.Topic is not null =>
                            Results.Ok(new RadarTopicResponseDto(FromTopic(result.Topic))),
                        RadarTopicError.NotFound =>
                            Results.NotFound(new ApiError("NotFound", "The Radar topic was not found.")),
                        RadarTopicError.VersionConflict =>
                            Results.Conflict(new ApiError(
                                "VersionConflict",
                                "The Radar topic version does not match expectedVersion.")),
                        _ => Results.BadRequest(new ApiError("InvalidRequest", "The Radar request is invalid.")),
                    };
                }
                catch (NpgsqlException)
                {
                    await RecordTopicAsync(
                        audit,
                        agentId,
                        "radar.topic.opt_in",
                        topicId.ToString("D"),
                        "Failed",
                        "StoreFailure",
                        cancellationToken).ConfigureAwait(false);
                    return StoreUnavailable();
                }
            });
    }

    private static bool TryNormalizeOptionalList(
        IReadOnlyList<string>? values,
        out IReadOnlyList<string> normalized,
        out string error)
    {
        normalized = [];
        error = string.Empty;
        if (values is null)
        {
            return true;
        }

        var result = new List<string>(values.Count);
        foreach (string value in values)
        {
            if (value is null || string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            {
                error = "invalid list value";
                return false;
            }

            string trimmed = value.Trim();
            if (!result.Contains(trimmed, StringComparer.Ordinal))
            {
                result.Add(trimmed);
            }
        }

        normalized = result;
        return true;
    }

    private static bool IsValidSourceIds(IReadOnlyList<string> values) =>
        values.Count <= MaximumSourceIds
        && values.All(value => value.Length <= 128
            && value.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.'));

    private static bool IsValidSearchTerms(IReadOnlyList<string> values) =>
        values.Count <= MaximumSearchTerms
        && values.All(value => value.Length <= 64);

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

    private static RadarTopicDto FromTopic(ResearchTopic topic) =>
        new(
            topic.TopicId,
            topic.Question,
            topic.AllowedSourceClasses.ToArray(),
            (topic.AllowedSourceIds ?? []).ToArray(),
            (topic.SearchTerms ?? []).ToArray(),
            topic.Budget.MaxSources,
            topic.Budget.MaxDiscoveries,
            topic.Budget.Deadline,
            topic.Budget.MinConfidence,
            topic.OptedIn,
            topic.ExpiresAt,
            topic.LastExploredAt,
            topic.Version);

    private static async Task<IResult?> RejectAgentAsync(
        AgentControlService control,
        HostConfiguration configuration,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
            control,
            configuration.OwnerUserId,
            agentId,
            cancellationToken);
        return error is not null || agent is null ? error! : null;
    }

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The Radar store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static Task RecordTopicAsync(
        HostAuditRecorder audit,
        Guid agentId,
        string action,
        string? topicId,
        string outcome,
        string? errorCode,
        CancellationToken cancellationToken) =>
        audit.TryRecordAsync(
            agentId,
            category: "radar",
            action,
            targetKind: "radar_topic",
            targetId: topicId,
            resourcePrefix: null,
            toolClass: null,
            outcome,
            errorCode,
            cancellationToken);
}
