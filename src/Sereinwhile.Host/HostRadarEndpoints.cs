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
                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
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
                    return Results.Json(
                        new ApiError("StoreFailure", "The Radar store is unavailable."),
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });
    }
}
