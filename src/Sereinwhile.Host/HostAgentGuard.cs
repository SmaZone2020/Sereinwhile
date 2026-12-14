using Sereinwhile.ControlPlane;

namespace Sereinwhile.Host;

internal static class HostAgentGuard
{
    public static async Task<(AgentSnapshot? Agent, IResult? Error)> RequireAsync(
        AgentControlService control,
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        AgentReadResult agent = await control.GetAgentAsync(ownerUserId, agentId, cancellationToken);
        if (agent.Found && agent.Agent is not null)
        {
            return (agent.Agent, null);
        }

        IResult error = agent.Error == AgentControlError.StoreFailure
            ? Results.Json(
                new ApiError("StoreFailure", "The Agent store is unavailable."),
                statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.NotFound(new ApiError("AgentNotFound", "The Agent was not found."));
        return (null, error);
    }
}
