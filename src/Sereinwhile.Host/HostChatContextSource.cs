using Npgsql;
using Sereinwhile.Chat;
using Sereinwhile.Memory;

namespace Sereinwhile.Host;

/// <summary>
/// Supplies bounded lexical memory context to a chat turn. It is owner/Agent
/// scoped, local-only, has a short timeout and logs neither the query nor the
/// fact values. A memory outage degrades to no context rather than failing chat.
/// </summary>
public sealed class HostChatContextSource : IChatContextSource
{
    private static readonly TimeSpan RetrievalTimeout = TimeSpan.FromSeconds(2);
    private readonly IMemoryStore _memory;
    private readonly MemoryRetriever _retriever;
    private readonly ILogger<HostChatContextSource> _logger;

    public HostChatContextSource(
        IMemoryStore memory,
        MemoryRetriever retriever,
        ILogger<HostChatContextSource> logger)
    {
        _memory = memory;
        _retriever = retriever;
        _logger = logger;
    }

    public async ValueTask<IReadOnlyList<ChatContextItem>> ReadAsync(
        string ownerUserId,
        Guid agentId,
        string query,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<ChatContextItem>();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RetrievalTimeout);
        try
        {
            MemoryRetrievalResult result = await _retriever.RetrieveAsync(
                _memory,
                new MemoryRetrievalRequest(
                    ownerUserId,
                    agentId,
                    at,
                    Query: query,
                    MaxResults: 6,
                    MaxCharacters: 4_000),
                timeout.Token).ConfigureAwait(false);
            if (result.Error != MemoryError.None)
            {
                return Array.Empty<ChatContextItem>();
            }

            return result.Hits
                .Select(hit => new ChatContextItem(
                    "memory",
                    $"{hit.Fact.Subject} {hit.Fact.Predicate}: {hit.Fact.Value}"))
                .ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Memory context retrieval timed out; continuing without memory context.");
            return Array.Empty<ChatContextItem>();
        }
        catch (NpgsqlException)
        {
            _logger.LogWarning("Memory context storage is unavailable; continuing without memory context.");
            return Array.Empty<ChatContextItem>();
        }
    }
}
