using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace Sereinwhile.Chat;

/// <summary>
/// Typed chat failures. <see cref="None"/> is the only success value. Failure
/// messages never contain a credential, prompt body, provider URL or raw provider
/// response.
/// </summary>
public enum ChatErrorCode
{
    None = 0,
    InvalidRequest,
    AgentNotFound,
    AgentPaused,
    AgentRevoked,
    ConversationNotFound,
    ConversationRevoked,
    ContextTooLong,
    TurnInProgress,
    IdempotencyConflict,
    ConfigurationUnavailable,
    PolicyDenied,
    BudgetDenied,
    ProviderFailure,
    EmptyResponse,
    Interrupted,
    Cancelled,
    DeadlineExceeded,
    StoreFailure,
    Unexpected,
    ImageNotFound,
}

public enum ChatMessageRole
{
    User = 0,
    Assistant = 1,
}

public enum ChatTurnStatus
{
    Pending = 0,
    Completed = 1,
    Failed = 2,
    Cancelled = 3,
}

/// <summary>
/// One provider-reported source reference. It is rendered only because the
/// provider supplied it; the chat layer never invents a citation.
/// </summary>
public sealed record ChatSourceReference(string Title, string Url, string? Snippet)
{
    public const int MaximumTitleLength = ModelSourceReference.MaximumTitleLength;
    public const int MaximumUrlLength = ModelSourceReference.MaximumUrlLength;
    public const int MaximumSnippetLength = ModelSourceReference.MaximumSnippetLength;

    public static bool TryCreate(
        string? title,
        string? url,
        string? snippet,
        out ChatSourceReference? source)
    {
        source = null;
        if (!ModelSourceReference.TryCreate(title, url, snippet, out ModelSourceReference? validated)
            || validated is null)
        {
            return false;
        }

        source = new ChatSourceReference(validated.Title, validated.Url, validated.Snippet);
        return true;
    }
}

public sealed record ChatUsage(int InputTokens, int OutputTokens)
{
    public long TotalTokens => (long)InputTokens + OutputTokens;
}

