using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using Sereinwhile.Chat;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace SW0017.ChatChecks;

internal static class Fixtures
{
    public static readonly DateTimeOffset Start = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset GrantExpiry = Start.AddDays(300);

    public const string Owner = "owner-sw0017";
    public const string OtherOwner = "owner-sw0017-other";
    public const string Capability = "model.completion";
    public const string Operation = "invoke";
    public const string Purpose = "user-interaction";
    public const string ScopeId = "local";
    public const string Provider = "openai-compatible";
    public const string ModelId = "fixture-model";
    public const string MissingModelId = "missing-model";
    public const string SecretKeyName = "SEREINWHILE_SW0017_API_KEY";
    public const string CredentialSentinel = "sk-sw0017-SENTINEL-4c1e";
    public const long InputUnitsPerMillionTokens = 1_000_000;
    public const long OutputUnitsPerMillionTokens = 2_000_000;
    public const int MaxOutputTokens = 100;
    public const long DefaultBudget = 10_000;

    public static readonly Guid AgentMain = Guid.Parse("33333333-3333-4333-8333-000000000001");
    public static readonly Guid AgentPaused = Guid.Parse("33333333-3333-4333-8333-000000000002");
    public static readonly Guid AgentMissingRoute = Guid.Parse("33333333-3333-4333-8333-000000000003");
    public static readonly Guid AgentTinyBudget = Guid.Parse("33333333-3333-4333-8333-000000000004");
    public static readonly Guid AgentRestart = Guid.Parse("33333333-3333-4333-8333-000000000005");

    public static readonly Guid ConversationMain = Guid.Parse("44444444-4444-4444-8444-000000000001");
    public static readonly Guid ConversationPaused = Guid.Parse("44444444-4444-4444-8444-000000000002");
    public static readonly Guid ConversationMissingRoute = Guid.Parse("44444444-4444-4444-8444-000000000003");
    public static readonly Guid ConversationTiny = Guid.Parse("44444444-4444-4444-8444-000000000004");
    public static readonly Guid ConversationRestart = Guid.Parse("44444444-4444-4444-8444-000000000005");
    public static readonly Guid ConversationStale = Guid.Parse("44444444-4444-4444-8444-000000000006");
    public static readonly Guid ConversationInterrupted = Guid.Parse("44444444-4444-4444-8444-000000000007");
    public static readonly Guid ConversationStaleReserved = Guid.Parse("44444444-4444-4444-8444-000000000008");

    public const string RestartCompletedKey = "restart-completed-key";
    public const string RestartInterruptedKey = "restart-interrupted-key";
    public const string RestartStaleKey = "restart-stale-key";
    public const string ImagePngBase64 = "iVBORw0KGgo=";
    public const string ImageGifBase64 = "R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==";

    public static IReadOnlyList<ModelImage> Images(params string[] base64) =>
        base64.Select(data => new ModelImage("image/png", data)).ToArray();

    public static ModelImage Gif(string base64) => new("image/gif", base64);

    public static ModelProviderRoute Route => new(
        Provider,
        ModelId,
        new Uri("http://synthetic.local/v1/chat/completions"),
        SecretKeyName,
        new ModelPrice(InputUnitsPerMillionTokens, OutputUnitsPerMillionTokens));

    public static AgentModelConfiguration Model => new(Provider, ModelId, SecretKeyName);

    public static AgentModelConfiguration MissingModel => new(Provider, MissingModelId, SecretKeyName);

    public static GrantDefinition Grant(Guid agentId) => new(
        $"grant-{agentId:N}-chat",
        Capability,
        Operation,
        Purpose,
        ResourceScope.ForScope(ScopeId),
        GrantExpiry,
        ApprovalMode.PreApproved);

    public static BudgetAllocationDefinition Budget(long limit = DefaultBudget) =>
        new(BudgetCategory.UserInteraction, limit);

