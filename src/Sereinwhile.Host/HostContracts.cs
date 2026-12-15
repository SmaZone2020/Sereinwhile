using System.Text.Json.Serialization;
using Sereinwhile.Chat;

namespace Sereinwhile.Host;

public sealed record SourceDto(string Title, string Url, string? Snippet);

public sealed record MessageImageDto(
    Guid ImageId,
    string MediaType,
    int ByteLength);

public sealed record MessageDto(
    Guid MessageId,
    string Role,
    string Content,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SourceDto> Sources,
    IReadOnlyList<MessageImageDto> Images);

public sealed record ChatCapabilitiesDto(
    bool ImageInputEnabled,
    int MaxImagesPerMessage,
    int MaxImageBytes,
    IReadOnlyList<string> AllowedImageMediaTypes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? DefaultReasoningEffort,
    IReadOnlyList<string> EffortOptions);

public sealed record TurnDto(
    Guid TurnId,
    string Status,
    string Error,
    bool ReservationRetained,
    string? ReservationId,
    int? InputTokens,
    int? OutputTokens,
    long? ActualUnits);

public sealed record ConversationSummaryDto(
    Guid ConversationId,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int MessageCount,
    string? LastTurnStatus,
    string? LastTurnError);

public sealed record ConversationDto(
    Guid ConversationId,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MessageDto> Messages,
    TurnDto? LastTurn);

public sealed record GrantDto(
    string Capability,
    string Operation,
    DateTimeOffset ExpiresAt,
    bool Revoked);

public sealed record AgentDto(
    Guid AgentId,
    string Name,
    string Status,
    string Provider,
    string Model,
    IReadOnlyList<GrantDto> Grants);

public sealed record RosterDto(IReadOnlyList<AgentDto> Agents);

public sealed record BudgetDto(
    string Category,
    long LimitUnits,
    long SettledActualUnits,
    long ReservedUnits,
    long AvailableUnits,
    long Version);

public sealed record BudgetResponseDto(BudgetDto? Budget);

public sealed record HostDto(string Mode, string Authentication, string Boundary);

public sealed record ApiError(string Error, string Message);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateConversationRequest(Guid ConversationId, string? Title);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChatImageInput(string MediaType, string Base64Data);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SendMessageRequest(
    Guid MessageId,
    string Text,
    string IdempotencyKey,
    IReadOnlyList<ChatImageInput>? Images = null,
    string? ReasoningEffort = null);

public sealed record UsageDto(int InputTokens, int OutputTokens, long TotalTokens);

public sealed record FailureDto(
    string Code,
    string Message,
    bool UserMessagePersisted,
    string? ReservationId,
    bool ReservationRetained,
    string? AgentError,
    string? PolicyError,
    string? ProviderError);

public sealed record ChatEventDto(
    string Type,
    MessageDto? UserMessage = null,
    string? ReservationId = null,
    string? GrantId = null,
    long? ReservedUnits = null,
    string? Text = null,
    SourceDto? Source = null,
    MessageDto? Message = null,
    UsageDto? Usage = null,
    long? ActualUnits = null,
    long? ReleasedUnits = null,
    FailureDto? Failure = null)
{
    public static ChatEventDto From(ChatStreamEvent streamEvent) => streamEvent switch
    {
        ChatAccepted accepted => new ChatEventDto(
            "accepted",
            UserMessage: DtoMapper.FromMessage(accepted.UserMessage)),
        ChatExecutionStarted started => new ChatEventDto(
            "started",
            ReservationId: started.ReservationId,
            GrantId: started.GrantId,
            ReservedUnits: started.ReservedUnits),
        ChatDelta delta => new ChatEventDto("delta", Text: delta.Text),
        ChatSource source => new ChatEventDto(
            "source",
            Source: DtoMapper.FromSource(source.Source)),
        ChatCompleted completed => new ChatEventDto(
            "completed",
            Message: DtoMapper.FromMessage(completed.AssistantMessage),
            Usage: new UsageDto(
                completed.Usage.InputTokens,
                completed.Usage.OutputTokens,
                completed.Usage.TotalTokens),
            ActualUnits: completed.ActualUnits,
            ReleasedUnits: completed.ReleasedUnits),
        ChatFailed failed => new ChatEventDto(
            "failed",
            Failure: new FailureDto(
                failed.Failure.Code.ToString(),
                failed.Failure.Message,
                failed.Failure.UserMessagePersisted,
                failed.Failure.ReservationId,
                failed.Failure.ReservationRetained,
                failed.Failure.AgentError,
                failed.Failure.PolicyError,
                failed.Failure.ProviderError)),
        _ => throw new InvalidOperationException("Unknown chat event type."),
    };
}

public static class DtoMapper
{
    public static SourceDto FromSource(ChatSourceReference source) =>
        new(source.Title, source.Url, source.Snippet);

    public static MessageDto FromMessage(ChatMessageRecord message) =>
        new(
            message.MessageId,
            message.Role == ChatMessageRole.User ? "user" : "assistant",
            message.Content,
            message.CreatedAt,
            message.Sources.Select(FromSource).ToArray(),
            message.Images
                .Select(image => new MessageImageDto(image.ImageId, image.MediaType, image.ByteLength))
                .ToArray());

    public static TurnDto FromTurn(ChatTurnRecord turn) =>
        new(
            turn.TurnId,
            turn.Status.ToString(),
            turn.Error.ToString(),
            turn.ReservationRetained,
            turn.ReservationId,
            turn.InputTokens,
            turn.OutputTokens,
            turn.ActualUnits);

    public static ConversationSummaryDto FromSummary(ConversationSummary summary) =>
        new(
            summary.ConversationId,
            summary.AgentId,
            summary.Title,
            summary.CreatedAt,
            summary.UpdatedAt,
            summary.MessageCount,
            summary.LastTurnStatus?.ToString(),
            summary.LastTurnError?.ToString());

    public static ConversationDto FromSnapshot(ConversationSnapshot snapshot) =>
        new(
            snapshot.Conversation.ConversationId,
            snapshot.Conversation.AgentId,
            snapshot.Conversation.Title,
            snapshot.Conversation.CreatedAt,
            snapshot.Conversation.UpdatedAt,
            snapshot.Messages.Select(FromMessage).ToArray(),
            snapshot.LastTurn is null ? null : FromTurn(snapshot.LastTurn));

    public static AgentDto FromAgent(ChatAgentView agent) =>
        new(
            agent.AgentId,
            agent.Name,
            agent.Status,
            agent.Provider,
            agent.Model,
            agent.Grants
                .Select(grant => new GrantDto(
                    grant.Capability,
                    grant.Operation,
                    grant.ExpiresAt,
                    grant.Revoked))
                .ToArray());

    public static BudgetDto FromBudget(ChatBudgetView budget) =>
        new(
            budget.Category.ToString(),
            budget.LimitUnits,
            budget.SettledActualUnits,
            budget.ReservedUnits,
            budget.AvailableUnits,
            budget.Version);
}
