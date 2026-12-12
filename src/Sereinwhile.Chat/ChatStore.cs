namespace Sereinwhile.Chat;

public enum BeginTurnOutcome
{
    Started = 0,
    ReplayCompleted = 1,
    Conflict = 2,
    ConversationNotFound = 3,
    AgentMismatch = 4,
    TurnInProgress = 5,
}

/// <summary>
/// Result of atomically persisting one user message and its pending turn. A replay
/// of a completed turn returns the stored user and assistant messages without
/// starting provider work. A pending or failed turn with the same key is a
/// conflict because reusing it could double-charge the budget.
/// </summary>
public sealed record BeginTurnResult(
    BeginTurnOutcome Outcome,
    ChatTurnRecord? Turn,
    ChatMessageRecord? UserMessage,
    ChatMessageRecord? AssistantMessage,
    ChatErrorCode Error,
    bool PayloadMatches = false);

/// <summary>
/// Owner-scoped conversation and message persistence. Every read and write is
/// filtered by the owner and Agent, and a cross-owner lookup is reported as not
/// found so existence is not disclosed. User input commits before provider work;
/// assistant output commits only after a complete validated stream.
/// </summary>
public interface IChatStore
{
    Task<ConversationRecord?> ReadConversationAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    Task<CreateConversationResult> CreateConversationAsync(
        ConversationRecord conversation,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatMessageRecord>> ReadMessagesAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<ChatTurnRecord?> ReadTurnByKeyAsync(
        string ownerUserId,
        Guid conversationId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<ChatTurnRecord?> ReadLatestTurnAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<BeginTurnResult> BeginTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord userMessage,
        CancellationToken cancellationToken = default);

    Task<ChatMessageRecord> CompleteTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default);

    Task FailTurnAsync(
        ChatTurnRecord turn,
        ChatTurnStatus status,
        ChatErrorCode error,
        string? reservationId,
        bool reservationRetained,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the durable reservation id on a pending turn as soon as execution
    /// starts. This preserves the chat-to-budget linkage if the process stops
    /// before a terminal event, so stale-turn recovery can report the held
    /// reservation instead of losing it.
    /// </summary>
    Task RecordReservationAsync(
        ChatTurnRecord turn,
        string reservationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks turns left pending by a process that stopped before a terminal event
    /// as interrupted. Budget is never released here: an ambiguous provider
    /// outcome keeps its reservation held for reconciliation.
    /// </summary>
    Task<int> FailStaleTurnsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default);
}
