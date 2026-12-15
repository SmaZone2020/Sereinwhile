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
    int MaxSources,
    int MaxDiscoveries,
    DateTimeOffset Deadline,
    double MinConfidence,
    bool OptedIn,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastExploredAt);

public sealed record RadarTopicListDto(IReadOnlyList<RadarTopicDto> Topics);

public sealed record RadarTopicResponseDto(RadarTopicDto? Topic);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateRadarTopicRequest(
    Guid? TopicId,
    string Question,
    IReadOnlyList<string> AllowedSourceClasses,
    int MaxSources,
    int MaxDiscoveries,
    DateTimeOffset Deadline,
    double? MinConfidence,
    bool OptedIn,
    DateTimeOffset? ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetRadarOptInRequest(bool OptedIn);

internal static class HostRadarEndpoints
{
    public static void Map(WebApplication app, HostConfiguration configuration)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/radar/discoveries",
            async (
                Guid agentId,
                Guid? topicId,
                AgentControlService control,
                PostgresDiscoveryStore discoveries,
                CancellationToken cancellationToken) =>
            {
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
                Guid agentId,
                AgentControlService control,
                PostgresRadarTopicStore topics,
                CancellationToken cancellationToken) =>
            {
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
                CancellationToken cancellationToken) =>
            {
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
                    || request.AllowedSourceClasses.Any(value => value is null))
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

                DateTimeOffset now = DateTimeOffset.UtcNow;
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
                    request.ExpiresAt);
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
                if (HostRateLimitHttp.Check(context, rateLimiter, HostRateLimiter.RadarTopicWrite) is { } limited)
                {
                    return limited;
                }

                if (await RejectAgentAsync(control, configuration, agentId, cancellationToken) is { } agentError)
                {
                    return agentError;
                }

                if (request is null)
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
                        request.OptedIn,
                        DateTimeOffset.UtcNow,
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

    private static RadarTopicDto FromTopic(ResearchTopic topic) =>
        new(
            topic.TopicId,
            topic.Question,
            topic.AllowedSourceClasses.ToArray(),
            topic.Budget.MaxSources,
            topic.Budget.MaxDiscoveries,
            topic.Budget.Deadline,
            topic.Budget.MinConfidence,
            topic.OptedIn,
            topic.ExpiresAt,
            topic.LastExploredAt);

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
