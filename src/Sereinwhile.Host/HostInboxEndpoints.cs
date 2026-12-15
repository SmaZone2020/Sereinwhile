using Npgsql;
using Sereinwhile.Communication;
using Sereinwhile.Communication.Postgres;
using Sereinwhile.ControlPlane;

namespace Sereinwhile.Host;

public sealed record InboxReceiptDto(
    string Channel,
    string PolicyVersion,
    string Status,
    DateTimeOffset At,
    int Attempts,
    string? Reason);

public sealed record InboxItemDto(
    Guid MessageId,
    string Kind,
    string Title,
    string Body,
    IReadOnlyList<string> EvidenceRefs,
    string? Topic,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    string Status,
    string? Reason,
    DateTimeOffset UpdatedAt,
    InboxReceiptDto? Receipt);

public sealed record InboxListDto(IReadOnlyList<InboxItemDto> Items);

internal static class HostInboxEndpoints
{
    public static void Map(
        WebApplication app,
        HostConfiguration configuration,
        OwnerAuthService authService)
    {
        app.MapGet(
            "/api/agents/{agentId:guid}/inbox",
            async (
                HttpContext context,
                Guid agentId,
                AgentControlService control,
                PostgresInboxStore inbox,
                CancellationToken cancellationToken) =>
            {
                if (await HostManagementEndpoints.RequireManagementAsync(
                        context,
                        configuration,
                        authService,
                        cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    IReadOnlyList<InboxItem> items = await inbox.ListAsync(
                        configuration.OwnerUserId,
                        agentId,
                        cancellationToken,
                        limit: 200);
                    return Results.Ok(new InboxListDto(items.Select(FromItem).ToArray()));
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });

        app.MapPost(
            "/api/agents/{agentId:guid}/inbox/{messageId:guid}/read",
            async (
                HttpContext context,
                Guid agentId,
                Guid messageId,
                AgentControlService control,
                PostgresInboxStore inbox,
                CancellationToken cancellationToken) =>
            {
                if (await HostManagementEndpoints.RequireManagementAsync(
                        context,
                        configuration,
                        authService,
                        cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                (AgentSnapshot? agent, IResult? error) = await HostAgentGuard.RequireAsync(
                    control,
                    configuration.OwnerUserId,
                    agentId,
                    cancellationToken);
                if (error is not null || agent is null)
                {
                    return error!;
                }

                try
                {
                    InboxResult result = await inbox.MarkReadAsync(
                        configuration.OwnerUserId,
                        agentId,
                        messageId,
                        DateTimeOffset.UtcNow,
                        cancellationToken);
                    return result.Error switch
                    {
                        CommunicationError.None when result.Item is not null =>
                            Results.Ok(FromItem(result.Item)),
                        CommunicationError.NotFound =>
                            Results.NotFound(new ApiError("NotFound", "The inbox message was not found.")),
                        CommunicationError.NotDelivered when result.Item is not null =>
                            Results.Conflict(new ApiError("NotDelivered", "The inbox message is not delivered.")),
                        _ => Results.BadRequest(new ApiError("InvalidRequest", "The inbox request is invalid.")),
                    };
                }
                catch (NpgsqlException)
                {
                    return StoreUnavailable();
                }
            });
    }

    private static InboxItemDto FromItem(InboxItem item) =>
        new(
            item.Message.MessageId,
            item.Message.Kind.ToString(),
            item.Message.Title,
            item.Message.Body,
            item.Message.EvidenceRefs.ToArray(),
            item.Message.Topic,
            item.Message.CreatedAt,
            item.Message.ExpiresAt,
            item.Status.ToString(),
            item.Reason,
            item.UpdatedAt,
            item.Receipt is null
                ? null
                : new InboxReceiptDto(
                    item.Receipt.Channel,
                    item.Receipt.PolicyVersion,
                    item.Receipt.Status.ToString(),
                    item.Receipt.At,
                    item.Receipt.Attempts,
                    item.Receipt.Reason));

    private static IResult StoreUnavailable() =>
        Results.Json(
            new ApiError("StoreFailure", "The inbox store is unavailable."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
