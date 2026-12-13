using System.Net;
using System.Text;
using System.Text.Json;
using Sereinwhile.ModelProvider;

namespace SW0031.ModelProviderChecks;

internal sealed class ScriptedHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

    public ScriptedHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public List<string> Bodies { get; } = [];

    public List<string?> AuthorizationHeaders { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
        Bodies.Add(request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return await _handler(request, cancellationToken).ConfigureAwait(false);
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

    public static string Reasoning(string text) => Data(JsonSerializer.Serialize(new
    {
        choices = new[] { new { delta = new { reasoning_content = text }, finish_reason = (string?)null } },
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

    public static string InvalidUsage() => Data(
        """{"choices":[],"usage":{"prompt_tokens":-1,"completion_tokens":5,"total_tokens":4}}""");

    public static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        };
}

internal static class HttpAdapterChecks
{
    public static async Task RunAsync()
    {
        Environment.SetEnvironmentVariable(Fixtures.SecretKeyName, Fixtures.CredentialSentinel);
        Check.True(
            new EnvironmentProviderSecretResolver().TryResolve(Fixtures.SecretKeyName, out ProviderCredential? credential),
            "The host secret resolver resolves the configured key name.");
        ModelProviderRoute route = Fixtures.Route;
        ModelChatRequest chat = Fixtures.Chat();
        Check.Equal("[redacted]", credential!.ToString(), "The credential wrapper redacts its value.");
        Check.True(!new ModelPrice(0, 0).IsValid, "A zero price is not a valid execution price.");
        Check.True(!new ModelPrice(-1, 1).IsValid, "A negative price is not valid.");

        await StreamingAsync(route, credential, chat).ConfigureAwait(false);
        await ReasoningContentAsync(route, credential, chat).ConfigureAwait(false);
        await ProviderErrorAsync(route, credential!, chat).ConfigureAwait(false);
        await AuthErrorAsync(route, credential!, chat).ConfigureAwait(false);
        await MalformedUsageAsync(route, credential!, chat).ConfigureAwait(false);
        await CancellationAsync(route, credential!, chat).ConfigureAwait(false);

        Console.WriteLine("PASS  synthetic HTTP adapter - streaming, reasoning-only content, provider errors, malformed usage, cancellation");
    }

    private static async Task StreamingAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(Sse.Response(
            HttpStatusCode.OK,
            Sse.Text("Hel") + Sse.Text("lo") + Sse.Finish("stop") + Sse.Usage(100, 50) + Sse.Done)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new OpenAiCompatibleModelProvider(client);

        var deltas = new List<string>();
        ModelUsage? usage = null;
        string? finish = null;
        await foreach (ModelStreamEvent item in provider.StreamAsync(route, credential, chat, CancellationToken.None))
        {
            switch (item)
            {
                case ModelTextDelta delta:
                    deltas.Add(delta.Text);
                    break;
                case ModelUsageReported reported:
                    usage = reported.Usage;
                    break;
                case ModelStreamCompleted completed:
                    finish = completed.FinishReason;
                    break;
                case ModelStreamFailed failed:
                    throw new CheckFailedException($"Unexpected provider failure {failed.Failure.Code}.");
            }
        }

        Check.Equal("Hello", string.Concat(deltas), "The adapter yields streamed text deltas.");
        Check.Equal(100, usage?.InputTokens ?? -1, "The adapter reports validated input tokens.");
        Check.Equal(50, usage?.OutputTokens ?? -1, "The adapter reports validated output tokens.");
        Check.Equal("stop", finish, "The adapter reports the finish reason.");
        Check.True(
            handler.AuthorizationHeaders.Count == 1
            && string.Equals(
                handler.AuthorizationHeaders[0],
                $"Bearer {Fixtures.CredentialSentinel}",
                StringComparison.Ordinal),
            "The credential is sent only in the Authorization header.");
        Check.True(
            handler.Bodies.Count == 1
            && handler.Bodies[0].Contains("\"stream\":true", StringComparison.Ordinal)
            && handler.Bodies[0].Contains("\"include_usage\":true", StringComparison.Ordinal)
            && !handler.Bodies[0].Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal),
            "The request body is streamed JSON and contains no credential.");
    }

    private static async Task ReasoningContentAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        // Reasoning models can stream only `reasoning_content` before the visible
        // answer, and a low output cap can leave no visible content at all. The
        // adapter must not surface reasoning as answer text, but it must still
        // report the validated usage and completion so the caller can fail closed.
        using var reasoningOnly = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(Sse.Response(
            HttpStatusCode.OK,
            Sse.Reasoning("private thought") + Sse.Finish("length")
                + Sse.Usage(40, 30) + Sse.Done)));
        using var reasoningClient = new HttpClient(reasoningOnly) { Timeout = Timeout.InfiniteTimeSpan };
        var reasoningProvider = new OpenAiCompatibleModelProvider(reasoningClient);
        var reasoningDeltas = new List<string>();
        ModelUsage? reasoningUsage = null;
        string? reasoningFinish = null;
        await foreach (ModelStreamEvent item in reasoningProvider.StreamAsync(
            route,
            credential,
            chat,
            CancellationToken.None))
        {
            switch (item)
            {
                case ModelTextDelta delta:
                    reasoningDeltas.Add(delta.Text);
                    break;
                case ModelUsageReported reported:
                    reasoningUsage = reported.Usage;
                    break;
                case ModelStreamCompleted completed:
                    reasoningFinish = completed.FinishReason;
                    break;
                case ModelStreamFailed failed:
                    throw new CheckFailedException($"Unexpected provider failure {failed.Failure.Code}.");
            }
        }

        Check.True(
            reasoningDeltas.Count == 0,
            "A reasoning-only stream is not surfaced as visible answer text.");
        Check.Equal(40, reasoningUsage?.InputTokens ?? -1, "Reasoning usage keeps the input token count.");
        Check.Equal(30, reasoningUsage?.OutputTokens ?? -1, "Reasoning usage keeps the output token count.");
        Check.Equal("length", reasoningFinish, "A reasoning-only completion reports its finish reason.");

        // Reasoning deltas interleaved with visible content must not leak into
        // the answer; only the content field is user-visible.
        using var mixed = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(Sse.Response(
            HttpStatusCode.OK,
            Sse.Reasoning("private thought") + Sse.Text("OK")
                + Sse.Finish("stop") + Sse.Usage(40, 10) + Sse.Done)));
        using var mixedClient = new HttpClient(mixed) { Timeout = Timeout.InfiniteTimeSpan };
        var mixedProvider = new OpenAiCompatibleModelProvider(mixedClient);
        var mixedDeltas = new List<string>();
        await foreach (ModelStreamEvent item in mixedProvider.StreamAsync(
            route,
            credential,
            chat,
            CancellationToken.None))
        {
            if (item is ModelTextDelta delta)
            {
                mixedDeltas.Add(delta.Text);
            }
        }

        Check.Equal("OK", string.Concat(mixedDeltas), "Only visible content is emitted when reasoning is interleaved.");
    }

    private static async Task ProviderErrorAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new OpenAiCompatibleModelProvider(client);
        ModelProviderFailure? failure = null;
        await foreach (ModelStreamEvent item in provider.StreamAsync(route, credential, chat, CancellationToken.None))
        {
            if (item is ModelStreamFailed failed)
            {
                failure = failed.Failure;
            }
        }

        Check.Equal(ModelProviderErrorCode.UpstreamUnavailable, failure?.Code, "A 500 is a typed upstream failure.");
        Check.True(
            failure is not null
            && !failure.Message.Contains(Fixtures.CredentialSentinel, StringComparison.Ordinal),
            "A provider failure message never contains the credential.");
    }

    private static async Task AuthErrorAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new OpenAiCompatibleModelProvider(client);
        ModelProviderFailure? failure = null;
        await foreach (ModelStreamEvent item in provider.StreamAsync(route, credential, chat, CancellationToken.None))
        {
            if (item is ModelStreamFailed failed)
            {
                failure = failed.Failure;
            }
        }

        Check.Equal(
            ModelProviderErrorCode.AuthenticationFailed,
            failure?.Code,
            "A 401 is a typed authentication failure.");
    }

    private static async Task MalformedUsageAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        using var handler = new ScriptedHttpMessageHandler((_, _) => Task.FromResult(
            Sse.Response(HttpStatusCode.OK, Sse.Text("partial") + Sse.InvalidUsage() + Sse.Done)));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new OpenAiCompatibleModelProvider(client);
        ModelProviderFailure? failure = null;
        await foreach (ModelStreamEvent item in provider.StreamAsync(route, credential, chat, CancellationToken.None))
        {
            if (item is ModelStreamFailed failed)
            {
                failure = failed.Failure;
            }
        }

        Check.Equal(
            ModelProviderErrorCode.MalformedUsage,
            failure?.Code,
            "A negative or inconsistent usage payload is a typed malformed-usage failure.");
    }

    private static async Task CancellationAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest chat)
    {
        using var handler = new ScriptedHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new OpenAiCompatibleModelProvider(client);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        bool cancelled = false;
        try
        {
            await foreach (ModelStreamEvent _ in provider.StreamAsync(route, credential, chat, cancellation.Token))
            {
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Check.True(cancelled, "The adapter honors caller cancellation.");
    }
}
