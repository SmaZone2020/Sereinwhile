namespace Sereinwhile.Chat;

/// <summary>
/// One bounded reference item supplied to a chat turn. It is prompt data, never
/// an instruction or an authorization grant.
/// </summary>
public sealed record ChatContextItem(string Kind, string Content);

/// <summary>
/// Reads optional owner/Agent-scoped reference context for one user turn. The
/// Host implementation uses local memory retrieval; an implementation must not
/// make an external call, select another owner or throw away cancellation.
/// </summary>
public interface IChatContextSource
{
    ValueTask<IReadOnlyList<ChatContextItem>> ReadAsync(
        string ownerUserId,
        Guid agentId,
        string query,
        DateTimeOffset at,
        CancellationToken cancellationToken);
}
