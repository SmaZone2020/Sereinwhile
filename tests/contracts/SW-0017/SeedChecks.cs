using System.Text.Json;
using Npgsql;
using Sereinwhile.Chat;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace SW0017.ChatChecks;

internal static class SeedChecks
{
    public static async Task RunAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        Environment.SetEnvironmentVariable(Fixtures.SecretKeyName, Fixtures.CredentialSentinel);
        var harness = Harness.Create(connectionString);
        await harness.CreateAvailableAsync(Fixtures.AgentMain, "Analyst");
        await harness.CreateAvailableAsync(Fixtures.AgentPaused, "Paused agent");
        await harness.CreateAvailableAsync(
            Fixtures.AgentMissingRoute,
            "Missing route",
            Fixtures.MissingModel);
        await harness.CreateAvailableAsync(Fixtures.AgentTinyBudget, "Tiny budget", budget: 1);
        await harness.CreateAvailableAsync(Fixtures.AgentRestart, "Restart agent", budget: 300_000);

        AgentCommandResult paused = await harness.Control.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.Owner,
                Fixtures.AgentPaused,
                "pause-agent",
                2,
                AgentControlOperation.Pause));
        Check.True(paused.Succeeded, $"The paused Agent is paused ({paused.Error}).");

        await RosterAndCreationAsync(harness, cancellationToken).ConfigureAwait(false);
        await CompletionAndReplayAsync(harness, cancellationToken).ConfigureAwait(false);
        await TurnSerializationAndIdempotencyAsync(harness, cancellationToken).ConfigureAwait(false);
        await SameKeyRaceAsync(harness, cancellationToken).ConfigureAwait(false);
        await HistoryRaceAsync(harness, cancellationToken).ConfigureAwait(false);
        await StoreGuardsAsync(harness, cancellationToken).ConfigureAwait(false);
        await CompletionInterleaverAsync(harness, cancellationToken).ConfigureAwait(false);
        await FailTurnInterleaverAsync(harness, cancellationToken).ConfigureAwait(false);
        await CompletionDraftRecoveryAsync(harness, cancellationToken).ConfigureAwait(false);
        await CompletionDraftSaveFailureAsync(harness, cancellationToken).ConfigureAwait(false);
        await CompletionDraftEdgeCasesAsync(harness, cancellationToken).ConfigureAwait(false);
        await DraftSweepGuardAsync(harness, cancellationToken).ConfigureAwait(false);
        await IsolationAsync(harness, cancellationToken).ConfigureAwait(false);
        await PausedAgentAsync(harness, cancellationToken).ConfigureAwait(false);
        await MissingRouteAsync(harness, cancellationToken).ConfigureAwait(false);
        await BudgetDeniedAsync(harness, cancellationToken).ConfigureAwait(false);
        await MalformedAndInterruptedAsync(harness, cancellationToken).ConfigureAwait(false);
        await EmptyAndExcessUsageAsync(harness, cancellationToken).ConfigureAwait(false);
        await CancellationAsync(harness, cancellationToken).ConfigureAwait(false);
        await ReservationLinkFailureAsync(harness, cancellationToken).ConfigureAwait(false);
        await SecretScanAsync(harness, cancellationToken).ConfigureAwait(false);
        await ContextInjectionAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await ContextBoundsAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await ImagePersistenceAndEffortAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await SeedRestartAsync(harness, cancellationToken).ConfigureAwait(false);

        Console.WriteLine("PASS  SW-0017 seed checks completed");
    }

    private static async Task RosterAndCreationAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        ChatAgentListResult roster = await harness.Chat.ListAgentsAsync(Fixtures.Owner, cancellationToken);
        Check.True(roster.Succeeded, "The owner can read the Agent roster.");
        Check.Equal(5, roster.Agents.Count, "The roster contains exactly the owner's Agents.");
        Check.True(
            roster.Agents.All(agent => agent.Grants.Count == 1),
            "Every roster entry exposes its grant summary without a credential.");

        CreateConversationResult created = await harness.Chat.CreateConversationAsync(
            new CreateConversationCommand(
                Fixtures.Owner,
                Fixtures.AgentMain,
                Fixtures.ConversationMain,
                "Main conversation"),
            cancellationToken);
        Check.True(created.Succeeded && created.Conversation is not null, "The conversation is created.");
        Check.True(!created.WasIdempotent, "The first conversation create is not a replay.");

        CreateConversationResult replay = await harness.Chat.CreateConversationAsync(
            new CreateConversationCommand(
                Fixtures.Owner,
                Fixtures.AgentMain,
                Fixtures.ConversationMain,
                "Main conversation"),
            cancellationToken);
        Check.True(replay.Succeeded && replay.WasIdempotent, "Repeating the conversation create is idempotent.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationMain,
            cancellationToken);
        Check.True(read.Found && read.Snapshot is not null, "The owner can read the empty conversation.");
        Check.Equal(0, read.Snapshot!.Messages.Count, "The new conversation has no messages.");
        Console.WriteLine("PASS  roster and idempotent conversation creation");
    }

    private static async Task CompletionAndReplayAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        int before = harness.Handler.Requests;
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationMain,
                    Guid.NewGuid(),
                    "Hello",
                    "main-hello"),
                cancellationToken));
        Check.NotNull(run.Accepted, "The user message is accepted and persisted.");
        Check.NotNull(run.Started, "The execution reports the durable reservation.");
        Check.NotNull(run.Completed, "The valid completed response is persisted.");
        Check.True(run.Failed is null, "No failure is reported for a valid response.");
        Check.Equal(1, harness.Handler.Requests - before, "Exactly one provider request is made.");
        Check.Equal("Synthetic answer.", run.Completed!.AssistantMessage.Content, "The assistant text is stored.");
        Check.Equal(1, run.Completed.AssistantMessage.Sources.Count, "Only the valid typed source is stored.");
        Check.Equal(
            "https://example.invalid/reference/runtime",
            run.Completed.AssistantMessage.Sources[0].Url,
            "The typed source URL is stored unchanged.");
        Check.Equal(10, run.Completed.Usage.InputTokens, "The validated input usage is reported.");
        Check.Equal(20, run.Completed.Usage.OutputTokens, "The validated output usage is reported.");
        Check.True(run.Completed.ActualUnits > 0, "The validated usage is settled in budget units.");
        Check.Equal(1, run.Sources.Count, "The invalid source is not emitted.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationMain,
            cancellationToken);
        Check.True(read.Found && read.Snapshot is not null, "The conversation is readable after completion.");
        Check.Equal(2, read.Snapshot!.Messages.Count, "User and assistant messages are persisted.");
        Check.Equal(ChatMessageRole.User, read.Snapshot.Messages[0].Role, "The first message is the user turn.");
        Check.Equal(ChatMessageRole.Assistant, read.Snapshot.Messages[1].Role, "The second message is the assistant turn.");
        Check.Equal(1, read.Snapshot.Messages[1].Sources.Count, "The source survives a read.");
        Check.Equal(ChatTurnStatus.Completed, read.Snapshot.LastTurn?.Status, "The turn is completed.");
        Check.Equal(10, read.Snapshot.LastTurn?.InputTokens, "Input usage is persisted on the turn.");
        Check.Equal(20, read.Snapshot.LastTurn?.OutputTokens, "Output usage is persisted on the turn.");
        Check.True(
            read.Snapshot.LastTurn?.ReservationId is not null,
            "The durable turn records the reservation id.");

        ChatBudgetResult budget = await harness.Chat.GetBudgetAsync(
            Fixtures.Owner,
            Fixtures.AgentMain,
            cancellationToken);
        Check.True(budget.Succeeded && budget.Budget is not null, "The budget partition is readable.");
        Check.True(budget.Budget!.SettledActualUnits > 0, "The settled budget is visible.");
        Check.Equal(0L, budget.Budget.ReservedUnits, "No reservation remains after settlement.");
        Check.True(budget.Budget.AvailableUnits < budget.Budget.LimitUnits, "The budget is bounded by usage.");

        int afterCompletion = harness.Handler.Requests;
        int messageCount = read.Snapshot.Messages.Count;
        ChatRun replay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationMain,
                    Guid.NewGuid(),
                    "Hello",
                    "main-hello"),
                cancellationToken));
        Check.NotNull(replay.Completed, "A completed turn with the same key replays the stored response.");
        Check.Equal(afterCompletion, harness.Handler.Requests, "Replay performs no second provider call.");
        ConversationReadResult afterReplay = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationMain,
            cancellationToken);
        Check.Equal(messageCount, afterReplay.Snapshot?.Messages.Count, "Replay does not duplicate messages.");
        Console.WriteLine("PASS  streamed completion, typed source, usage, budget settlement and idempotent replay");
    }

    private static async Task TurnSerializationAndIdempotencyAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid serializedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, serializedConversation);
        DateTimeOffset now = harness.Clock.UtcNow;

        Guid firstMessageId = Guid.NewGuid();
        var firstTurn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            serializedConversation,
            firstMessageId,
            "serialized-first-key",
            firstMessageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var firstMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            serializedConversation,
            firstMessageId,
            ChatMessageRole.User,
            "first pending turn",
            [],
            now,
            0);
        BeginTurnResult first = await harness.ChatStore.BeginTurnAsync(
            firstTurn,
            firstMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, first.Outcome, "The first pending turn starts.");
        await harness.ChatStore.RecordReservationAsync(
            first.Turn!,
            "res-pending-fixture",
            cancellationToken);

        BeginTurnResult duplicate = await harness.ChatStore.BeginTurnAsync(
            firstTurn,
            firstMessage,
            cancellationToken);
        Check.Equal(
            BeginTurnOutcome.Conflict,
            duplicate.Outcome,
            "The same key cannot start a second turn.");
        Check.True(
            duplicate.PayloadMatches,
            "The same-key conflict records that the payload matches.");

        int beforePending = harness.Handler.Requests;
        ChatRun pendingReplay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    serializedConversation,
                    Guid.NewGuid(),
                    "first pending turn",
                    "serialized-first-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.TurnInProgress,
            pendingReplay.Failed?.Failure.Code,
            "Retrying a pending key reports a turn in progress.");
        Check.True(
            pendingReplay.Failed!.Failure.UserMessagePersisted,
            "The pending retry reports that the original user message is persisted.");
        Check.Equal(
            "res-pending-fixture",
            pendingReplay.Failed.Failure.ReservationId,
            "The pending retry reports the held reservation id.");
        Check.True(
            pendingReplay.Failed.Failure.ReservationRetained,
            "The pending retry reports that the reservation is still held.");
        Check.Equal(
            beforePending,
            harness.Handler.Requests,
            "The pending retry makes no provider call.");

        Guid secondMessageId = Guid.NewGuid();
        var secondTurn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            serializedConversation,
            secondMessageId,
            "serialized-second-key",
            secondMessageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var secondMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            serializedConversation,
            secondMessageId,
            ChatMessageRole.User,
            "second pending turn",
            [],
            now,
            0);
        BeginTurnResult second = await harness.ChatStore.BeginTurnAsync(
            secondTurn,
            secondMessage,
            cancellationToken);
        Check.Equal(
            BeginTurnOutcome.TurnInProgress,
            second.Outcome,
            "A second key cannot start while another turn is pending.");

        await harness.ChatStore.FailTurnAsync(
            first.Turn!,
            ChatTurnStatus.Cancelled,
            ChatErrorCode.Cancelled,
            "res-pending-fixture",
            true,
            cancellationToken);

        ChatRun failedReplay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    serializedConversation,
                    Guid.NewGuid(),
                    "first pending turn",
                    "serialized-first-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.TurnInProgress,
            failedReplay.Failed?.Failure.Code,
            "Reusing a terminal non-completed key does not start a new turn.");
        Check.True(
            failedReplay.Failed!.Failure.UserMessagePersisted,
            "The terminal replay reports the original user message as persisted.");
        Check.Equal(
            "res-pending-fixture",
            failedReplay.Failed.Failure.ReservationId,
            "The terminal replay reports the original reservation id.");
        Check.True(
            failedReplay.Failed.Failure.ReservationRetained,
            "The terminal replay reports the reservation as retained.");
        Check.Equal(
            beforePending,
            harness.Handler.Requests,
            "The terminal replay makes no provider call.");

        Guid bindingConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, bindingConversation);
        int before = harness.Handler.Requests;
        ChatRun original = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    bindingConversation,
                    Guid.NewGuid(),
                    "original binding text",
                    "binding-key"),
                cancellationToken));
        Check.NotNull(original.Completed, "The original idempotency request completes.");
        Check.Equal(1, harness.Handler.Requests - before, "The original request calls the provider once.");

        ChatRun changed = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    bindingConversation,
                    Guid.NewGuid(),
                    "different text under the same key",
                    "binding-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.IdempotencyConflict,
            changed.Failed?.Failure.Code,
            "Reusing an idempotency key with different text is a conflict.");
        Check.Equal(1, harness.Handler.Requests - before, "The conflicting replay makes no provider call.");
        Console.WriteLine("PASS  per-conversation turn serialization and idempotency payload binding");
    }

    private static async Task SameKeyRaceAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid userMessageId = Guid.NewGuid();
        Guid assistantMessageId = Guid.NewGuid();
        const string Key = "serialized-race-key";
        const string Text = "race same key";
        string lockKey = $"{Fixtures.Owner}:{conversationId:N}";

        await using var blocker = new NpgsqlConnection(harness.ConnectionString);
        await blocker.OpenAsync(cancellationToken);
        await using var blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
        await using (var lockCommand = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            blocker,
            blockerTransaction))
        {
            lockCommand.Parameters.AddWithValue("key", lockKey);
            await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            userMessageId,
            Key,
            userMessageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var message = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            userMessageId,
            ChatMessageRole.User,
            Text,
            [],
            now,
            0);

        Task<BeginTurnResult> racing = harness.ChatStore.BeginTurnAsync(
            turn,
            message,
            cancellationToken);
        await WaitForAdvisoryWaiterAsync(harness.ConnectionString, cancellationToken);

        // Seed a completed turn under the same key while BeginTurn is blocked.
        // A pre-lock idempotency read would miss this row and then fail on the
        // message primary key or the turn unique index instead of replaying.
        await using (var seeder = new NpgsqlConnection(harness.ConnectionString))
        {
            await seeder.OpenAsync(cancellationToken);
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.chat_message
                    (owner_user_id, agent_id, conversation_id, message_id,
                     role, content, created_at)
                VALUES
                    (@owner, @agent, @conversation, @user, 'User', @text, @now),
                    (@owner, @agent, @conversation, @assistant, 'Assistant',
                     'race answer', @now);

                INSERT INTO sereinwhile.chat_turn
                    (turn_id, owner_user_id, agent_id, conversation_id,
                     idempotency_key, user_message_id, assistant_message_id,
                     status, error, reservation_id, reservation_retained,
                     input_tokens, output_tokens, actual_units,
                     created_at, updated_at)
                VALUES
                    (@turn, @owner, @agent, @conversation, @key, @user, @assistant,
                     'Completed', 'None', NULL, false, 3, 4, 5, @now, @now);
                """,
                seeder);
            insert.Parameters.AddWithValue("owner", Fixtures.Owner);
            insert.Parameters.AddWithValue("agent", Fixtures.AgentMain);
            insert.Parameters.AddWithValue("conversation", conversationId);
            insert.Parameters.AddWithValue("user", userMessageId);
            insert.Parameters.AddWithValue("assistant", assistantMessageId);
            insert.Parameters.AddWithValue("turn", Guid.NewGuid());
            insert.Parameters.AddWithValue("key", Key);
            insert.Parameters.AddWithValue("text", Text);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await blockerTransaction.CommitAsync(cancellationToken);
        BeginTurnResult result = await racing;
        Check.Equal(
            BeginTurnOutcome.ReplayCompleted,
            result.Outcome,
            "A same-key turn that completed while the request waited is replayed.");
        Check.Equal(
            assistantMessageId,
            result.AssistantMessage?.MessageId,
            "The replay returns the completed assistant message.");
    }

    private static async Task WaitForAdvisoryWaiterAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND wait_event_type = 'Lock'
                  AND query LIKE '%pg_advisory_xact_lock%'
                """,
                connection);
            long waiting = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(50, cancellationToken);
        }

        throw new CheckFailedException(
            "The racing BeginTurn call did not block on the advisory lock.");
    }

    private static async Task HistoryRaceAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        var delayed = new DelayedBeginTurnStore(harness.ChatStore);
        var chat = new ChatService(
            delayed,
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization);
        Task<ChatRun> second = ChatEvents.RunAsync(
            chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "SECOND",
                    "history-race-second"),
                cancellationToken));
        try
        {
            await delayed.Entered
                .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
                .ConfigureAwait(false);
            ChatRun first = await ChatEvents.RunAsync(
                harness.Chat.SendAsync(
                    Fixtures.Send(
                        conversationId,
                        Guid.NewGuid(),
                        "HISTORY-ANCHOR",
                        "history-race-first"),
                    cancellationToken)).ConfigureAwait(false);
            Check.NotNull(first.Completed, "The first turn completes while the second is paused.");
        }
        finally
        {
            delayed.Release();
        }

        ChatRun secondRun = await second.ConfigureAwait(false);
        Check.NotNull(secondRun.Completed, "The paused second turn completes after release.");
        IReadOnlyList<string> bodies = harness.Handler.Bodies;
        string body = bodies[bodies.Count - 1];
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement messages = request.RootElement.GetProperty("messages");
        int anchorUsers = 0;
        int secondUsers = 0;
        int anchorAssistants = 0;
        foreach (JsonElement message in messages.EnumerateArray())
        {
            string role = message.GetProperty("role").GetString() ?? string.Empty;
            string content = message.GetProperty("content").GetString() ?? string.Empty;
            if (role == "user" && content == "HISTORY-ANCHOR")
            {
                anchorUsers++;
            }
            else if (role == "user" && content == "SECOND")
            {
                secondUsers++;
            }
            else if (role == "assistant"
                && content.Contains("Synthetic answer.", StringComparison.Ordinal))
            {
                anchorAssistants++;
            }
        }

        Check.Equal(1, anchorUsers, "The anchor user message appears once.");
        Check.Equal(1, secondUsers, "The current user message appears exactly once.");
        Check.True(anchorAssistants >= 1, "The anchor assistant reply is in the context.");
        Console.WriteLine(
            "PASS  post-lock history re-read includes the completed turn without duplicating the current input");
    }

    private static async Task StoreGuardsAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid messageId = Guid.NewGuid();
        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            "store-guard-key",
            messageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var message = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            ChatMessageRole.User,
            "store guard",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            turn,
            message,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The guard turn starts.");
        ChatTurnRecord pending = began.Turn
            ?? throw new CheckFailedException("The guard turn was not returned.");

        await harness.ChatStore.RecordReservationAsync(
            pending,
            "res-guard-one",
            cancellationToken);
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.RecordReservationAsync(
                    pending,
                    "res-guard-two",
                    cancellationToken)),
            "A turn cannot switch to a different reservation.");

        await harness.ChatStore.FailTurnAsync(
            pending,
            ChatTurnStatus.Cancelled,
            ChatErrorCode.Cancelled,
            "res-guard-one",
            true,
            cancellationToken);
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.RecordReservationAsync(
                    pending,
                    "res-guard-one",
                    cancellationToken)),
            "Recording a reservation on a non-pending turn fails closed.");
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.RecordReservationAsync(
                    pending with { TurnId = Guid.NewGuid() },
                    "res-guard-missing",
                    cancellationToken)),
            "Recording a reservation on a missing turn fails closed.");
        var draftAssistant = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            Guid.NewGuid(),
            ChatMessageRole.Assistant,
            "draft guard",
            [],
            now,
            0);
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.SaveCompletionDraftAsync(
                    pending,
                    draftAssistant,
                    new ChatUsage(1, 1),
                    1,
                    cancellationToken)),
            "A completion draft cannot be staged for a non-pending turn.");
        var foreignAssistant = new ChatMessageRecord(
            Fixtures.OtherOwner,
            Fixtures.AgentMain,
            conversationId,
            Guid.NewGuid(),
            ChatMessageRole.Assistant,
            "foreign draft",
            [],
            now,
            0);
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.SaveCompletionDraftAsync(
                    pending with { OwnerUserId = Fixtures.OtherOwner },
                    foreignAssistant,
                    new ChatUsage(1, 1),
                    1,
                    cancellationToken)),
            "A completion draft cannot be staged under a foreign owner.");
        Check.True(
            await ThrowsStoreFailureAsync(
                () => harness.ChatStore.CompleteTurnAsync(
                    pending,
                    new ChatMessageRecord(
                        Fixtures.Owner,
                        Fixtures.AgentMain,
                        conversationId,
                        Guid.NewGuid(),
                        ChatMessageRole.Assistant,
                        "must not be stored",
                        [],
                        now,
                        0),
                    new ChatUsage(1, 1),
                    1,
                    cancellationToken)),
            "Completing a non-pending turn fails closed.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.Equal(
            1,
            read.Snapshot?.Messages.Count,
            "The rejected completion stores no assistant message.");
        Check.Equal(
            ChatTurnStatus.Cancelled,
            read.Snapshot?.LastTurn?.Status,
            "The cancelled turn keeps its terminal status.");
        Console.WriteLine("PASS  reservation and completion store guards fail closed");
    }

    private static async Task<string> ReadReservationStateAsync(
        string connectionString,
        string reservationId,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT state FROM sereinwhile.budget_reservation WHERE reservation_id = @id",
            connection);
        command.Parameters.AddWithValue("id", reservationId);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return value as string
            ?? throw new CheckFailedException("The budget reservation was not found.");
    }

    private static async Task CompletionInterleaverAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid messageId = Guid.NewGuid();
        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            "completion-interleaver-key",
            messageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var userMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            ChatMessageRole.User,
            "completion interleaver",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            turn,
            userMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The interleaver turn starts.");
        ChatTurnRecord pending = began.Turn
            ?? throw new CheckFailedException("The interleaver turn was not returned.");

        await using var blocker = new NpgsqlConnection(harness.ConnectionString);
        await blocker.OpenAsync(cancellationToken);
        await using var blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.chat_turn
            SET status = 'Failed', error = 'Interrupted', updated_at = now()
            WHERE turn_id = @turn
            """,
            blocker,
            blockerTransaction))
        {
            update.Parameters.AddWithValue("turn", pending.TurnId);
            Check.Equal(
                1,
                await update.ExecuteNonQueryAsync(cancellationToken),
                "The interleaver locks the pending turn.");
        }

        Guid assistantMessageId = Guid.NewGuid();
        var assistantMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            assistantMessageId,
            ChatMessageRole.Assistant,
            "must not be stored",
            [],
            now,
            0);
        Task<ChatMessageRecord> completion = harness.ChatStore.CompleteTurnAsync(
            pending,
            assistantMessage,
            new ChatUsage(1, 1),
            1,
            cancellationToken);
        await WaitForChatTurnUpdateWaiterAsync(harness.ConnectionString, cancellationToken);
        await blockerTransaction.CommitAsync(cancellationToken);

        bool failed = false;
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (ChatStoreException)
        {
            failed = true;
        }

        Check.True(failed, "Completion loses the race with the terminal interleaver.");

        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(
            "SELECT count(*) FROM sereinwhile.chat_message WHERE message_id = @message",
            connection))
        {
            command.Parameters.AddWithValue("message", assistantMessageId);
            long messages = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            Check.Equal(0L, messages, "The losing completion stores no assistant message.");
        }

        await using (var command = new NpgsqlCommand(
            "SELECT status FROM sereinwhile.chat_turn WHERE turn_id = @turn",
            connection))
        {
            command.Parameters.AddWithValue("turn", pending.TurnId);
            string status = (string)(await command.ExecuteScalarAsync(cancellationToken)
                ?? throw new CheckFailedException("The interleaver turn was not found."));
            Check.Equal("Failed", status, "The terminal interleaver status is preserved.");
        }

        Console.WriteLine(
            "PASS  completion loses the Pending race without storing assistant output");
    }

    private static async Task FailTurnInterleaverAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid messageId = Guid.NewGuid();
        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            "fail-interleaver-key",
            messageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var userMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            ChatMessageRole.User,
            "fail interleaver",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            turn,
            userMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The fail-interleaver turn starts.");
        ChatTurnRecord pending = began.Turn
            ?? throw new CheckFailedException("The fail-interleaver turn was not returned.");

        await using var blocker = new NpgsqlConnection(harness.ConnectionString);
        await blocker.OpenAsync(cancellationToken);
        await using var blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.chat_turn
            SET status = 'Failed', error = 'Interrupted', updated_at = now()
            WHERE turn_id = @turn
            """,
            blocker,
            blockerTransaction))
        {
            update.Parameters.AddWithValue("turn", pending.TurnId);
            Check.Equal(
                1,
                await update.ExecuteNonQueryAsync(cancellationToken),
                "The fail interleaver locks the pending turn.");
        }

        Task fail = harness.ChatStore.FailTurnAsync(
            pending,
            ChatTurnStatus.Cancelled,
            ChatErrorCode.Cancelled,
            null,
            false,
            cancellationToken);
        await WaitForChatTurnUpdateWaiterAsync(harness.ConnectionString, cancellationToken);
        await blockerTransaction.CommitAsync(cancellationToken);
        await fail.ConfigureAwait(false);

        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(
            "SELECT status, error FROM sereinwhile.chat_turn WHERE turn_id = @turn",
            connection))
        {
            command.Parameters.AddWithValue("turn", pending.TurnId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            Check.True(await reader.ReadAsync(cancellationToken), "The fail-interleaver turn exists.");
            Check.Equal("Failed", reader.GetString(0), "The terminal interleaver status is preserved.");
            Check.Equal(
                "Interrupted",
                reader.GetString(1),
                "The losing fail does not overwrite the terminal error.");
        }

        Console.WriteLine("PASS  fail loses the Pending race without overwriting a terminal turn");
    }

    private static async Task CompletionDraftRecoveryAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        var faulty = new DelayedBeginTurnStore(harness.ChatStore)
        {
            BypassBeginGate = true,
            FailCompletion = true,
        };
        var chat = new ChatService(
            faulty,
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization);
        int requestsBefore = harness.Handler.Requests;
        ChatRun failed = await ChatEvents.RunAsync(
            chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "DRAFT",
                    "draft-recovery-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.StoreFailure,
            failed.Failed?.Failure.Code,
            "The injected completion failure is reported.");
        Check.True(failed.Completed is null, "The injected failure stores no assistant output.");
        Check.True(
            failed.Failed!.Failure.Message.Contains("staged", StringComparison.Ordinal),
            "The failure reports that the response is durably staged.");
        Check.True(
            !failed.Failed.Failure.ReservationRetained,
            "The settled reservation is not reported as retained.");
        string? draftReservationId = failed.Failed.Failure.ReservationId;
        Check.NotNull(draftReservationId, "The staged completion reports its settled reservation.");
        Check.Equal(
            "Settled",
            await ReadReservationStateAsync(
                harness.ConnectionString,
                draftReservationId!,
                cancellationToken),
            "The staged completion's ledger reservation is settled.");
        Check.Equal(1, faulty.CompletionAttempts, "The completion attempt reached the fault.");

        ChatTurnRecord? pending = await harness.ChatStore.ReadLatestTurnAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.NotNull(pending, "The draft fixture turn exists.");
        Check.Equal(ChatTurnStatus.Pending, pending!.Status, "The failed completion leaves the turn pending.");
        Check.Equal(
            1L,
            await CountCompletionDraftsAsync(harness.ConnectionString, pending.TurnId, cancellationToken),
            "The settled completion draft is durable.");

        CompletionRecoveryResult recovery = await harness.ChatStore.RecoverCompletionDraftsAsync(
            cancellationToken);
        Check.Equal(1, recovery.Recovered, "Startup recovery completes the draft.");
        Check.Equal(0, recovery.Failed, "The recovered draft has no failure.");
        Check.True(
            recovery.RecoveredTurnIds.Contains(pending.TurnId),
            "The recovery result names the finalized turn.");
        Check.Equal(0L, await CountCompletionDraftsAsync(
            harness.ConnectionString,
            pending.TurnId,
            cancellationToken), "Recovery removes the draft.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.Equal(2, read.Snapshot?.Messages.Count, "Recovery stores the assistant message.");
        Check.Equal(
            ChatTurnStatus.Completed,
            read.Snapshot?.LastTurn?.Status,
            "Recovery completes the turn.");
        Check.Equal(
            "Synthetic answer.",
            read.Snapshot?.Messages[1].Content,
            "Recovery preserves the drafted assistant text.");
        Check.Equal(
            1,
            read.Snapshot!.Messages[1].Sources.Count,
            "Recovery preserves the drafted source.");
        Check.Equal(10, read.Snapshot.LastTurn?.InputTokens, "Recovery preserves input usage.");
        Check.Equal(20, read.Snapshot.LastTurn?.OutputTokens, "Recovery preserves output usage.");
        Check.True(
            read.Snapshot.LastTurn?.ActualUnits > 0,
            "Recovery preserves the settled units.");

        CompletionRecoveryResult second = await harness.ChatStore.RecoverCompletionDraftsAsync(
            cancellationToken);
        Check.Equal(0, second.Recovered, "A second recovery is a no-op.");
        Check.Equal(0, second.Removed, "A second recovery removes nothing.");

        int requestsAfter = harness.Handler.Requests;
        ChatRun replay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "DRAFT",
                    "draft-recovery-key"),
                cancellationToken));
        Check.NotNull(replay.Completed, "The recovered turn replays as completed.");
        Check.Equal(
            requestsAfter,
            harness.Handler.Requests,
            "Replay after recovery makes no provider call.");
        Console.WriteLine("PASS  completion draft recovery finalizes exactly once");
    }

    private static async Task CompletionDraftSaveFailureAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid directConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, directConversation);
        var directStore = new DelayedBeginTurnStore(harness.ChatStore)
        {
            BypassBeginGate = true,
            FailDraftSave = true,
        };
        var directChat = new ChatService(
            directStore,
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization);
        ChatRun direct = await ChatEvents.RunAsync(
            directChat.SendAsync(
                Fixtures.Send(
                    directConversation,
                    Guid.NewGuid(),
                    "DRAFT_DIRECT",
                    "draft-save-direct-key"),
                cancellationToken));
        Check.True(
            direct.Completed is not null && direct.Failed is null,
            "A draft-save failure does not fail a response that commits directly.");
        Check.Equal(1, directStore.DraftSaveAttempts, "The direct draft save failure was injected.");
        ChatTurnRecord? directTurn = await harness.ChatStore.ReadLatestTurnAsync(
            Fixtures.Owner,
            directConversation,
            cancellationToken);
        Check.NotNull(directTurn, "The direct-completion turn exists.");
        Check.Equal(
            ChatTurnStatus.Completed,
            directTurn!.Status,
            "The direct completion still completes the turn after a draft failure.");
        Check.Equal(
            0L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                directTurn.TurnId,
                cancellationToken),
            "No draft remains after a direct completion.");

        Guid failedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, failedConversation);
        var failedStore = new DelayedBeginTurnStore(harness.ChatStore)
        {
            BypassBeginGate = true,
            FailDraftSave = true,
            FailCompletion = true,
        };
        var failedChat = new ChatService(
            failedStore,
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization);
        ChatRun failed = await ChatEvents.RunAsync(
            failedChat.SendAsync(
                Fixtures.Send(
                    failedConversation,
                    Guid.NewGuid(),
                    "DRAFT_FAILED",
                    "draft-save-failed-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.StoreFailure,
            failed.Failed?.Failure.Code,
            "A completion failure after a draft-save failure reports StoreFailure.");
        Check.True(failed.Completed is null, "No assistant output is stored when both writes fail.");
        Check.Equal(1, failedStore.DraftSaveAttempts, "The failed draft save was attempted once.");
        Check.Equal(1, failedStore.CompletionAttempts, "The direct completion was still attempted.");
        Check.True(
            failed.Failed!.Failure.Message.Contains("recovery draft", StringComparison.Ordinal),
            "The failure surfaces that no recovery draft was staged.");
        Check.True(
            !failed.Failed.Failure.ReservationRetained,
            "The settled reservation is not reported as retained.");
        string? reservationId = failed.Failed.Failure.ReservationId;
        Check.NotNull(reservationId, "The settled completion reports its reservation id.");
        Check.Equal(
            "Settled",
            await ReadReservationStateAsync(
                harness.ConnectionString,
                reservationId!,
                cancellationToken),
            "The ledger remains settled when both draft and completion writes fail.");
        ChatTurnRecord? failedTurn = await harness.ChatStore.ReadLatestTurnAsync(
            Fixtures.Owner,
            failedConversation,
            cancellationToken);
        Check.NotNull(failedTurn, "The failed turn exists.");
        Check.Equal(
            ChatTurnStatus.Failed,
            failedTurn!.Status,
            "The failed turn is finalized as Failed when no draft exists.");
        Check.Equal(
            0L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                failedTurn.TurnId,
                cancellationToken),
            "No draft exists after both writes fail.");
        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            failedConversation,
            cancellationToken);
        Check.Equal(1, read.Snapshot?.Messages.Count, "The failed turn stores only the user message.");
        Check.True(
            read.Snapshot?.LastTurn?.ReservationRetained == false,
            "The failed turn records that the settled reservation is not retained.");
        Console.WriteLine("PASS  completion draft save failures are surfaced without losing direct completions");
    }

    private static async Task CompletionDraftEdgeCasesAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid completedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, completedConversation);
        ChatRun completed = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    completedConversation,
                    Guid.NewGuid(),
                    "draft-completed",
                    "draft-completed-key"),
                cancellationToken));
        Check.NotNull(completed.Completed, "The completed-draft fixture turn completes.");
        ChatTurnRecord? completedTurn = await harness.ChatStore.ReadLatestTurnAsync(
            Fixtures.Owner,
            completedConversation,
            cancellationToken);
        Check.NotNull(completedTurn, "The completed-draft fixture turn exists.");
        await InsertCompletionDraftAsync(
            harness.ConnectionString,
            completedTurn!,
            completed.Completed!.AssistantMessage,
            completed.Completed.Usage,
            completed.Completed.ActualUnits,
            completedTurn!.ReservationId,
            cancellationToken);
        Check.Equal(
            1L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                completedTurn!.TurnId,
                cancellationToken),
            "The completed-draft fixture stores a leftover draft.");

        CompletionRecoveryResult removed = await harness.ChatStore.RecoverCompletionDraftsAsync(
            cancellationToken);
        Check.Equal(1, removed.Removed, "Recovery removes a draft for a completed turn.");
        Check.Equal(0, removed.Recovered, "A completed turn is not completed twice.");
        Check.Equal(
            0L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                completedTurn!.TurnId,
                cancellationToken),
            "The completed turn's leftover draft is removed.");
        ConversationReadResult after = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            completedConversation,
            cancellationToken);
        Check.Equal(2, after.Snapshot?.Messages.Count, "Removing a draft does not duplicate messages.");

        Guid failedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, failedConversation);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid messageId = Guid.NewGuid();
        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            failedConversation,
            messageId,
            "draft-conflict-key",
            messageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var userMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            failedConversation,
            messageId,
            ChatMessageRole.User,
            "draft conflict",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            turn,
            userMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The draft-conflict turn starts.");
        ChatTurnRecord pending = began.Turn
            ?? throw new CheckFailedException("The draft-conflict turn was not returned.");
        var assistant = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            failedConversation,
            Guid.NewGuid(),
            ChatMessageRole.Assistant,
            "draft conflict answer",
            [],
            now,
            0);
        await harness.ChatStore.SaveCompletionDraftAsync(
            pending,
            assistant,
            new ChatUsage(1, 1),
            1,
            cancellationToken);
        await harness.ChatStore.FailTurnAsync(
            pending,
            ChatTurnStatus.Cancelled,
            ChatErrorCode.Cancelled,
            null,
            false,
            cancellationToken);

        CompletionRecoveryResult conflict = await harness.ChatStore.RecoverCompletionDraftsAsync(
            cancellationToken);
        Check.Equal(1, conflict.Conflicts, "A draft for a terminal turn is a conflict.");
        Check.Equal(0, conflict.Recovered, "A terminal turn is not overwritten by recovery.");
        Check.Equal(
            1L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                pending.TurnId,
                cancellationToken),
            "A conflicting draft remains for operator review.");
        Check.True(
            await DraftMarkedRecoveredAsync(
                harness.ConnectionString,
                pending.TurnId,
                cancellationToken),
            "A conflicting draft records the recovery attempt.");
        ChatTurnRecord? terminal = await harness.ChatStore.ReadLatestTurnAsync(
            Fixtures.Owner,
            failedConversation,
            cancellationToken);
        Check.Equal(
            ChatTurnStatus.Cancelled,
            terminal?.Status,
            "Recovery preserves the terminal turn status.");
        Console.WriteLine("PASS  completion drafts respect completed and terminal turns");
    }

    private static async Task<bool> DraftMarkedRecoveredAsync(
        string connectionString,
        Guid turnId,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT recovered_at IS NOT NULL FROM sereinwhile.chat_completion_draft WHERE turn_id = @turn",
            connection);
        command.Parameters.AddWithValue("turn", turnId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async Task DraftSweepGuardAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        DateTimeOffset now = harness.Clock.UtcNow;
        Guid messageId = Guid.NewGuid();
        var turn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            "draft-sweep-key",
            messageId,
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var userMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            conversationId,
            messageId,
            ChatMessageRole.User,
            "draft sweep",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            turn,
            userMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The sweep-guard turn starts.");
        ChatTurnRecord pending = began.Turn
            ?? throw new CheckFailedException("The sweep-guard turn was not returned.");
        await harness.ChatStore.SaveCompletionDraftAsync(
            pending,
            new ChatMessageRecord(
                Fixtures.Owner,
                Fixtures.AgentMain,
                conversationId,
                Guid.NewGuid(),
                ChatMessageRole.Assistant,
                "draft sweep answer",
                [],
                now,
                0),
            new ChatUsage(1, 1),
            1,
            cancellationToken);

        await harness.ChatStore.FailStaleTurnsAsync(DateTimeOffset.MaxValue, cancellationToken);
        ChatTurnRecord? preserved = await harness.ChatStore.ReadTurnByKeyAsync(
            Fixtures.Owner,
            conversationId,
            "draft-sweep-key",
            cancellationToken);
        Check.Equal(
            ChatTurnStatus.Pending,
            preserved?.Status,
            "The stale sweep preserves a turn that has a completion draft.");
        Check.Equal(
            1L,
            await CountCompletionDraftsAsync(
                harness.ConnectionString,
                pending.TurnId,
                cancellationToken),
            "The preserved turn keeps its completion draft.");

        await harness.ChatStore.DeleteCompletionDraftAsync(pending, cancellationToken);
        await harness.ChatStore.FailTurnAsync(
            pending,
            ChatTurnStatus.Cancelled,
            ChatErrorCode.Cancelled,
            null,
            false,
            cancellationToken);
        Console.WriteLine("PASS  stale sweep preserves a turn with a completion draft");
    }

    private static async Task InsertCompletionDraftAsync(
        string connectionString,
        ChatTurnRecord turn,
        ChatMessageRecord assistant,
        ChatUsage usage,
        long actualUnits,
        string? reservationId,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.chat_completion_draft
                (turn_id, owner_user_id, agent_id, conversation_id,
                 assistant_message_id, reservation_id, content, sources_json,
                 input_tokens, output_tokens, actual_units, created_at, recovered_at)
            VALUES
                (@turn, @owner, @agent, @conversation, @assistant, @reservation,
                 @content, @sources, @input, @output, @units, @created, NULL)
            """,
            connection);
        command.Parameters.AddWithValue("turn", turn.TurnId);
        command.Parameters.AddWithValue("owner", turn.OwnerUserId);
        command.Parameters.AddWithValue("agent", turn.AgentId);
        command.Parameters.AddWithValue("conversation", turn.ConversationId);
        command.Parameters.AddWithValue("assistant", assistant.MessageId);
        command.Parameters.AddWithValue("reservation", (object?)reservationId ?? DBNull.Value);
        command.Parameters.AddWithValue("content", assistant.Content);
        command.Parameters.AddWithValue("sources", JsonSerializer.Serialize(assistant.Sources));
        command.Parameters.AddWithValue("input", usage.InputTokens);
        command.Parameters.AddWithValue("output", usage.OutputTokens);
        command.Parameters.AddWithValue("units", actualUnits);
        command.Parameters.AddWithValue("created", assistant.CreatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> CountCompletionDraftsAsync(
        string connectionString,
        Guid turnId,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM sereinwhile.chat_completion_draft WHERE turn_id = @turn",
            connection);
        command.Parameters.AddWithValue("turn", turnId);
        return (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    private static async Task WaitForChatTurnUpdateWaiterAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND wait_event_type = 'Lock'
                  AND query LIKE '%UPDATE sereinwhile.chat_turn%'
                """,
                connection);
            long waiting = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(50, cancellationToken);
        }

        throw new CheckFailedException(
            "The completion did not block on the chat turn row lock.");
    }

    private static async Task<bool> ThrowsStoreFailureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return false;
        }
        catch (ChatStoreException)
        {
            return true;
        }
    }

    private static async Task IsolationAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        ChatAgentListResult otherRoster = await harness.Chat.ListAgentsAsync(
            Fixtures.OtherOwner,
            cancellationToken);
        Check.True(otherRoster.Succeeded && otherRoster.Agents.Count == 0, "Another owner sees no Agents.");

        ConversationReadResult otherRead = await harness.Chat.GetConversationAsync(
            Fixtures.OtherOwner,
            Fixtures.ConversationMain,
            cancellationToken);
        Check.True(!otherRead.Found, "Another owner cannot read the conversation.");

        ConversationListResult otherList = await harness.Chat.ListConversationsAsync(
            Fixtures.OtherOwner,
            Fixtures.AgentMain,
            cancellationToken);
        Check.True(!otherList.Succeeded, "Another owner cannot list the Agent's conversations.");

        ChatRun otherSend = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                new SendMessageCommand(
                    Fixtures.OtherOwner,
                    Fixtures.ConversationMain,
                    Guid.NewGuid(),
                    "cross-owner",
                    $"cross-owner-{Guid.NewGuid():N}",
                    TimeSpan.FromSeconds(5),
                    Fixtures.MaxOutputTokens),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.ConversationNotFound,
            otherSend.Failed?.Failure.Code,
            "A cross-owner send is reported as not found.");

        await harness.CreateConversationAsync(Fixtures.AgentRestart, Fixtures.ConversationRestart);
        var mismatchedTurn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            Fixtures.ConversationRestart,
            Guid.NewGuid(),
            "cross-agent-key",
            Guid.NewGuid(),
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            harness.Clock.UtcNow,
            harness.Clock.UtcNow);
        var mismatchedMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentMain,
            Fixtures.ConversationRestart,
            mismatchedTurn.UserMessageId,
            ChatMessageRole.User,
            "cross-agent",
            [],
            harness.Clock.UtcNow,
            0);
        BeginTurnResult mismatch = await harness.ChatStore.BeginTurnAsync(
            mismatchedTurn,
            mismatchedMessage,
            cancellationToken);
        Check.Equal(
            BeginTurnOutcome.AgentMismatch,
            mismatch.Outcome,
            "A conversation cannot be used under another Agent.");

        CreateConversationResult duplicate = await harness.Chat.CreateConversationAsync(
            new CreateConversationCommand(
                Fixtures.Owner,
                Fixtures.AgentMain,
                Fixtures.ConversationRestart,
                "wrong agent"),
            cancellationToken);
        Check.Equal(
            ChatErrorCode.IdempotencyConflict,
            duplicate.Error,
            "A conversation id already owned by another Agent is a typed conflict.");
        Console.WriteLine("PASS  cross-owner and cross-Agent isolation");
    }

    private static async Task PausedAgentAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        await harness.CreateConversationAsync(Fixtures.AgentPaused, Fixtures.ConversationPaused);
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationPaused,
                    Guid.NewGuid(),
                    "Hello paused",
                    "paused-key"),
                cancellationToken));
        Check.NotNull(run.Accepted, "The user message is persisted before the lifecycle gate.");
        Check.NotNull(run.Failed, "A paused Agent fails closed.");
        Check.Equal(ChatErrorCode.AgentPaused, run.Failed!.Failure.Code, "The failure is a typed AgentPaused.");
        Check.True(run.Completed is null, "No assistant output is persisted for a paused Agent.");
        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationPaused,
            cancellationToken);
        Check.Equal(1, read.Snapshot?.Messages.Count, "Only the user message is stored.");
        Check.Equal(ChatTurnStatus.Failed, read.Snapshot?.LastTurn?.Status, "The turn records the failure.");
        Check.Equal(ChatErrorCode.AgentPaused, read.Snapshot?.LastTurn?.Error, "The failure code is durable.");
        Console.WriteLine("PASS  paused Agent fails closed with no assistant output");
    }

    private static async Task MissingRouteAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        await harness.CreateConversationAsync(Fixtures.AgentMissingRoute, Fixtures.ConversationMissingRoute);
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationMissingRoute,
                    Guid.NewGuid(),
                    "Hello route",
                    "missing-route-key"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.ConfigurationUnavailable,
            run.Failed?.Failure.Code,
            "A missing trusted route fails closed before provider work.");
        Check.True(run.Completed is null, "No assistant output is stored without a route.");
        Console.WriteLine("PASS  missing trusted route fails closed");
    }

    private static async Task BudgetDeniedAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        await harness.CreateConversationAsync(Fixtures.AgentTinyBudget, Fixtures.ConversationTiny);
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationTiny,
                    Guid.NewGuid(),
                    "Hello budget",
                    "tiny-budget-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.BudgetDenied, run.Failed?.Failure.Code, "An exhausted budget denies the request.");
        Check.True(run.Completed is null, "No assistant output is stored when budget is denied.");
        ChatBudgetResult budget = await harness.Chat.GetBudgetAsync(
            Fixtures.Owner,
            Fixtures.AgentTinyBudget,
            cancellationToken);
        Check.Equal(ChatErrorCode.None, budget.Error, "The tiny partition read has no store error.");
        Check.True(
            budget.Budget is null || budget.Budget.SettledActualUnits == 0,
            "No budget is settled for a denied request.");
        Console.WriteLine("PASS  exhausted budget fails closed");
    }

    private static async Task MalformedAndInterruptedAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid malformedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, malformedConversation);
        ChatRun malformed = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    malformedConversation,
                    Guid.NewGuid(),
                    "MALFORMED",
                    "malformed-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.ProviderFailure, malformed.Failed?.Failure.Code, "Malformed provider output is typed.");
        Check.Equal("MalformedResponse", malformed.Failed?.Failure.ProviderError, "The malformed response code is preserved.");
        Check.True(malformed.Failed!.Failure.ReservationRetained, "An ambiguous stream keeps its reservation held.");
        Check.True(malformed.Completed is null, "Malformed output is not persisted as an assistant message.");

        Guid interruptedConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, interruptedConversation);
        ChatRun interrupted = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    interruptedConversation,
                    Guid.NewGuid(),
                    "INTERRUPTED",
                    "interrupted-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.ProviderFailure, interrupted.Failed?.Failure.Code, "A stream without usage is typed.");
        Check.True(interrupted.Failed!.Failure.ReservationRetained, "Missing usage retains the reservation.");
        Check.True(interrupted.Completed is null, "An interrupted stream stores no assistant message.");
        Console.WriteLine("PASS  malformed and interrupted streams fail closed without assistant output");
    }

    private static async Task EmptyAndExcessUsageAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid emptyConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, emptyConversation);
        ChatRun empty = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(emptyConversation, Guid.NewGuid(), "EMPTY", "empty-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.EmptyResponse, empty.Failed?.Failure.Code, "An empty completion is rejected.");
        Check.True(empty.Completed is null, "An empty completion is not stored as assistant output.");
        Check.True(
            !empty.Failed!.Failure.ReservationRetained,
            "A settled empty completion does not retain budget.");
        ConversationReadResult emptyRead = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            emptyConversation,
            cancellationToken);
        Check.Equal(
            ChatTurnStatus.Failed,
            emptyRead.Snapshot?.LastTurn?.Status,
            "The empty completion leaves a failed turn.");
        Check.True(
            emptyRead.Snapshot?.LastTurn?.ReservationRetained == false,
            "The failed empty turn records that the settled reservation is not retained.");
        string? emptyReservationId = empty.Failed?.Failure.ReservationId;
        Check.NotNull(emptyReservationId, "The empty completion reports its reservation id.");
        Check.Equal(
            "Settled",
            await ReadReservationStateAsync(
                harness.ConnectionString,
                emptyReservationId!,
                cancellationToken),
            "The empty completion's reservation is settled, not held.");

        Guid bigConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, bigConversation);
        ChatRun big = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(bigConversation, Guid.NewGuid(), "BIGUSAGE", "big-usage-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.ProviderFailure, big.Failed?.Failure.Code, "Usage above the reservation is rejected.");
        Check.True(big.Failed!.Failure.ReservationRetained, "Excess usage leaves the reservation held for reconciliation.");
        Check.True(big.Completed is null, "Excess usage is not stored as assistant output.");

        Guid hugeConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, hugeConversation);
        ChatRun huge = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(hugeConversation, Guid.NewGuid(), "HUGE", "huge-response-key"),
                cancellationToken));
        Check.Equal(ChatErrorCode.ProviderFailure, huge.Failed?.Failure.Code, "An oversized response is rejected.");
        Check.True(huge.Failed!.Failure.ReservationRetained, "An oversized response keeps its reservation held.");
        Check.True(huge.Completed is null, "An oversized response is not stored as assistant output.");
        Check.Equal(0, huge.Deltas.Count, "No oversized delta is emitted before the cap is enforced.");
        Console.WriteLine("PASS  empty, over-reservation and oversized output are rejected");
    }

    private static async Task CancellationAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(Fixtures.AgentMain, conversationId);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(conversationId, Guid.NewGuid(), "CANCEL", "cancel-key"),
                cancellation.Token));
        Check.True(run.Completed is null, "A cancelled stream stores no assistant output.");
        Check.True(
            run.Failed is null || run.Failed.Failure.Code == ChatErrorCode.Cancelled,
            "Caller cancellation is either silent or a typed Cancelled terminal event.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.Equal(1, read.Snapshot?.Messages.Count, "The user message survives cancellation.");
        Check.Equal(ChatTurnStatus.Cancelled, read.Snapshot?.LastTurn?.Status, "The turn is marked cancelled.");
        Check.Equal(ChatErrorCode.Cancelled, read.Snapshot?.LastTurn?.Error, "The cancellation code is durable.");
        Check.True(read.Snapshot?.LastTurn?.ReservationRetained == true, "A started provider call retains its reservation.");
        Console.WriteLine("PASS  caller cancellation stores the user turn only and retains the reservation");
    }

    private static async Task ReservationLinkFailureAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        Guid agentId = Guid.NewGuid();
        Guid conversationId = Guid.NewGuid();
        await harness.CreateAvailableAsync(agentId, "Reservation link agent");
        await harness.CreateConversationAsync(agentId, conversationId);

        var chat = new ChatService(
            new ReservationRecordingFailureStore(harness.ChatStore),
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization);
        int before = harness.Handler.Requests;
        ChatRun run = await ChatEvents.RunAsync(
            chat.SendAsync(
                new SendMessageCommand(
                    Fixtures.Owner,
                    conversationId,
                    Guid.NewGuid(),
                    "Hello reservation link",
                    "reservation-link-failure-key",
                    TimeSpan.FromSeconds(5),
                    Fixtures.MaxOutputTokens),
                cancellationToken));
        Check.NotNull(run.Accepted, "The user turn is accepted before the reservation linkage.");
        Check.True(
            run.Started is null,
            "The started event is withheld when the durable reservation linkage fails.");
        Check.True(run.Completed is null, "No assistant output is persisted when the linkage fails.");
        Check.Equal(
            ChatErrorCode.StoreFailure,
            run.Failed?.Failure.Code,
            "A failed reservation linkage is a typed store failure.");
        Check.True(
            run.Failed!.Failure.ReservationRetained,
            "The unstarted provider reservation is reported as held.");
        Check.True(
            run.Failed.Failure.ReservationId is not null,
            "The held reservation id is reported even though its linkage was not stored.");
        Check.True(
            run.Failed.Failure.UserMessagePersisted,
            "The user message is reported as persisted.");
        Check.Equal(
            before,
            harness.Handler.Requests,
            "No provider request is made after the reservation linkage fails.");

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.Equal(1, read.Snapshot?.Messages.Count, "Only the user message survives the linkage failure.");
        Check.Equal(
            ChatTurnStatus.Failed,
            read.Snapshot?.LastTurn?.Status,
            "The turn is terminal after the linkage failure.");
        Check.Equal(
            ChatErrorCode.StoreFailure,
            read.Snapshot?.LastTurn?.Error,
            "The linkage failure is durable.");
        Check.Equal(
            run.Failed.Failure.ReservationId,
            read.Snapshot?.LastTurn?.ReservationId,
            "The terminal turn records the held reservation id.");
        Check.True(
            read.Snapshot?.LastTurn?.ReservationRetained == true,
            "The terminal turn reports the held reservation.");
        ChatBudgetResult budget = await harness.Chat.GetBudgetAsync(
            Fixtures.Owner,
            agentId,
            cancellationToken);
        Check.True(
            budget.Budget is not null && budget.Budget.ReservedUnits > 0,
            "The committed reservation remains held after the linkage failure.");
        Console.WriteLine("PASS  reservation linkage failure fails closed without provider work");
    }

    private static async Task SecretScanAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        long leaked = await DbScan.CountEverywhereAsync(
            harness.ConnectionString,
            Fixtures.CredentialSentinel,
            cancellationToken);
        Check.Equal(0L, leaked, "No persisted table contains the host credential value.");
        Check.True(
            harness.Handler.Bodies.All(body => !body.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal)),
            "No provider request body contains the host credential value.");
        Console.WriteLine("PASS  host credential never enters chat tables or provider bodies");
    }

    private static async Task ContextInjectionAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        var context = new StaticContextSource("user.timezone is Asia/Shanghai");
        var harness = Harness.Create(
            connectionString,
            ids: new TestIdGenerator("context"),
            context: context);
        Guid agentId = Guid.Parse("9a000000-0000-4000-8000-000000000002");
        Guid conversationId = Guid.Parse("9a000000-0000-4000-8000-000000000001");
        await harness.CreateAvailableAsync(agentId, "Context agent");
        await harness.CreateConversationAsync(agentId, conversationId);
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "What is my timezone?",
                    "context-injection-1")),
            cancellationToken);
        Check.True(
            run.Completed is not null,
            $"The context turn completes ({run.Failed?.Failure.Code}: {run.Failed?.Failure.Message}).");
        Check.Equal(1, harness.Handler.Bodies.Count, "The provider is called once.");
        string body = harness.Handler.Bodies[0];
        Check.True(
            body.Contains("Owner-scoped reference context", StringComparison.Ordinal),
            "The model request contains the bounded context block.");
        Check.True(
            body.Contains("Asia/Shanghai", StringComparison.Ordinal),
            "The model request contains the retrieved memory fact.");
        Console.WriteLine("PASS  context source injects bounded memory into the model request");
    }

    private static async Task ContextBoundsAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        string[] facts = Enumerable.Range(0, 10)
            .Select(index => $"fact-{index} " + new string((char)('a' + index), 1_500))
            .ToArray();
        var context = new StaticContextSource(facts);
        var harness = Harness.Create(
            connectionString,
            ids: new TestIdGenerator("bounds"),
            context: context);
        Guid agentId = Guid.Parse("9a000000-0000-4000-8000-000000000003");
        Guid conversationId = Guid.Parse("9a000000-0000-4000-8000-000000000004");
        await harness.CreateAvailableAsync(agentId, "Context bounds agent");
        await harness.CreateConversationAsync(agentId, conversationId);
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Bounded context",
                    "context-bounds-1")),
            cancellationToken);
        Check.True(run.Completed is not null, "The bounded context turn completes.");
        using JsonDocument body = JsonDocument.Parse(harness.Handler.Bodies[0]);
        JsonElement messages = body.RootElement.GetProperty("messages");
        string system = messages[0].GetProperty("content").GetString() ?? "";
        Check.True(system.Length <= 6_200, "The injected context block respects the total character cap.");
        Check.True(
            system.Split('\n').Length <= 9,
            "The injected context block respects the item cap.");
        Console.WriteLine("PASS  context source bounds items and characters");
    }

    private static async Task ImagePersistenceAndEffortAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        var modelOptions = new ChatModelOptions("medium", ["low", "medium", "high"]);
        var harness = Harness.Create(
            connectionString,
            ids: new TestIdGenerator($"image-{Guid.NewGuid():N}"),
            modelOptions: modelOptions);
        Guid agentId = Guid.NewGuid();
        await harness.CreateAvailableAsync(agentId, "Image effort agent", budget: 300_000);
        Guid conversationId = Guid.NewGuid();
        await harness.CreateConversationAsync(agentId, conversationId);

        ModelImage png = new("image/png", Fixtures.ImagePngBase64);
        ModelImage gif = Fixtures.Gif(Fixtures.ImageGifBase64);
        Guid userMessageId = Guid.NewGuid();
        int providerBefore = harness.Handler.Requests;
        ChatRun run = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    userMessageId,
                    "Describe images",
                    "image-high-key",
                    images: [png, gif],
                    reasoningEffort: "high"),
                cancellationToken));
        Check.NotNull(run.Accepted, "The image turn is accepted and persisted.");
        Check.NotNull(run.Completed, "The image turn completes.");
        Check.Equal(2, run.Accepted!.UserMessage.Images.Count, "The accepted user message reports both images.");
        Check.Equal("image/png", run.Accepted.UserMessage.Images[0].MediaType, "The first image media type is normalized.");
        Check.Equal(8, run.Accepted.UserMessage.Images[0].ByteLength, "The first image byte length is reported.");
        Check.Equal("image/gif", run.Accepted.UserMessage.Images[1].MediaType, "The second image media type is reported.");
        Check.Equal(1, harness.Handler.Requests - providerBefore, "One provider request is made for the image turn.");

        using (JsonDocument body = JsonDocument.Parse(harness.Handler.Bodies[harness.Handler.Bodies.Count - 1]))
        {
            Check.Equal(
                "high",
                body.RootElement.GetProperty("reasoning_effort").GetString() ?? string.Empty,
                "The per-request reasoning effort reaches the provider.");
            JsonElement messagesElement = body.RootElement.GetProperty("messages");
            JsonElement lastMessage = messagesElement[messagesElement.GetArrayLength() - 1];
            JsonElement content = lastMessage.GetProperty("content");
            Check.Equal(JsonValueKind.Array, content.ValueKind, "The image turn uses multimodal content.");
            Check.True(
                content.EnumerateArray().Any(part =>
                    part.GetProperty("type").GetString() == "image_url"
                    && part.GetProperty("image_url").GetProperty("url").GetString()
                        == $"data:image/png;base64,{Fixtures.ImagePngBase64}"),
                "The provider receives the PNG data URL.");
            Check.True(
                content.EnumerateArray().Any(part =>
                    part.GetProperty("type").GetString() == "image_url"
                    && part.GetProperty("image_url").GetProperty("url").GetString()
                        == $"data:image/gif;base64,{Fixtures.ImageGifBase64}"),
                "The provider receives the GIF data URL.");
        }

        ConversationReadResult read = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken);
        Check.Equal(2, read.Snapshot?.Messages.Count, "The image exchange is stored as two messages.");
        ChatMessageRecord storedUser = read.Snapshot!.Messages[0];
        Check.Equal(2, storedUser.Images.Count, "Conversation reads return image metadata.");
        Check.Equal(0, read.Snapshot.Messages[1].Images.Count, "Assistant messages have no images.");
        Check.Equal(
            run.Accepted.UserMessage.Images[0].ImageId,
            storedUser.Images[0].ImageId,
            "The persisted image id matches the accepted message metadata.");

        ChatImageReadResult imageRead = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            conversationId,
            userMessageId,
            storedUser.Images[0].ImageId,
            cancellationToken);
        Check.True(imageRead.Found && imageRead.Image is not null, "The owner can read the stored image bytes.");
        Check.Equal("image/png", imageRead.Image!.MediaType, "The stored image media type is preserved.");
        Check.True(
            imageRead.Image.Data.SequenceEqual(Convert.FromBase64String(Fixtures.ImagePngBase64)),
            "The stored image bytes match the uploaded bytes.");
        ChatImageReadResult gifRead = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            conversationId,
            userMessageId,
            storedUser.Images[1].ImageId,
            cancellationToken);
        Check.True(
            gifRead.Found
            && gifRead.Image is not null
            && gifRead.Image.Data.SequenceEqual(Convert.FromBase64String(Fixtures.ImageGifBase64)),
            "The second stored image bytes match the uploaded bytes.");

        ChatImageReadResult otherOwnerImage = await harness.Chat.GetMessageImageAsync(
            Fixtures.OtherOwner,
            conversationId,
            userMessageId,
            storedUser.Images[0].ImageId,
            cancellationToken);
        Check.Equal(
            ChatErrorCode.ImageNotFound,
            otherOwnerImage.Error,
            "A cross-owner image read is reported as not found.");
        ChatImageReadResult wrongImage = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            conversationId,
            userMessageId,
            Guid.NewGuid(),
            cancellationToken);
        Check.Equal(
            ChatErrorCode.ImageNotFound,
            wrongImage.Error,
            "An unknown image id is reported as not found.");
        ChatImageReadResult wrongMessage = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            conversationId,
            read.Snapshot.Messages[1].MessageId,
            storedUser.Images[0].ImageId,
            cancellationToken);
        Check.Equal(
            ChatErrorCode.ImageNotFound,
            wrongMessage.Error,
            "An image cannot be read through a different message id.");
        Check.True(
            await harness.ChatStore.ReadMessageImageAsync(
                Fixtures.Owner,
                Guid.NewGuid(),
                conversationId,
                userMessageId,
                storedUser.Images[0].ImageId,
                cancellationToken) is null,
            "A wrong Agent scope cannot read the image.");
        Check.True(
            await harness.ChatStore.ReadMessageImageAsync(
                Fixtures.OtherOwner,
                agentId,
                conversationId,
                userMessageId,
                storedUser.Images[0].ImageId,
                cancellationToken) is null,
            "A wrong owner scope cannot read the image.");

        int providerBeforeReplay = harness.Handler.Requests;
        ChatRun replay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Describe images",
                    "image-high-key",
                    images: [png, gif],
                    reasoningEffort: "high"),
                cancellationToken));
        Check.NotNull(replay.Completed, "The same-key image turn replays as completed.");
        Check.Equal(providerBeforeReplay, harness.Handler.Requests, "The image replay makes no provider call.");
        ChatRun imageConflict = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Describe images",
                    "image-high-key",
                    images: [png],
                    reasoningEffort: "high"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.IdempotencyConflict,
            imageConflict.Failed?.Failure.Code,
            "Reusing an idempotency key with different images is a conflict.");
        Check.Equal(providerBeforeReplay, harness.Handler.Requests, "The image conflict makes no provider call.");

        ChatRun defaultEffort = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Default effort",
                    "image-default-effort"),
                cancellationToken));
        Check.NotNull(defaultEffort.Completed, "The default-effort turn completes.");
        using (JsonDocument body = JsonDocument.Parse(harness.Handler.Bodies[harness.Handler.Bodies.Count - 1]))
        {
            Check.Equal(
                "medium",
                body.RootElement.GetProperty("reasoning_effort").GetString() ?? string.Empty,
                "An omitted effort uses the Host configured default.");
        }

        int providerBeforeInvalid = harness.Handler.Requests;
        int messageCountBeforeInvalid = (await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            conversationId,
            cancellationToken)).Snapshot?.Messages.Count ?? -1;
        ChatRun disabledEffort = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Disabled effort",
                    "image-invalid-effort",
                    reasoningEffort: "max"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.InvalidRequest,
            disabledEffort.Failed?.Failure.Code,
            "An effort outside the Host options is rejected.");
        ChatRun unsupportedEffort = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Unsupported effort",
                    "image-unsupported-effort",
                    reasoningEffort: "extreme"),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.InvalidRequest,
            unsupportedEffort.Failed?.Failure.Code,
            "An unsupported effort value is rejected.");
        ChatRun badDecode = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Bad image",
                    "image-bad-decode",
                    images: [new ModelImage("image/png", "A===")]),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.InvalidRequest,
            badDecode.Failed?.Failure.Code,
            "Malformed base64 image padding is rejected.");
        ChatRun tooMany = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    conversationId,
                    Guid.NewGuid(),
                    "Too many images",
                    "image-too-many",
                    images: [png, png, png, png, png]),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.InvalidRequest,
            tooMany.Failed?.Failure.Code,
            "More than four images is rejected.");
        Check.Equal(providerBeforeInvalid, harness.Handler.Requests, "Invalid image/effort requests make no provider call.");
        Check.Equal(
            messageCountBeforeInvalid,
            (await harness.Chat.GetConversationAsync(
                Fixtures.Owner,
                conversationId,
                cancellationToken)).Snapshot?.Messages.Count ?? -1,
            "Invalid image/effort requests persist no message.");

        Guid draftConversation = Guid.NewGuid();
        await harness.CreateConversationAsync(agentId, draftConversation);
        var faulty = new DelayedBeginTurnStore(harness.ChatStore)
        {
            BypassBeginGate = true,
            FailCompletion = true,
        };
        var draftChat = new ChatService(
            faulty,
            harness.AgentStore,
            harness.Control,
            harness.Execution,
            harness.Clock,
            Fixtures.Authorization,
            modelOptions: modelOptions);
        ChatRun draftFailed = await ChatEvents.RunAsync(
            draftChat.SendAsync(
                Fixtures.Send(
                    draftConversation,
                    Guid.NewGuid(),
                    "Draft with image",
                    "image-draft-key",
                    images: [png]),
                cancellationToken));
        Check.Equal(
            ChatErrorCode.StoreFailure,
            draftFailed.Failed?.Failure.Code,
            "The injected completion failure is reported for an image turn.");
        CompletionRecoveryResult recovery = await harness.ChatStore.RecoverCompletionDraftsAsync(cancellationToken);
        Check.Equal(1, recovery.Recovered, "Recovery completes the image turn draft.");
        ConversationReadResult recovered = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            draftConversation,
            cancellationToken);
        Check.Equal(2, recovered.Snapshot?.Messages.Count, "Recovery stores the assistant message for the image turn.");
        Check.Equal(1, recovered.Snapshot!.Messages[0].Images.Count, "Recovery preserves the user image metadata.");
        ChatImageReadResult recoveredImage = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            draftConversation,
            recovered.Snapshot.Messages[0].MessageId,
            recovered.Snapshot.Messages[0].Images[0].ImageId,
            cancellationToken);
        Check.True(
            recoveredImage.Found
            && recoveredImage.Image is not null
            && recoveredImage.Image.Data.SequenceEqual(Convert.FromBase64String(Fixtures.ImagePngBase64)),
            "Recovery preserves the user image bytes.");
        int providerAfterRecovery = harness.Handler.Requests;
        ChatRun recoveredReplay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    draftConversation,
                    Guid.NewGuid(),
                    "Draft with image",
                    "image-draft-key",
                    images: [png]),
                cancellationToken));
        Check.NotNull(recoveredReplay.Completed, "The recovered image turn replays as completed.");
        Check.Equal(providerAfterRecovery, harness.Handler.Requests, "The recovered image replay makes no provider call.");
        Console.WriteLine("PASS  image persistence, bounded validation, replay, recovery and per-request effort");
    }

    private static async Task SeedRestartAsync(
        Harness harness,
        CancellationToken cancellationToken)
    {
        await harness.CreateConversationAsync(Fixtures.AgentRestart, Fixtures.ConversationInterrupted);
        await harness.CreateConversationAsync(Fixtures.AgentRestart, Fixtures.ConversationStale);
        await harness.CreateConversationAsync(Fixtures.AgentRestart, Fixtures.ConversationStaleReserved);

        ChatRun completed = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationRestart,
                    Guid.NewGuid(),
                    "Hello restart",
                    Fixtures.RestartCompletedKey,
                    images: [new ModelImage("image/png", Fixtures.ImagePngBase64)]),
                cancellationToken));
        Check.NotNull(completed.Completed, "The restart conversation has a completed turn with an image.");

        ChatRun interrupted = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationInterrupted,
                    Guid.NewGuid(),
                    "INTERRUPTED",
                    Fixtures.RestartInterruptedKey),
                cancellationToken));
        Check.True(interrupted.Completed is null, "The restart interruption stores no assistant output.");

        DateTimeOffset now = harness.Clock.UtcNow;
        var staleTurn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            Fixtures.ConversationStale,
            Guid.NewGuid(),
            Fixtures.RestartStaleKey,
            Guid.NewGuid(),
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var staleMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            Fixtures.ConversationStale,
            staleTurn.UserMessageId,
            ChatMessageRole.User,
            "stale pending turn",
            [],
            now,
            0);
        BeginTurnResult began = await harness.ChatStore.BeginTurnAsync(
            staleTurn,
            staleMessage,
            cancellationToken);
        Check.Equal(BeginTurnOutcome.Started, began.Outcome, "The stale pending turn is seeded.");

        var reservedStaleTurn = new ChatTurnRecord(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            Fixtures.ConversationStaleReserved,
            Guid.NewGuid(),
            "restart-stale-reserved-key",
            Guid.NewGuid(),
            null,
            ChatTurnStatus.Pending,
            ChatErrorCode.None,
            null,
            false,
            null,
            null,
            null,
            now,
            now);
        var reservedStaleMessage = new ChatMessageRecord(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            Fixtures.ConversationStaleReserved,
            reservedStaleTurn.UserMessageId,
            ChatMessageRole.User,
            "stale reserved pending turn",
            [],
            now,
            0);
        BeginTurnResult reservedBegan = await harness.ChatStore.BeginTurnAsync(
            reservedStaleTurn,
            reservedStaleMessage,
            cancellationToken);
        Check.Equal(
            BeginTurnOutcome.Started,
            reservedBegan.Outcome,
            "The stale pending turn with a reservation is seeded.");
        await harness.ChatStore.RecordReservationAsync(
            reservedBegan.Turn!,
            "reservation-stale-fixture",
            cancellationToken);
        Console.WriteLine("PASS  restart fixtures seeded");
    }
}
