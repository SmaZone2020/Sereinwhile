using Sereinwhile.Chat;
using Sereinwhile.ModelProvider;

namespace SW0017.ChatChecks;

internal static class RestartChecks
{
    public static async Task RunAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        Environment.SetEnvironmentVariable(Fixtures.SecretKeyName, Fixtures.CredentialSentinel);
        var harness = Harness.Create(
            connectionString,
            ids: new TestIdGenerator($"verify-{Guid.NewGuid():N}"));

        ConversationReadResult completed = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationRestart,
            cancellationToken);
        Check.True(completed.Found && completed.Snapshot is not null, "The completed conversation survives restart.");
        Check.Equal(2, completed.Snapshot!.Messages.Count, "The completed exchange survives restart.");
        Check.Equal(1, completed.Snapshot.Messages[1].Sources.Count, "The typed source survives restart.");
        Check.Equal(1, completed.Snapshot.Messages[0].Images.Count, "The user image metadata survives restart.");
        ChatImageReadResult restartImage = await harness.Chat.GetMessageImageAsync(
            Fixtures.Owner,
            Fixtures.ConversationRestart,
            completed.Snapshot.Messages[0].MessageId,
            completed.Snapshot.Messages[0].Images[0].ImageId,
            cancellationToken);
        Check.True(
            restartImage.Found
            && restartImage.Image is not null
            && restartImage.Image.MediaType == "image/png"
            && restartImage.Image.Data.SequenceEqual(Convert.FromBase64String(Fixtures.ImagePngBase64)),
            "The persisted user image bytes survive restart.");
        Check.Equal(ChatTurnStatus.Completed, completed.Snapshot.LastTurn?.Status, "The completed turn survives restart.");

        ConversationListResult list = await harness.Chat.ListConversationsAsync(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            cancellationToken);
        Check.True(list.Succeeded, "The conversation list is readable after restart.");
        Check.True(
            list.Conversations.Any(item => item.ConversationId == Fixtures.ConversationRestart),
            "The completed conversation is present in the owner/Agent list after restart.");

        ConversationReadResult interrupted = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationInterrupted,
            cancellationToken);
        Check.True(interrupted.Found && interrupted.Snapshot is not null, "The interrupted conversation survives restart.");
        Check.Equal(1, interrupted.Snapshot!.Messages.Count, "Only the user message survives an interrupted stream.");
        Check.Equal(ChatTurnStatus.Failed, interrupted.Snapshot.LastTurn?.Status, "The interrupted turn is failed.");
        Check.Equal(ChatErrorCode.ProviderFailure, interrupted.Snapshot.LastTurn?.Error, "The interrupted error is typed.");
        Check.True(interrupted.Snapshot.LastTurn?.ReservationRetained == true, "The ambiguous reservation remains held.");

        ConversationReadResult stale = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationStale,
            cancellationToken);
        Check.Equal(ChatTurnStatus.Pending, stale.Snapshot?.LastTurn?.Status, "The pending turn survives restart.");

        int marked = await harness.ChatStore.FailStaleTurnsAsync(
            DateTimeOffset.MaxValue,
            cancellationToken);
        Check.Equal(2, marked, "Startup recovery marks every pending turn interrupted.");
        ConversationReadResult staleAfter = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationStale,
            cancellationToken);
        Check.Equal(ChatTurnStatus.Failed, staleAfter.Snapshot?.LastTurn?.Status, "The stale turn is failed.");
        Check.Equal(ChatErrorCode.Interrupted, staleAfter.Snapshot?.LastTurn?.Error, "The stale turn is typed interrupted.");
        Check.True(staleAfter.Snapshot?.LastTurn?.ReservationRetained == false, "A turn without a reservation is not marked retained.");

        ConversationReadResult reservedStaleAfter = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationStaleReserved,
            cancellationToken);
        Check.Equal(
            ChatTurnStatus.Failed,
            reservedStaleAfter.Snapshot?.LastTurn?.Status,
            "The stale turn with a reservation is failed.");
        Check.Equal(
            ChatErrorCode.Interrupted,
            reservedStaleAfter.Snapshot?.LastTurn?.Error,
            "The stale turn with a reservation is typed interrupted.");
        Check.True(
            reservedStaleAfter.Snapshot?.LastTurn?.ReservationRetained == false,
            "A stale turn with no matching durable reservation is not reported as retained.");
        Check.Equal(
            "reservation-stale-fixture",
            reservedStaleAfter.Snapshot?.LastTurn?.ReservationId,
            "The stale turn keeps its durable reservation id.");

        ChatBudgetResult budget = await harness.Chat.GetBudgetAsync(
            Fixtures.Owner,
            Fixtures.AgentRestart,
            cancellationToken);
        Check.True(budget.Succeeded && budget.Budget is not null, "The restart budget partition is readable.");
        Check.True(budget.Budget!.SettledActualUnits > 0, "The completed usage survives restart.");
        Check.True(budget.Budget.ReservedUnits > 0, "The interrupted reservation is still held after restart.");

        int beforeReplay = harness.Handler.Requests;
        ChatRun replay = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationRestart,
                    Guid.NewGuid(),
                    "Hello restart",
                    Fixtures.RestartCompletedKey,
                    images: [new ModelImage("image/png", Fixtures.ImagePngBase64)]),
                cancellationToken));
        Check.NotNull(replay.Completed, "The completed turn replays after restart.");
        Check.Equal(beforeReplay, harness.Handler.Requests, "The restart replay performs no provider call.");
        Check.Equal(
            completed.Snapshot.Messages[1].MessageId,
            replay.Completed!.AssistantMessage.MessageId,
            "The replay returns the stored assistant message.");

        ChatRun continued = await ChatEvents.RunAsync(
            harness.Chat.SendAsync(
                Fixtures.Send(
                    Fixtures.ConversationRestart,
                    Guid.NewGuid(),
                    "After restart",
                    $"after-restart-{Guid.NewGuid():N}"),
                cancellationToken));
        Check.True(
            continued.Completed is not null,
            $"The conversation continues after restart ({continued.Failed?.Failure.Code}: {continued.Failed?.Failure.Message}).");
        ConversationReadResult resumed = await harness.Chat.GetConversationAsync(
            Fixtures.Owner,
            Fixtures.ConversationRestart,
            cancellationToken);
        Check.Equal(4, resumed.Snapshot?.Messages.Count, "The resumed exchange is persisted.");

        long leaked = await DbScan.CountEverywhereAsync(
            harness.ConnectionString,
            Fixtures.CredentialSentinel,
            cancellationToken);
        Check.Equal(0L, leaked, "No table contains the host credential after restart.");

        Console.WriteLine("PASS  restart persistence, held reservation, stale-turn interruption and resume");
    }
}