    public static CreateAgentCommand Create(
        Guid agentId,
        string name,
        AgentModelConfiguration? model = null,
        long budget = DefaultBudget) => new(
            Owner,
            agentId,
            $"cmd-{agentId:N}-create",
            name,
            model ?? Model,
            [Grant(agentId)],
            [Budget(budget)]);

    public static ChatAuthorizationOptions Authorization =>
        new(Capability, Operation, Purpose, ScopeId, BudgetCategory.UserInteraction, 1);

    public static SendMessageCommand Send(
        Guid conversationId,
        Guid messageId,
        string text,
        string idempotencyKey,
        TimeSpan? deadline = null,
        IReadOnlyList<ModelImage>? images = null,
        string? reasoningEffort = null) => new(
            Owner,
            conversationId,
            messageId,
            text,
            idempotencyKey,
            deadline ?? TimeSpan.FromSeconds(10),
            MaxOutputTokens,
            images,
            reasoningEffort);
}

internal sealed class TestClock : IPolicyClock
{
    public DateTimeOffset UtcNow { get; set; } = Fixtures.Start;
}

internal sealed class TestIdGenerator : IPolicyIdGenerator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private readonly string _tag;

    public TestIdGenerator(string tag)
    {
        _tag = tag;
    }

    public string NextId(string prefix)
    {
        lock (_gate)
        {
            _counters.TryGetValue(prefix, out int value);
            value++;
            _counters[prefix] = value;
            return $"{prefix}-{_tag}-{value.ToString("D6", CultureInfo.InvariantCulture)}";
        }
    }
}

/// <summary>
/// Test-only store decorator that fails the durable reservation linkage while
/// leaving every other chat operation on the real store. It proves the chat
/// boundary fails closed after the budget reservation already exists.
/// </summary>
internal sealed class ReservationRecordingFailureStore(IChatStore inner) : IChatStore
{
    private readonly IChatStore _inner = inner;

    public Task<ConversationRecord?> ReadConversationAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadConversationAsync(ownerUserId, conversationId, cancellationToken);

    public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default) =>
        _inner.ListConversationsAsync(ownerUserId, agentId, cancellationToken);

    public Task<CreateConversationResult> CreateConversationAsync(
        ConversationRecord conversation,
        CancellationToken cancellationToken = default) =>
        _inner.CreateConversationAsync(conversation, cancellationToken);

    public Task<IReadOnlyList<ChatMessageRecord>> ReadMessagesAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadMessagesAsync(ownerUserId, agentId, conversationId, cancellationToken);

    public Task<ChatMessageImageData?> ReadMessageImageAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        Guid messageId,
        Guid imageId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadMessageImageAsync(
            ownerUserId,
            agentId,
            conversationId,
            messageId,
            imageId,
            cancellationToken);

    public Task<ChatTurnRecord?> ReadTurnByKeyAsync(
        string ownerUserId,
        Guid conversationId,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        _inner.ReadTurnByKeyAsync(ownerUserId, conversationId, idempotencyKey, cancellationToken);

    public Task<ChatTurnRecord?> ReadLatestTurnAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadLatestTurnAsync(ownerUserId, conversationId, cancellationToken);

    public Task<BeginTurnResult> BeginTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord userMessage,
        CancellationToken cancellationToken = default) =>
        _inner.BeginTurnAsync(turn, userMessage, cancellationToken);

    public Task<ChatMessageRecord> CompleteTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default) =>
        _inner.CompleteTurnAsync(turn, assistantMessage, usage, actualUnits, cancellationToken);

    public Task FailTurnAsync(
        ChatTurnRecord turn,
        ChatTurnStatus status,
        ChatErrorCode error,
        string? reservationId,
        bool reservationRetained,
        CancellationToken cancellationToken = default) =>
        _inner.FailTurnAsync(turn, status, error, reservationId, reservationRetained, cancellationToken);

    public Task RecordReservationAsync(
        ChatTurnRecord turn,
        string reservationId,
        CancellationToken cancellationToken = default) =>
        throw new ChatStoreException("The durable reservation linkage could not be recorded.");

    public Task<int> FailStaleTurnsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default) =>
        _inner.FailStaleTurnsAsync(olderThan, cancellationToken);

    public Task SaveCompletionDraftAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default) =>
        _inner.SaveCompletionDraftAsync(
            turn,
            assistantMessage,
            usage,
            actualUnits,
            cancellationToken);

    public Task DeleteCompletionDraftAsync(
        ChatTurnRecord turn,
        CancellationToken cancellationToken = default) =>
        _inner.DeleteCompletionDraftAsync(turn, cancellationToken);

    public Task<CompletionRecoveryResult> RecoverCompletionDraftsAsync(
        CancellationToken cancellationToken = default) =>
        _inner.RecoverCompletionDraftsAsync(cancellationToken);
}