public sealed record ConversationRecord(
    string OwnerUserId,
    Guid AgentId,
    Guid ConversationId,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ChatMessageRecord(
    string OwnerUserId,
    Guid AgentId,
    Guid ConversationId,
    Guid MessageId,
    ChatMessageRole Role,
    string Content,
    IReadOnlyList<ChatSourceReference> Sources,
    DateTimeOffset CreatedAt,
    long Sequence)
{
    /// <summary>
    /// Ordered persisted image metadata. Empty for assistant messages and for
    /// user messages without attachments.
    /// </summary>
    public IReadOnlyList<ChatMessageImageReference> Images { get; init; } = [];

    /// <summary>
    /// Decoded image bytes supplied only while staging a new user message write.
    /// Conversation reads return metadata in <see cref="Images"/> and fetch bytes
    /// separately through the owner-scoped image endpoint.
    /// </summary>
    public IReadOnlyList<ChatImagePayload> ImagePayloads { get; init; } = [];
}

public sealed record ChatTurnRecord(
    string OwnerUserId,
    Guid AgentId,
    Guid ConversationId,
    Guid TurnId,
    string IdempotencyKey,
    Guid UserMessageId,
    Guid? AssistantMessageId,
    ChatTurnStatus Status,
    ChatErrorCode Error,
    string? ReservationId,
    bool ReservationRetained,
    int? InputTokens,
    int? OutputTokens,
    long? ActualUnits,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ConversationSummary(
    Guid ConversationId,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int MessageCount,
    ChatTurnStatus? LastTurnStatus,
    ChatErrorCode? LastTurnError);

public sealed record ConversationSnapshot(
    ConversationRecord Conversation,
    IReadOnlyList<ChatMessageRecord> Messages,
    ChatTurnRecord? LastTurn);

public sealed record CreateConversationCommand(
    string OwnerUserId,
    Guid AgentId,
    Guid ConversationId,
    string? Title);

public sealed record CreateConversationResult(
    bool Succeeded,
    ChatErrorCode Error,
    ConversationRecord? Conversation,
    bool WasIdempotent)
{
    public static CreateConversationResult Success(ConversationRecord conversation, bool wasIdempotent) =>
        new(true, ChatErrorCode.None, conversation, wasIdempotent);

    public static CreateConversationResult Failure(ChatErrorCode error) =>
        new(false, error, null, false);
}

public sealed record ConversationListResult(
    bool Succeeded,
    ChatErrorCode Error,
    IReadOnlyList<ConversationSummary> Conversations)
{
    public static ConversationListResult Success(IReadOnlyList<ConversationSummary> conversations) =>
        new(true, ChatErrorCode.None, conversations);

    public static ConversationListResult Failure(ChatErrorCode error) =>
        new(false, error, []);
}

public sealed record ConversationReadResult(
    bool Found,
    ChatErrorCode Error,
    ConversationSnapshot? Snapshot)
{
    public static ConversationReadResult Success(ConversationSnapshot snapshot) =>
        new(true, ChatErrorCode.None, snapshot);

    public static ConversationReadResult Missing() =>
        new(false, ChatErrorCode.ConversationNotFound, null);

    public static ConversationReadResult Failure(ChatErrorCode error) =>
        new(false, error, null);
}

/// <summary>
/// One user turn. The owner is resolved by the trusted host boundary, never by the
/// browser. The conversation determines the Agent, so a stale or cross-Agent
/// conversation cannot redirect execution.
/// </summary>
public sealed record SendMessageCommand(
    string OwnerUserId,
    Guid ConversationId,
    Guid MessageId,
    string Text,
    string IdempotencyKey,
    TimeSpan Deadline,
    int MaxOutputTokens,
    IReadOnlyList<ModelImage>? Images = null,
    string? ReasoningEffort = null);

public sealed record ChatModelOptions(
    string? ReasoningEffort = null,
    IReadOnlyList<string>? EffortOptions = null);

public sealed record ChatImageReadResult(
    bool Found,
    ChatErrorCode Error,
    ChatMessageImageData? Image)
{
    public static ChatImageReadResult Success(ChatMessageImageData image) =>
        new(true, ChatErrorCode.None, image);

    public static ChatImageReadResult Missing() =>
        new(false, ChatErrorCode.ImageNotFound, null);

    public static ChatImageReadResult Failure(ChatErrorCode error) =>
        new(false, error, null);
}

public abstract record ChatStreamEvent;

public sealed record ChatAccepted(ChatMessageRecord UserMessage) : ChatStreamEvent;

public sealed record ChatExecutionStarted(
    string ReservationId,
    string GrantId,
    long ReservedUnits) : ChatStreamEvent;

public sealed record ChatDelta(string Text) : ChatStreamEvent;

public sealed record ChatSource(ChatSourceReference Source) : ChatStreamEvent;

public sealed record ChatCompleted(
    ChatMessageRecord AssistantMessage,
    ChatUsage Usage,
    long ActualUnits,
    long ReleasedUnits) : ChatStreamEvent;

public sealed record ChatFailed(ChatFailure Failure) : ChatStreamEvent;

/// <summary>
/// Terminal chat failure. <see cref="UserMessagePersisted"/> reports whether the
/// user input committed before the failure, so the client can keep or restore the
/// draft. <see cref="ReservationRetained"/> reports whether budget remains held
/// for an ambiguous provider outcome.
/// </summary>
public sealed record ChatFailure(
    ChatErrorCode Code,
    string Message,
    bool UserMessagePersisted = false,
    string? ReservationId = null,
    bool ReservationRetained = false,
    string? AgentError = null,
    string? PolicyError = null,
    string? ProviderError = null);

public sealed record ChatBudgetView(
    BudgetCategory Category,
    long LimitUnits,
    long SettledActualUnits,
    long ReservedUnits,
    long AvailableUnits,
    long Version);

public sealed record ChatGrantView(
    string Capability,
    string Operation,
    DateTimeOffset ExpiresAt,
    bool Revoked);

public sealed record ChatAgentView(
    Guid AgentId,
    string Name,
    string Status,
    string Provider,
    string Model,
    IReadOnlyList<ChatGrantView> Grants);

public sealed record ChatAgentListResult(
    bool Succeeded,
    ChatErrorCode Error,
    IReadOnlyList<ChatAgentView> Agents)
{
    public static ChatAgentListResult Success(IReadOnlyList<ChatAgentView> agents) =>
        new(true, ChatErrorCode.None, agents);

    public static ChatAgentListResult Failure(ChatErrorCode error) =>
        new(false, error, []);
}

public sealed record ChatBudgetResult(
    bool Succeeded,
    ChatErrorCode Error,
    ChatBudgetView? Budget)
{
    public static ChatBudgetResult Success(ChatBudgetView budget) =>
        new(true, ChatErrorCode.None, budget);

    public static ChatBudgetResult Missing() =>
        new(true, ChatErrorCode.None, null);

    public static ChatBudgetResult Failure(ChatErrorCode error) =>
        new(false, error, null);
}

/// <summary>
/// Host configuration that shapes the authorization request. It is never supplied
/// by the browser.
/// </summary>
public sealed record ChatAuthorizationOptions(
    string Capability,
    string Operation,
    string Purpose,
    string ScopeId,
    BudgetCategory BudgetCategory,
    int PolicyVersion);

public sealed class ChatStoreException : Exception
{
    public ChatStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
