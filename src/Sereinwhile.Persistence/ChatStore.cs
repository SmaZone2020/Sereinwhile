using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sereinwhile.Chat;

namespace Sereinwhile.Persistence;

/// <summary>
/// EF Core PostgreSQL adapter for owner-scoped conversations, messages and turns.
/// Every operation uses its own transaction. User input and the pending turn commit
/// before provider work; assistant output and the completed turn commit only after
/// a validated stream. A cross-owner or cross-Agent lookup is reported as not
/// found. No prompt body, credential or provider endpoint is ever logged.
/// </summary>
public sealed class ChatStore : IChatStore
{
    private readonly DbContextOptions<AgentControlDbContext> _options;

    public ChatStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        _options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(connectionString)
            .Options;
    }

    public Task<ConversationRecord?> ReadConversationAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            ConversationRow? row = await context.Conversations
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    conversation => conversation.OwnerUserId == ownerUserId
                        && conversation.ConversationId == conversationId,
                    cancellationToken);
            return row is null ? null : MapConversation(row);
        }, cancellationToken);

    public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            List<ConversationRow> rows = await context.Conversations
                .AsNoTracking()
                .Where(conversation => conversation.OwnerUserId == ownerUserId
                    && conversation.AgentId == agentId)
                .OrderByDescending(conversation => conversation.UpdatedAt)
                .ThenByDescending(conversation => conversation.ConversationId)
                .ToListAsync(cancellationToken);
            if (rows.Count == 0)
            {
                return (IReadOnlyList<ConversationSummary>)[];
            }

            Guid[] ids = rows.Select(row => row.ConversationId).ToArray();
            Dictionary<Guid, int> counts = await context.ChatMessages
                .AsNoTracking()
                .Where(message => message.OwnerUserId == ownerUserId
                    && message.AgentId == agentId
                    && ids.Contains(message.ConversationId))
                .GroupBy(message => message.ConversationId)
                .Select(group => new { ConversationId = group.Key, Count = group.Count() })
                .ToDictionaryAsync(item => item.ConversationId, item => item.Count, cancellationToken);
            List<ChatTurnRow> turns = await context.ChatTurns
                .AsNoTracking()
                .Where(turn => turn.OwnerUserId == ownerUserId
                    && turn.AgentId == agentId
                    && ids.Contains(turn.ConversationId))
                .ToListAsync(cancellationToken);
            Dictionary<Guid, ChatTurnRow> latest = turns
                .GroupBy(turn => turn.ConversationId)
                .ToDictionary(
                    group => group.Key,
                    group => group.OrderByDescending(turn => turn.CreatedAt).First());

            var summaries = new List<ConversationSummary>(rows.Count);
            foreach (ConversationRow row in rows)
            {
                counts.TryGetValue(row.ConversationId, out int count);
                latest.TryGetValue(row.ConversationId, out ChatTurnRow? turn);
                summaries.Add(new ConversationSummary(
                    row.ConversationId,
                    row.AgentId,
                    row.Title,
                    row.CreatedAt,
                    row.UpdatedAt,
                    count,
                    turn is null ? null : ParseStatus(turn.Status),
                    turn is null ? null : ParseError(turn.Error)));
            }

            return summaries;
        }, cancellationToken);

    public Task<CreateConversationResult> CreateConversationAsync(
        ConversationRecord conversation,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync(async context =>
        {
            int inserted = await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO sereinwhile.conversation
                    (owner_user_id, agent_id, conversation_id, title, created_at, updated_at)
                VALUES
                    ({conversation.OwnerUserId}, {conversation.AgentId}, {conversation.ConversationId},
                     {conversation.Title}, {conversation.CreatedAt}, {conversation.UpdatedAt})
                ON CONFLICT (owner_user_id, conversation_id) DO NOTHING
                """,
                cancellationToken);

            ConversationRow? existing = await context.Conversations
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.OwnerUserId == conversation.OwnerUserId
                        && row.ConversationId == conversation.ConversationId,
                    cancellationToken);
            if (existing is null)
            {
                return CreateConversationResult.Failure(ChatErrorCode.StoreFailure);
            }

            if (existing.AgentId != conversation.AgentId)
            {
                return CreateConversationResult.Failure(ChatErrorCode.IdempotencyConflict);
            }

            return inserted == 1
                ? CreateConversationResult.Success(MapConversation(existing), false)
                : CreateConversationResult.Success(MapConversation(existing), true);
        }, cancellationToken);

    public Task<IReadOnlyList<ChatMessageRecord>> ReadMessagesAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            List<ChatMessageRow> rows = await context.ChatMessages
                .AsNoTracking()
                .Include(message => message.Sources)
                .Where(message => message.OwnerUserId == ownerUserId
                    && message.AgentId == agentId
                    && message.ConversationId == conversationId)
                .OrderBy(message => message.Sequence)
                .ToListAsync(cancellationToken);
            Dictionary<Guid, IReadOnlyList<ChatMessageImageReference>> images =
                await ReadImagesAsync(
                    context,
                    ownerUserId,
                    agentId,
                    conversationId,
                    messageId: null,
                    cancellationToken).ConfigureAwait(false);
            return (IReadOnlyList<ChatMessageRecord>)rows
                .Select(row => MapMessage(
                    row,
                    images.TryGetValue(row.MessageId, out IReadOnlyList<ChatMessageImageReference>? found)
                        ? found
                        : []))
                .ToArray();
        }, cancellationToken);

    public Task<ChatMessageImageData?> ReadMessageImageAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        Guid messageId,
        Guid imageId,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using DbCommand command = CreateCommand(context);
            command.CommandText =
                """
                SELECT image.image_id, image.media_type, image.data
                FROM sereinwhile.chat_message_image AS image
                INNER JOIN sereinwhile.chat_message AS message
                    ON message.owner_user_id = image.owner_user_id
                    AND message.agent_id = image.agent_id
                    AND message.conversation_id = image.conversation_id
                    AND message.message_id = image.message_id
                WHERE image.owner_user_id = @owner
                  AND image.agent_id = @agent
                  AND image.conversation_id = @conversation
                  AND image.message_id = @message
                  AND image.image_id = @image
                """;
            AddParameter(command, "owner", ownerUserId);
            AddParameter(command, "agent", agentId);
            AddParameter(command, "conversation", conversationId);
            AddParameter(command, "message", messageId);
            AddParameter(command, "image", imageId);
            await using DbDataReader reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new ChatMessageImageData(
                reader.GetGuid(0),
                reader.GetString(1),
                (byte[])reader.GetValue(2));
        }, cancellationToken);

    public Task<ChatTurnRecord?> ReadTurnByKeyAsync(
        string ownerUserId,
        Guid conversationId,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            ChatTurnRow? row = await context.ChatTurns
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    turn => turn.OwnerUserId == ownerUserId
                        && turn.ConversationId == conversationId
                        && turn.IdempotencyKey == idempotencyKey,
                    cancellationToken);
            return row is null ? null : MapTurn(row);
        }, cancellationToken);

    public Task<ChatTurnRecord?> ReadLatestTurnAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        RunAsync(async context =>
        {
            ChatTurnRow? row = await context.ChatTurns
                .AsNoTracking()
                .Where(turn => turn.OwnerUserId == ownerUserId
                    && turn.ConversationId == conversationId)
                .OrderByDescending(turn => turn.CreatedAt)
                .ThenByDescending(turn => turn.TurnId)
                .FirstOrDefaultAsync(cancellationToken);
            return row is null ? null : MapTurn(row);
        }, cancellationToken);

    public Task<BeginTurnResult> BeginTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord userMessage,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync(async context =>
        {
            ConversationRow? conversation = await context.Conversations
                .SingleOrDefaultAsync(
                    row => row.OwnerUserId == turn.OwnerUserId
                        && row.ConversationId == turn.ConversationId,
                    cancellationToken);
            if (conversation is null)
            {
                return new BeginTurnResult(
                    BeginTurnOutcome.ConversationNotFound,
                    null,
                    null,
                    null,
                    ChatErrorCode.ConversationNotFound);
            }

            if (conversation.AgentId != turn.AgentId
                || userMessage.AgentId != turn.AgentId
                || userMessage.OwnerUserId != turn.OwnerUserId
                || userMessage.ConversationId != turn.ConversationId)
            {
                return new BeginTurnResult(
                    BeginTurnOutcome.AgentMismatch,
                    null,
                    null,
                    null,
                    ChatErrorCode.ConversationNotFound);
            }

            // Serialize every turn start per conversation inside the existing
            // transaction. The lock is taken before the idempotency lookup so a
            // same-key request that raced another commit cannot fall through to
            // the unique index and surface as a store failure. The partial
            // unique index remains the durable defense.
            string conversationLock = $"{turn.OwnerUserId}:{turn.ConversationId:N}";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT pg_advisory_xact_lock(hashtextextended({conversationLock}, 0))
                """,
                cancellationToken);

            ChatTurnRow? existing = await context.ChatTurns
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.OwnerUserId == turn.OwnerUserId
                        && row.ConversationId == turn.ConversationId
                        && row.IdempotencyKey == turn.IdempotencyKey,
                    cancellationToken);
            if (existing is not null)
            {
                ChatMessageRow? existingUser = await context.ChatMessages
                    .AsNoTracking()
                    .Include(message => message.Sources)
                    .SingleOrDefaultAsync(
                        message => message.OwnerUserId == existing.OwnerUserId
                            && message.AgentId == existing.AgentId
                            && message.ConversationId == existing.ConversationId
                            && message.MessageId == existing.UserMessageId,
                        cancellationToken);
                IReadOnlyList<ChatMessageImageReference> existingUserImages = existingUser is null
                    ? []
                    : (await ReadImagesAsync(
                        context,
                        existing.OwnerUserId,
                        existing.AgentId,
                        existing.ConversationId,
                        existing.UserMessageId,
                        cancellationToken).ConfigureAwait(false))
                        .TryGetValue(existing.UserMessageId, out IReadOnlyList<ChatMessageImageReference>? foundImages)
                            ? foundImages
                            : [];
                ChatMessageRow? existingAssistant = existing.AssistantMessageId is null
                    ? null
                    : await context.ChatMessages
                        .AsNoTracking()
                        .Include(message => message.Sources)
                        .SingleOrDefaultAsync(
                            message => message.OwnerUserId == existing.OwnerUserId
                                && message.AgentId == existing.AgentId
                                && message.ConversationId == existing.ConversationId
                                && message.MessageId == existing.AssistantMessageId.Value,
                            cancellationToken);
                ChatMessageRecord? existingUserRecord = existingUser is null
                    ? null
                    : MapMessage(existingUser, existingUserImages);
                ChatMessageRecord? existingAssistantRecord = existingAssistant is null
                    ? null
                    : MapMessage(existingAssistant);
                if (existingUser is null
                    || !string.Equals(existingUser.Content, userMessage.Content, StringComparison.Ordinal)
                    || !ChatImage.ImagesMatch(existingUserImages, userMessage.Images))
                {
                    return new BeginTurnResult(
                        BeginTurnOutcome.Conflict,
                        MapTurn(existing),
                        existingUserRecord,
                        existingAssistantRecord,
                        ChatErrorCode.IdempotencyConflict);
                }

                ChatTurnRecord existingTurn = MapTurn(existing);
                return existing.Status == ChatTurnStatus.Completed.ToString()
                    ? new BeginTurnResult(
                        BeginTurnOutcome.ReplayCompleted,
                        existingTurn,
                        existingUserRecord,
                        existingAssistantRecord,
                        ChatErrorCode.None,
                        PayloadMatches: true)
                    : new BeginTurnResult(
                        BeginTurnOutcome.Conflict,
                        existingTurn,
                        existingUserRecord,
                        existingAssistantRecord,
                        ChatErrorCode.IdempotencyConflict,
                        PayloadMatches: true);
            }

            bool pending = await context.ChatTurns
                .AsNoTracking()
                .AnyAsync(
                    candidate => candidate.OwnerUserId == turn.OwnerUserId
                        && candidate.ConversationId == turn.ConversationId
                        && candidate.Status == ChatTurnStatus.Pending.ToString(),
                    cancellationToken);
            if (pending)
            {
                return new BeginTurnResult(
                    BeginTurnOutcome.TurnInProgress,
                    null,
                    null,
                    null,
                    ChatErrorCode.TurnInProgress);
            }

            ValidateMessageImages(userMessage, allowPayloads: true);
            var messageRow = new ChatMessageRow
            {
                OwnerUserId = userMessage.OwnerUserId,
                AgentId = userMessage.AgentId,
                ConversationId = userMessage.ConversationId,
                MessageId = userMessage.MessageId,
                Role = userMessage.Role.ToString(),
                Content = userMessage.Content,
                CreatedAt = userMessage.CreatedAt,
            };
            context.ChatMessages.Add(messageRow);
            await context.SaveChangesAsync(cancellationToken);

            for (int ordinal = 0; ordinal < userMessage.ImagePayloads.Count; ordinal++)
            {
                ChatImagePayload payload = userMessage.ImagePayloads[ordinal];
                ChatMessageImageReference reference = userMessage.Images[ordinal];
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO sereinwhile.chat_message_image
                        (owner_user_id, agent_id, conversation_id, message_id,
                         image_id, ordinal, media_type, byte_length, sha256, data)
                    VALUES
                        ({userMessage.OwnerUserId}, {userMessage.AgentId}, {userMessage.ConversationId},
                         {userMessage.MessageId}, {reference.ImageId}, {ordinal}, {reference.MediaType},
                         {reference.ByteLength}, {reference.Sha256}, {payload.Data})
                    """,
                    cancellationToken);
            }

            var turnRow = new ChatTurnRow
            {
                TurnId = turn.TurnId,
                OwnerUserId = turn.OwnerUserId,
                AgentId = turn.AgentId,
                ConversationId = turn.ConversationId,
                IdempotencyKey = turn.IdempotencyKey,
                UserMessageId = turn.UserMessageId,
                Status = ChatTurnStatus.Pending.ToString(),
                Error = ChatErrorCode.None.ToString(),
                CreatedAt = turn.CreatedAt,
                UpdatedAt = turn.UpdatedAt,
            };
            context.ChatTurns.Add(turnRow);
            conversation.UpdatedAt = turn.UpdatedAt;
            await context.SaveChangesAsync(cancellationToken);
            return new BeginTurnResult(
                BeginTurnOutcome.Started,
                MapTurn(turnRow),
                MapMessage(messageRow, [], userMessage.Images),
                null,
                ChatErrorCode.None);
        }, cancellationToken);

    public Task<ChatMessageRecord> CompleteTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync(async context =>
        {
            if (assistantMessage.OwnerUserId != turn.OwnerUserId
                || assistantMessage.AgentId != turn.AgentId
                || assistantMessage.ConversationId != turn.ConversationId
                || assistantMessage.Role != ChatMessageRole.Assistant
                || assistantMessage.Images.Count != 0
                || assistantMessage.ImagePayloads.Count != 0)
            {
                throw new ChatStoreException("The assistant message does not belong to the turn.");
            }

            ChatTurnRow? row = await context.ChatTurns
                .SingleOrDefaultAsync(
                    candidate => candidate.TurnId == turn.TurnId
                        && candidate.OwnerUserId == turn.OwnerUserId
                        && candidate.AgentId == turn.AgentId
                        && candidate.ConversationId == turn.ConversationId,
                    cancellationToken);
            if (row is null)
            {
                throw new ChatStoreException("The chat turn was not found.");
            }

            if (row.Status == ChatTurnStatus.Completed.ToString())
            {
                if (row.AssistantMessageId != assistantMessage.MessageId)
                {
                    throw new ChatStoreException("The chat turn is already completed with different output.");
                }

                ChatMessageRow? existing = await context.ChatMessages
                    .AsNoTracking()
                    .Include(message => message.Sources)
                    .SingleOrDefaultAsync(
                        message => message.OwnerUserId == row.OwnerUserId
                            && message.AgentId == row.AgentId
                            && message.ConversationId == row.ConversationId
                            && message.MessageId == row.AssistantMessageId,
                        cancellationToken);
                return existing is null
                    ? throw new ChatStoreException("The completed assistant message was not found.")
                    : MapMessage(existing);
            }

            if (row.Status != ChatTurnStatus.Pending.ToString())
            {
                throw new ChatStoreException("The chat turn is not pending.");
            }

            var messageRow = new ChatMessageRow
            {
                OwnerUserId = assistantMessage.OwnerUserId,
                AgentId = assistantMessage.AgentId,
                ConversationId = assistantMessage.ConversationId,
                MessageId = assistantMessage.MessageId,
                Role = assistantMessage.Role.ToString(),
                Content = assistantMessage.Content,
                CreatedAt = assistantMessage.CreatedAt,
            };
            int ordinal = 0;
            foreach (ChatSourceReference source in assistantMessage.Sources)
            {
                messageRow.Sources.Add(new ChatMessageSourceRow
                {
                    OwnerUserId = assistantMessage.OwnerUserId,
                    AgentId = assistantMessage.AgentId,
                    ConversationId = assistantMessage.ConversationId,
                    MessageId = assistantMessage.MessageId,
                    Ordinal = ordinal++,
                    Title = source.Title,
                    Url = source.Url,
                    Snippet = source.Snippet,
                });
            }

            context.ChatMessages.Add(messageRow);
            await context.SaveChangesAsync(cancellationToken);

            // Re-check Pending in the same UPDATE. A concurrent startup sweep or
            // a second Host can fail the turn after the read above; a blind
            // tracked update would then complete an interrupted turn.
            int updated = await context.ChatTurns
                .Where(candidate => candidate.TurnId == row.TurnId
                    && candidate.OwnerUserId == row.OwnerUserId
                    && candidate.AgentId == row.AgentId
                    && candidate.ConversationId == row.ConversationId
                    && candidate.Status == ChatTurnStatus.Pending.ToString())
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            candidate => candidate.Status,
                            ChatTurnStatus.Completed.ToString())
                        .SetProperty(candidate => candidate.Error, ChatErrorCode.None.ToString())
                        .SetProperty(
                            candidate => candidate.AssistantMessageId,
                            assistantMessage.MessageId)
                        .SetProperty(candidate => candidate.InputTokens, usage.InputTokens)
                        .SetProperty(candidate => candidate.OutputTokens, usage.OutputTokens)
                        .SetProperty(candidate => candidate.ActualUnits, actualUnits)
                        .SetProperty(candidate => candidate.UpdatedAt, assistantMessage.CreatedAt),
                    cancellationToken);
            if (updated != 1)
            {
                throw new ChatStoreException("The chat turn is no longer pending.");
            }

            ConversationRow? conversation = await context.Conversations
                .SingleOrDefaultAsync(
                    candidate => candidate.OwnerUserId == row.OwnerUserId
                        && candidate.AgentId == row.AgentId
                        && candidate.ConversationId == row.ConversationId,
                    cancellationToken);
            if (conversation is not null)
            {
                conversation.UpdatedAt = assistantMessage.CreatedAt;
            }

            await context.SaveChangesAsync(cancellationToken);
            return MapMessage(messageRow);
        }, cancellationToken);

    public Task FailTurnAsync(
        ChatTurnRecord turn,
        ChatTurnStatus status,
        ChatErrorCode error,
        string? reservationId,
        bool reservationRetained,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync<object?>(async context =>
        {
            string statusValue = status.ToString();
            string errorValue = error.ToString();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            // Match completion's guard: a concurrent terminal write wins and
            // this fail becomes a no-op instead of overwriting it.
            await context.ChatTurns
                .Where(candidate => candidate.TurnId == turn.TurnId
                    && candidate.OwnerUserId == turn.OwnerUserId
                    && candidate.AgentId == turn.AgentId
                    && candidate.ConversationId == turn.ConversationId
                    && candidate.Status == ChatTurnStatus.Pending.ToString())
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(candidate => candidate.Status, statusValue)
                        .SetProperty(candidate => candidate.Error, errorValue)
                        .SetProperty(
                            candidate => candidate.ReservationId,
                            candidate => candidate.ReservationId ?? reservationId)
                        .SetProperty(
                            candidate => candidate.ReservationRetained,
                            candidate => candidate.ReservationRetained || reservationRetained)
                        .SetProperty(candidate => candidate.UpdatedAt, now),
                    cancellationToken);
            return null;
        }, cancellationToken);

    public Task RecordReservationAsync(
        ChatTurnRecord turn,
        string reservationId,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync<object?>(async context =>
        {
            if (string.IsNullOrWhiteSpace(reservationId) || reservationId.Length > 128)
            {
                throw new ChatStoreException("The reservation id is invalid.");
            }

            ChatTurnRow? row = await context.ChatTurns
                .SingleOrDefaultAsync(
                    candidate => candidate.TurnId == turn.TurnId
                        && candidate.OwnerUserId == turn.OwnerUserId
                        && candidate.AgentId == turn.AgentId
                        && candidate.ConversationId == turn.ConversationId,
                    cancellationToken);
            if (row is null)
            {
                throw new ChatStoreException("The chat turn was not found.");
            }

            if (row.Status != ChatTurnStatus.Pending.ToString())
            {
                throw new ChatStoreException("The chat turn is not pending.");
            }

            if (row.ReservationId is null)
            {
                row.ReservationId = reservationId;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                await context.SaveChangesAsync(cancellationToken);
            }
            else if (!string.Equals(row.ReservationId, reservationId, StringComparison.Ordinal))
            {
                throw new ChatStoreException("The chat turn already has a different reservation.");
            }

            return null;
        }, cancellationToken);

    public Task<int> FailStaleTurnsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync(async context =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            // ReservationRetained must describe the durable ledger state, not merely
            // the presence of an id. A settled or released reservation is not held;
            // a missing or fake id is not held either.
            return await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE sereinwhile.chat_turn AS turn
                SET status = {ChatTurnStatus.Failed.ToString()},
                    error = {ChatErrorCode.Interrupted.ToString()},
                    reservation_retained = EXISTS (
                        SELECT 1
                        FROM sereinwhile.budget_reservation AS reservation
                        WHERE reservation.reservation_id = turn.reservation_id
                          AND reservation.state = 'Active'
                    ),
                    updated_at = {now}
                WHERE turn.status = {ChatTurnStatus.Pending.ToString()}
                  AND turn.created_at < {olderThan}
                  AND NOT EXISTS (
                      SELECT 1
                      FROM sereinwhile.chat_completion_draft AS draft
                      WHERE draft.turn_id = turn.turn_id
                  )
                """,
                cancellationToken);
        }, cancellationToken);

    public Task SaveCompletionDraftAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync<object?>(async context =>
        {
            if (assistantMessage.Role != ChatMessageRole.Assistant
                || assistantMessage.OwnerUserId != turn.OwnerUserId
                || assistantMessage.AgentId != turn.AgentId
                || assistantMessage.ConversationId != turn.ConversationId)
            {
                throw new ChatStoreException("The completion draft does not belong to the turn.");
            }

            if (string.IsNullOrEmpty(assistantMessage.Content))
            {
                throw new ChatStoreException("The completion draft has no assistant text.");
            }

            ChatTurnRow? turnRow = await context.ChatTurns
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.TurnId == turn.TurnId
                        && row.OwnerUserId == turn.OwnerUserId
                        && row.AgentId == turn.AgentId
                        && row.ConversationId == turn.ConversationId
                        && row.Status == ChatTurnStatus.Pending.ToString(),
                    cancellationToken);
            if (turnRow is null)
            {
                throw new ChatStoreException("The chat turn was not found or is not pending.");
            }

            string sourcesJson = JsonSerializer.Serialize(assistantMessage.Sources);
            ChatCompletionDraftRow? existing = await context.CompletionDrafts
                .SingleOrDefaultAsync(row => row.TurnId == turn.TurnId, cancellationToken);
            if (existing is null)
            {
                context.CompletionDrafts.Add(new ChatCompletionDraftRow
                {
                    TurnId = turn.TurnId,
                    OwnerUserId = turn.OwnerUserId,
                    AgentId = turn.AgentId,
                    ConversationId = turn.ConversationId,
                    AssistantMessageId = assistantMessage.MessageId,
                    ReservationId = turn.ReservationId,
                    Content = assistantMessage.Content,
                    SourcesJson = sourcesJson,
                    InputTokens = usage.InputTokens,
                    OutputTokens = usage.OutputTokens,
                    ActualUnits = actualUnits,
                    CreatedAt = assistantMessage.CreatedAt,
                });
                await context.SaveChangesAsync(cancellationToken);
            }
            else if (existing.AssistantMessageId != assistantMessage.MessageId
                || existing.ReservationId != turn.ReservationId
                || existing.Content != assistantMessage.Content
                || existing.SourcesJson != sourcesJson
                || existing.InputTokens != usage.InputTokens
                || existing.OutputTokens != usage.OutputTokens
                || existing.ActualUnits != actualUnits)
            {
                throw new ChatStoreException(
                    "A different completion draft already exists for the turn.");
            }

            return null;
        }, cancellationToken);

    public Task DeleteCompletionDraftAsync(
        ChatTurnRecord turn,
        CancellationToken cancellationToken = default) =>
        RunTransactionAsync<object?>(async context =>
        {
            await context.CompletionDrafts
                .Where(row => row.TurnId == turn.TurnId
                    && row.OwnerUserId == turn.OwnerUserId
                    && row.AgentId == turn.AgentId
                    && row.ConversationId == turn.ConversationId)
                .ExecuteDeleteAsync(cancellationToken);
            return null;
        }, cancellationToken);

    public async Task<CompletionRecoveryResult> RecoverCompletionDraftsAsync(
        CancellationToken cancellationToken = default)
    {
        List<ChatCompletionDraftRow> drafts = await RunAsync(
            context => context.CompletionDrafts
                .AsNoTracking()
                .Where(row => row.RecoveredAt == null)
                .OrderBy(row => row.CreatedAt)
                .ThenBy(row => row.TurnId)
                .ToListAsync(cancellationToken),
            cancellationToken);
        var recovered = new List<Guid>();
        var removed = new List<Guid>();
        var conflicts = new List<Guid>();
        var failed = new List<Guid>();

        foreach (ChatCompletionDraftRow draft in drafts)
        {
            ChatTurnRow? turn = await RunAsync(
                context => context.ChatTurns
                    .AsNoTracking()
                    .SingleOrDefaultAsync(row => row.TurnId == draft.TurnId, cancellationToken),
                cancellationToken);
            if (turn is null
                || draft.OwnerUserId != turn.OwnerUserId
                || draft.AgentId != turn.AgentId
                || draft.ConversationId != turn.ConversationId)
            {
                conflicts.Add(draft.TurnId);
                await TryMarkRecoveredAsync(draft.TurnId, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (turn.Status == ChatTurnStatus.Completed.ToString())
            {
                if (turn.AssistantMessageId == draft.AssistantMessageId)
                {
                    try
                    {
                        await DeleteCompletionDraftAsync(MapTurn(turn), cancellationToken).ConfigureAwait(false);
                        removed.Add(draft.TurnId);
                    }
                    catch (ChatStoreException)
                    {
                        failed.Add(draft.TurnId);
                    }
                }
                else
                {
                    conflicts.Add(draft.TurnId);
                    await TryMarkRecoveredAsync(draft.TurnId, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (turn.Status != ChatTurnStatus.Pending.ToString())
            {
                conflicts.Add(draft.TurnId);
                await TryMarkRecoveredAsync(draft.TurnId, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (draft.ReservationId is not null)
            {
                string? reservationState = await RunAsync(
                    context => context.BudgetReservations
                        .AsNoTracking()
                        .Where(row => row.ReservationId == draft.ReservationId)
                        .Select(row => row.State)
                        .SingleOrDefaultAsync(cancellationToken),
                    cancellationToken);
                if (reservationState is not ("Settled" or "Released"))
                {
                    conflicts.Add(draft.TurnId);
                    await TryMarkRecoveredAsync(draft.TurnId, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            if (!TryDeserializeSources(draft.SourcesJson, out IReadOnlyList<ChatSourceReference> sources))
            {
                conflicts.Add(draft.TurnId);
                await TryMarkRecoveredAsync(draft.TurnId, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var assistant = new ChatMessageRecord(
                draft.OwnerUserId,
                draft.AgentId,
                draft.ConversationId,
                draft.AssistantMessageId,
                ChatMessageRole.Assistant,
                draft.Content,
                sources,
                draft.CreatedAt,
                0);
            try
            {
                await CompleteTurnAsync(
                    MapTurn(turn),
                    assistant,
                    new ChatUsage(draft.InputTokens, draft.OutputTokens),
                    draft.ActualUnits,
                    cancellationToken).ConfigureAwait(false);
                recovered.Add(draft.TurnId);
                try
                {
                    await DeleteCompletionDraftAsync(MapTurn(turn), cancellationToken).ConfigureAwait(false);
                }
                catch (ChatStoreException)
                {
                    // The turn is completed; a later recovery removes the draft.
                }
            }
            catch (ChatStoreException)
            {
                // Transient finalize failure: leave recovered_at null so the next
                // startup retries. The stale sweep also preserves drafted turns.
                failed.Add(draft.TurnId);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failed.Add(draft.TurnId);
            }
        }

        return new CompletionRecoveryResult(
            recovered.Count,
            removed.Count,
            conflicts.Count,
            failed.Count,
            recovered,
            conflicts,
            failed);
    }

    private async Task TryMarkRecoveredAsync(
        Guid turnId,
        CancellationToken cancellationToken)
    {
        try
        {
            await RunTransactionAsync<object?>(async context =>
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                await context.CompletionDrafts
                    .Where(row => row.TurnId == turnId)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(row => row.RecoveredAt, now),
                        cancellationToken);
                return null;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ChatStoreException)
        {
            // The draft remains for the next recovery or the operator report.
        }
    }

    private static bool TryDeserializeSources(
        string json,
        out IReadOnlyList<ChatSourceReference> sources)
    {
        try
        {
            List<ChatSourceReference>? parsed =
                JsonSerializer.Deserialize<List<ChatSourceReference>>(json);
            if (parsed is null)
            {
                sources = [];
                return false;
            }

            var validated = new List<ChatSourceReference>(parsed.Count);
            foreach (ChatSourceReference source in parsed)
            {
                if (!ChatSourceReference.TryCreate(
                        source.Title,
                        source.Url,
                        source.Snippet,
                        out ChatSourceReference? checkedSource)
                    || checkedSource is null)
                {
                    sources = [];
                    return false;
                }

                validated.Add(checkedSource);
            }

            sources = validated;
            return true;
        }
        catch (JsonException)
        {
            sources = [];
            return false;
        }
    }

    private async Task<T> RunAsync<T>(
        Func<AgentControlDbContext, Task<T>> action,
        CancellationToken cancellationToken)
    {
        await using var context = new AgentControlDbContext(_options);
        try
        {
            return await action(context).ConfigureAwait(false);
        }
        catch (ChatStoreException)
        {
            throw;
        }
        catch (Exception exception) when (ExceptionClassifier.IsStoreFailure(exception))
        {
            throw new ChatStoreException("The chat store is unavailable.", exception);
        }
    }

    private async Task<T> RunTransactionAsync<T>(
        Func<AgentControlDbContext, Task<T>> action,
        CancellationToken cancellationToken)
    {
        await using var context = new AgentControlDbContext(_options);
        await using IDbContextTransaction transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            T result = await action(context).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (ChatStoreException)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new ChatStoreException("The chat store rejected the write.", exception);
        }
        catch (DbException exception)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new ChatStoreException("The chat store is unavailable.", exception);
        }
        catch (InvalidOperationException exception) when (exception.InnerException is DbException)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new ChatStoreException("The chat store is unavailable.", exception);
        }
    }

    private static ConversationRecord MapConversation(ConversationRow row) =>
        new(
            row.OwnerUserId,
            row.AgentId,
            row.ConversationId,
            row.Title,
            row.CreatedAt,
            row.UpdatedAt);

    private static ChatMessageRecord MapMessage(ChatMessageRow row) =>
        MapMessage(row, []);

    private static ChatMessageRecord MapMessage(
        ChatMessageRow row,
        IReadOnlyList<ChatMessageImageReference> images) =>
        MapMessage(
            row,
            row.Sources
                .OrderBy(source => source.Ordinal)
                .Select(source => new ChatSourceReference(source.Title, source.Url, source.Snippet))
                .ToArray(),
            images);

    private static ChatMessageRecord MapMessage(
        ChatMessageRow row,
        IReadOnlyList<ChatSourceReference> sources,
        IReadOnlyList<ChatMessageImageReference>? images = null) =>
        new(
            row.OwnerUserId,
            row.AgentId,
            row.ConversationId,
            row.MessageId,
            Enum.TryParse(row.Role, out ChatMessageRole role) ? role : ChatMessageRole.User,
            row.Content,
            sources,
            row.CreatedAt,
            row.Sequence)
        {
            Images = images ?? [],
        };

    private static void ValidateMessageImages(ChatMessageRecord message, bool allowPayloads)
    {
        if (message.Role != ChatMessageRole.User)
        {
            if (message.Images.Count != 0 || message.ImagePayloads.Count != 0)
            {
                throw new ChatStoreException("Only user messages may carry images.");
            }

            return;
        }

        if (message.Images.Count > ChatImage.MaximumPerMessage
            || message.ImagePayloads.Count > ChatImage.MaximumPerMessage
            || message.Images.Count != message.ImagePayloads.Count)
        {
            throw new ChatStoreException("The message image payloads are invalid.");
        }

        var identifiers = new HashSet<Guid>();
        for (int index = 0; index < message.Images.Count; index++)
        {
            ChatMessageImageReference reference = message.Images[index];
            ChatImagePayload payload = message.ImagePayloads[index];
            if (!allowPayloads
                || !identifiers.Add(reference.ImageId)
                || !ChatImage.PayloadMatchesReference(reference, payload))
            {
                throw new ChatStoreException("The message image payloads are invalid.");
            }
        }
    }

    private static async Task<Dictionary<Guid, IReadOnlyList<ChatMessageImageReference>>> ReadImagesAsync(
        AgentControlDbContext context,
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        Guid? messageId,
        CancellationToken cancellationToken)
    {
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using DbCommand command = CreateCommand(context);
        string messageFilter = messageId is null ? string.Empty : " AND message_id = @message";
        command.CommandText =
            $"""
            SELECT message_id, image_id, media_type, byte_length, sha256
            FROM sereinwhile.chat_message_image
            WHERE owner_user_id = @owner
              AND agent_id = @agent
              AND conversation_id = @conversation{messageFilter}
            ORDER BY message_id, ordinal
            """;
        AddParameter(command, "owner", ownerUserId);
        AddParameter(command, "agent", agentId);
        AddParameter(command, "conversation", conversationId);
        if (messageId is not null)
        {
            AddParameter(command, "message", messageId.Value);
        }

        var grouped = new Dictionary<Guid, List<ChatMessageImageReference>>();
        await using DbDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Guid message = reader.GetGuid(0);
            var reference = new ChatMessageImageReference(
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4));
            if (!grouped.TryGetValue(message, out List<ChatMessageImageReference>? list))
            {
                list = [];
                grouped.Add(message, list);
            }

            list.Add(reference);
        }

        return grouped.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<ChatMessageImageReference>)pair.Value.ToArray());
    }

    private static DbCommand CreateCommand(AgentControlDbContext context)
    {
        DbCommand command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static ChatTurnRecord MapTurn(ChatTurnRow row) =>
        new(
            row.OwnerUserId,
            row.AgentId,
            row.ConversationId,
            row.TurnId,
            row.IdempotencyKey,
            row.UserMessageId,
            row.AssistantMessageId,
            ParseStatus(row.Status),
            ParseError(row.Error),
            row.ReservationId,
            row.ReservationRetained,
            row.InputTokens,
            row.OutputTokens,
            row.ActualUnits,
            row.CreatedAt,
            row.UpdatedAt);

    private static ChatTurnStatus ParseStatus(string value) =>
        Enum.TryParse(value, out ChatTurnStatus status) ? status : ChatTurnStatus.Failed;

    private static ChatErrorCode ParseError(string value) =>
        Enum.TryParse(value, out ChatErrorCode error) ? error : ChatErrorCode.Unexpected;
}

/// <summary>
/// Classifies a persistence exception without exposing provider internals. Query
/// shape errors are programming errors and are not relabelled as an outage.
/// </summary>
internal static class ExceptionClassifier
{
    public static bool IsStoreFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is DbException
            || exception is DbUpdateException
            || (exception is InvalidOperationException && exception.InnerException is DbException);
    }
}