/// <summary>
/// Test-only store decorator that pauses BeginTurn after the caller has read
/// its preflight history. It lets a test complete another turn in the window
/// between that read and the turn lock.
/// </summary>
internal sealed class DelayedBeginTurnStore(IChatStore inner) : IChatStore
{
    private readonly IChatStore _inner = inner;
    private readonly TaskCompletionSource<bool> _entered =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Entered => _entered.Task;

    public bool BypassBeginGate { get; set; }

    public bool FailCompletion { get; set; }

    public int CompletionAttempts { get; private set; }

    public bool FailDraftSave { get; set; }

    public int DraftSaveAttempts { get; private set; }

    public void Release() => _release.TrySetResult(true);

    public Task<ConversationRecord?> ReadConversationAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadConversationAsync(ownerUserId, conversationId, cancellationToken);

    public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default) =>
        _inner.ListConversationsAsync(ownerUserId, agentId, cancellationToken);

    public Task<CreateConversationResult> CreateConversationAsync(
        ConversationRecord conversation,
        CancellationToken cancellationToken = default) =>
        _inner.CreateConversationAsync(conversation, cancellationToken);

    public Task<IReadOnlyList<ChatMessageRecord>> ReadMessagesAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadMessagesAsync(ownerUserId, agentId, conversationId, cancellationToken);

    public Task<ChatMessageImageData?> ReadMessageImageAsync(
        string ownerUserId,
        Guid agentId,
        Guid conversationId,
        Guid messageId,
        Guid imageId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadMessageImageAsync(
            ownerUserId,
            agentId,
            conversationId,
            messageId,
            imageId,
            cancellationToken);

    public Task<ChatTurnRecord?> ReadTurnByKeyAsync(
        string ownerUserId,
        Guid conversationId,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        _inner.ReadTurnByKeyAsync(ownerUserId, conversationId, idempotencyKey, cancellationToken);

    public Task<ChatTurnRecord?> ReadLatestTurnAsync(
        string ownerUserId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        _inner.ReadLatestTurnAsync(ownerUserId, conversationId, cancellationToken);

    public async Task<BeginTurnResult> BeginTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord userMessage,
        CancellationToken cancellationToken = default)
    {
        if (BypassBeginGate)
        {
            return await _inner.BeginTurnAsync(turn, userMessage, cancellationToken).ConfigureAwait(false);
        }

        _entered.TrySetResult(true);
        await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await _inner.BeginTurnAsync(turn, userMessage, cancellationToken).ConfigureAwait(false);
    }

    public Task<ChatMessageRecord> CompleteTurnAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default)
    {
        if (FailCompletion)
        {
            CompletionAttempts++;
            throw new ChatStoreException("Injected completion failure.");
        }

        return _inner.CompleteTurnAsync(turn, assistantMessage, usage, actualUnits, cancellationToken);
    }

    public Task FailTurnAsync(
        ChatTurnRecord turn,
        ChatTurnStatus status,
        ChatErrorCode error,
        string? reservationId,
        bool reservationRetained,
        CancellationToken cancellationToken = default) =>
        _inner.FailTurnAsync(turn, status, error, reservationId, reservationRetained, cancellationToken);

    public Task RecordReservationAsync(
        ChatTurnRecord turn,
        string reservationId,
        CancellationToken cancellationToken = default) =>
        _inner.RecordReservationAsync(turn, reservationId, cancellationToken);

    public Task<int> FailStaleTurnsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default) =>
        _inner.FailStaleTurnsAsync(olderThan, cancellationToken);

    public Task SaveCompletionDraftAsync(
        ChatTurnRecord turn,
        ChatMessageRecord assistantMessage,
        ChatUsage usage,
        long actualUnits,
        CancellationToken cancellationToken = default)
    {
        if (FailDraftSave)
        {
            DraftSaveAttempts++;
            throw new ChatStoreException("Injected completion draft save failure.");
        }

        return _inner.SaveCompletionDraftAsync(
            turn,
            assistantMessage,
            usage,
            actualUnits,
            cancellationToken);
    }

    public Task DeleteCompletionDraftAsync(
        ChatTurnRecord turn,
        CancellationToken cancellationToken = default) =>
        _inner.DeleteCompletionDraftAsync(turn, cancellationToken);

    public Task<CompletionRecoveryResult> RecoverCompletionDraftsAsync(
        CancellationToken cancellationToken = default) =>
        _inner.RecoverCompletionDraftsAsync(cancellationToken);
}

internal sealed class Harness
{
    private Harness(
        string connectionString,
        ScenarioHandler handler,
        TestClock clock,
        TestIdGenerator ids,
        bool includeRoute,
        IChatContextSource? context,
        ChatModelOptions? modelOptions)
    {
        ConnectionString = connectionString;
        Handler = handler;
        Clock = clock;
        Ids = ids;
        AgentStore = new AgentControlStore(connectionString);
        Control = new AgentControlService(AgentStore, clock, ids);
        ChatStore = new ChatStore(connectionString);
        Ledger = new ExecutionLedgerStore(connectionString);
        var provider = new OpenAiCompatibleModelProvider(
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan });
        Execution = new ModelExecutionService(
            AgentStore,
            Ledger,
            provider,
            new ConfiguredProviderRouteResolver(includeRoute ? [Fixtures.Route] : []),
            new EnvironmentProviderSecretResolver(),
            clock,
            ids);
        Chat = new ChatService(
            ChatStore,
            AgentStore,
            Control,
            Execution,
            clock,
            Fixtures.Authorization,
            context,
            modelOptions: modelOptions);
    }

    public string ConnectionString { get; }

    public ScenarioHandler Handler { get; }

    public TestClock Clock { get; }

    public TestIdGenerator Ids { get; }

    public AgentControlStore AgentStore { get; }

    public AgentControlService Control { get; }

    public ChatStore ChatStore { get; }

    public ExecutionLedgerStore Ledger { get; }

    public ModelExecutionService Execution { get; }

    public ChatService Chat { get; }

    public static Harness Create(
        string connectionString,
        ScenarioHandler? handler = null,
        TestClock? clock = null,
        TestIdGenerator? ids = null,
        bool includeRoute = true,
        IChatContextSource? context = null,
        ChatModelOptions? modelOptions = null) =>
        new(
            connectionString,
            handler ?? new ScenarioHandler(),
            clock ?? new TestClock(),
            ids ?? new TestIdGenerator("checks"),
            includeRoute,
            context,
            modelOptions);

    public async Task CreateAvailableAsync(
        Guid agentId,
        string name,
        AgentModelConfiguration? model = null,
        long budget = Fixtures.DefaultBudget)
    {
        AgentCommandResult created = await Control.CreateAgentAsync(
            Fixtures.Create(agentId, name, model, budget));
        Check.True(created.Succeeded, $"{name}: the Agent is created ({created.Error}).");
        AgentCommandResult resumed = await Control.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.Owner,
                agentId,
                $"cmd-{agentId:N}-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, $"{name}: the Agent is available ({resumed.Error}).");
    }

    public async Task<ConversationRecord> CreateConversationAsync(Guid agentId, Guid conversationId)
    {
        CreateConversationResult created = await Chat.CreateConversationAsync(
            new CreateConversationCommand(Fixtures.Owner, agentId, conversationId, "Fixture conversation"));
        Check.True(created.Succeeded && created.Conversation is not null, $"The conversation is created ({created.Error}).");
        return created.Conversation!;
    }
}

internal sealed class StaticContextSource(params string[] facts) : IChatContextSource
{
    public ValueTask<IReadOnlyList<ChatContextItem>> ReadAsync(
        string ownerUserId,
        Guid agentId,
        string query,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ChatContextItem> items = facts
            .Select(fact => new ChatContextItem("memory", fact))
            .ToArray();
        return ValueTask.FromResult(items);
    }
}

/// <summary>
/// Deterministic synthetic provider. The last user message selects a scenario;
/// every response is generated locally and no external service is contacted. The
/// OpenAI-compatible adapter and the full execution/policy/budget path still run.
/// </summary>
internal sealed class ScenarioHandler : HttpMessageHandler
{
    private readonly List<string> _bodies = [];
    private int _requests;

    public int Requests => Volatile.Read(ref _requests);

    public IReadOnlyList<string> Bodies => _bodies;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        lock (_bodies)
        {
            _bodies.Add(body);
        }

        string text = LastUserText(body);
        if (text.Contains("CANCEL", StringComparison.Ordinal))
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        if (text.Contains("ERROR", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        string payload = text switch
        {
            var value when value.Contains("MALFORMED", StringComparison.Ordinal) =>
                Sse.Data("{not-json") + Sse.Done,
            var value when value.Contains("INTERRUPTED", StringComparison.Ordinal) =>
                Sse.Text("partial") + Sse.Finish("stop") + Sse.Done,
            var value when value.Contains("EMPTY", StringComparison.Ordinal) =>
                Sse.Finish("stop") + Sse.Usage(10, 20) + Sse.Done,
            var value when value.Contains("BIGUSAGE", StringComparison.Ordinal) =>
                Sse.Text("too much") + Sse.Finish("stop") + Sse.Usage(100_000, 100_000) + Sse.Done,
            var value when value.Contains("HUGE", StringComparison.Ordinal) =>
                Sse.Text(new string('x', 1_000_001)) + Sse.Finish("stop") + Sse.Usage(10, 20) + Sse.Done,
            var value when value.Contains("LONG", StringComparison.Ordinal) =>
                Sse.Text(
                    "Synthetic long response with a long URL https://example.invalid/runtime/"
                    + "synthetic-long-response?token=abcdefghijklmnopqrstuvwxyz0123456789 "
                    + "and an unbroken token "
                    + "abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz0123456789.")
                + Sse.Source("Synthetic runtime reference", "https://example.invalid/reference/runtime")
                + Sse.Source("Invalid source", "javascript:alert(1)")
                + Sse.Finish("stop")
                + Sse.Usage(10, 20)
                + Sse.Done,
            _ =>
                Sse.Text("Synthetic ")
                + Sse.Text("answer.")
                + Sse.Source("Synthetic runtime reference", "https://example.invalid/reference/runtime")
                + Sse.Source("Invalid source", "javascript:alert(1)")
                + Sse.Finish("stop")
                + Sse.Usage(10, 20)
                + Sse.Done,
        };
        return Sse.Response(payload);
    }

    private static string LastUserText(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("messages", out JsonElement messages)
                || messages.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            string text = string.Empty;
            foreach (JsonElement message in messages.EnumerateArray())
            {
                if (message.TryGetProperty("role", out JsonElement role)
                    && role.ValueKind == JsonValueKind.String
                    && string.Equals(role.GetString(), "user", StringComparison.Ordinal)
                    && message.TryGetProperty("content", out JsonElement content)
                    && content.ValueKind == JsonValueKind.String)
                {
                    text = content.GetString() ?? string.Empty;
                }
            }

            return text;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }
}

internal static class Sse
{
    public const string Done = "data: [DONE]\n\n";

    public static string Data(string json) => $"data: {json}\n\n";

    public static string Text(string text) => Data(JsonSerializer.Serialize(new
    {
        choices = new[] { new { delta = new { content = text }, finish_reason = (string?)null } },
    }));

    public static string Source(string title, string url, string? snippet = null) => Data(JsonSerializer.Serialize(new
    {
        choices = new[]
        {
            new
            {
                delta = new
                {
                    annotations = new[]
                    {
                        new
                        {
                            type = "url_citation",
                            url_citation = new { title, url, content = snippet },
                        },
                    },
                },
                finish_reason = (string?)null,
            },
        },
    }));

    public static string Finish(string reason) => Data(JsonSerializer.Serialize(new
    {
        choices = new[] { new { delta = new { }, finish_reason = reason } },
    }));

    public static string Usage(int inputTokens, int outputTokens) => Data(JsonSerializer.Serialize(new
    {
        choices = Array.Empty<object>(),
        usage = new
        {
            prompt_tokens = inputTokens,
            completion_tokens = outputTokens,
            total_tokens = inputTokens + outputTokens,
        },
    }));

    public static HttpResponseMessage Response(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        };
}

internal sealed record ChatRun(
    ChatAccepted? Accepted,
    ChatExecutionStarted? Started,
    ChatCompleted? Completed,
    ChatFailed? Failed,
    IReadOnlyList<string> Deltas,
    IReadOnlyList<ChatSourceReference> Sources);

internal static class ChatEvents
{
    public static async Task<ChatRun> RunAsync(
        IAsyncEnumerable<ChatStreamEvent> events,
        CancellationToken cancellationToken = default)
    {
        ChatAccepted? accepted = null;
        ChatExecutionStarted? started = null;
        ChatCompleted? completed = null;
        ChatFailed? failed = null;
        var deltas = new List<string>();
        var sources = new List<ChatSourceReference>();
        await foreach (ChatStreamEvent item in events.WithCancellation(cancellationToken))
        {
            switch (item)
            {
                case ChatAccepted value:
                    accepted = value;
                    break;
                case ChatExecutionStarted value:
                    started = value;
                    break;
                case ChatDelta value:
                    deltas.Add(value.Text);
                    break;
                case ChatSource value:
                    sources.Add(value.Source);
                    break;
                case ChatCompleted value:
                    completed = value;
                    break;
                case ChatFailed value:
                    failed = value;
                    break;
            }
        }

        return new ChatRun(accepted, started, completed, failed, deltas, sources);
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailedException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException($"{message} (expected {expected}, actual {actual})");
        }
    }

    public static void NotNull<T>(T? value, string message)
        where T : class
    {
        if (value is null)
        {
            throw new CheckFailedException(message);
        }
    }
}

internal sealed class CheckFailedException(string message) : Exception(message);

internal static class DbScan
{
    private static readonly string[] Tables =
    [
        "agent_instance",
        "agent_grant",
        "agent_budget_allocation",
        "agent_command_receipt",
        "agent_audit_event",
        "budget_partition",
        "budget_reservation",
        "budget_usage_receipt",
        "conversation",
        "chat_message",
        "chat_message_source",
        "chat_message_image",
        "chat_turn",
        "chat_completion_draft",
    ];

    public static async Task<long> CountEverywhereAsync(
        string connectionString,
        string needle,
        CancellationToken cancellationToken = default)
    {
        long total = 0;
        foreach (string table in Tables)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM sereinwhile.{table} AS t WHERE strpos(to_jsonb(t)::text, @needle) > 0",
                connection);
            command.Parameters.AddWithValue("needle", needle);
            object? value = await command.ExecuteScalarAsync(cancellationToken);
            total += Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        return total;
    }
}
