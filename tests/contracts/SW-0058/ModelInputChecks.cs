using System.Net;
using System.Text;
using System.Text.Json;
using Sereinwhile.Chat;
using Sereinwhile.ModelProvider;

namespace Sereinwhile.Contracts.SW0058;

internal sealed class ProviderHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

    public ProviderHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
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

internal sealed record ProviderCapture(
    List<string> Deltas,
    ModelUsage? Usage,
    string? FinishReason,
    ModelProviderFailure? Failure);

internal static class ModelInputChecks
{
    private const string SecretKeyName = "SEREINWHILE_SW0058_UNIT_KEY";
    private const string SecretSentinel = "sw0058-unit-secret-sentinel";
    private const string ImageBase64 = "iVBORw0KGgo=";

    private static readonly ModelProviderRoute Route = new(
        "synthetic",
        "fixture-model",
        new Uri("http://127.0.0.1:1/v1/chat/completions"),
        SecretKeyName,
        new ModelPrice(1_000_000, 1_000_000));

    private static readonly string SseBody =
        "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":null}]}\n\n"
        + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n"
        + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5,\"total_tokens\":15}}\n\n"
        + "data: [DONE]\n\n";

    public static async Task RunAsync()
    {
        ImageValidationChecks();
        ChatImageValidationChecks();
        ReservationChecks();
        ReasoningValuesChecks();
        await ProviderSerializationAsync().ConfigureAwait(false);
    }

    private static void ImageValidationChecks()
    {
        Check.Equal(4, ModelImage.MaximumPerMessage, "bounded image count per message");
        Check.True(
            ModelImage.TryCreate(" IMAGE/PNG ", $" {ImageBase64} ", out ModelImage? png) && png is not null,
            "valid PNG image accepted and normalized");
        Check.Equal("image/png", png!.MediaType, "media type normalized");
        Check.Equal(ImageBase64, png.Base64Data, "base64 data trimmed");

        foreach (string mediaType in new[] { "image/jpeg", "image/webp", "image/gif" })
        {
            Check.True(
                ModelImage.TryCreate(mediaType, ImageBase64, out ModelImage? valid) && valid is not null,
                $"{mediaType} accepted");
        }

        foreach ((string? mediaType, string? data) in new (string?, string?)[]
        {
            ("image/svg+xml", ImageBase64),
            ("image/bmp", ImageBase64),
            ("", ImageBase64),
            (null, ImageBase64),
            ("image/png", null),
            ("image/png", ""),
            ("image/png", "abc"),
            ("image/png", "===="),
            ("image/png", "ab cd"),
            ("image/png", $"data:image/png;base64,{ImageBase64}"),
            ("image/png", new string('A', ModelImage.MaximumBase64Length + 4)),
        })
        {
            Check.False(ModelImage.TryCreate(mediaType, data, out _), $"invalid image rejected ({mediaType ?? "null"})");
        }
    }

    private static void ChatImageValidationChecks()
    {
        Check.Equal(4, ChatImage.MaximumPerMessage, "persisted image count bound matches ModelImage");
        Check.Equal(1_500_000, ChatImage.MaximumBytes, "persisted decoded image byte bound");
        Check.Equal(4, ChatImage.AllowedMediaTypes.Count, "persisted image media types bounded");
        Guid imageId = Guid.NewGuid();
        Check.True(
            ChatImage.TryCreateImage(imageId, "IMAGE/PNG", ImageBase64, out ChatImagePayload? payload, out ChatMessageImageReference? reference)
                && payload is not null
                && reference is not null,
            "valid chat image decodes");
        Check.Equal(imageId, payload!.ImageId, "payload image id");
        Check.Equal("image/png", reference!.MediaType, "reference media type normalized");
        Check.Equal(8, reference.ByteLength, "reference byte length");
        Check.Equal(payload.Data.Length, reference.ByteLength, "payload length matches reference");
        Check.True(ChatImage.PayloadMatchesReference(reference, payload), "payload matches reference");
        Check.True(ChatImage.ImagesMatch([reference], [reference with { ImageId = Guid.NewGuid() }]),
            "image payload identity ignores per-message image ids");
        Check.False(ChatImage.ImagesMatch([reference], []), "image count mismatch");
        Check.False(
            ChatImage.ImagesMatch(
                [reference],
                [reference with { Sha256 = new string('0', 64) }]),
            "image hash mismatch");
        Check.False(
            ChatImage.TryCreateImage(Guid.Empty, "image/png", ImageBase64, out _, out _),
            "empty image id rejected");
        Check.False(
            ChatImage.TryCreateImage(Guid.NewGuid(), "image/png", "A===", out _, out _),
            "malformed base64 padding rejected");
        Check.False(
            ChatImage.TryCreateImage(Guid.NewGuid(), "image/svg+xml", ImageBase64, out _, out _),
            "unsupported persisted media type rejected");
        Check.False(
            ChatImage.TryCreateImage(Guid.NewGuid(), "image/png", new string('A', ModelImage.MaximumBase64Length + 4), out _, out _),
            "oversized base64 rejected");
        Check.False(
            ChatImage.PayloadMatchesReference(reference, payload with { Data = [1, 2, 3] }),
            "tampered payload rejected");
    }

    private static void ReservationChecks()
    {
        var price = new ModelPrice(1_000_000, 1_000_000);
        var textOnly = new ModelChatRequest([new ModelMessage("user", "hi")], 10);
        Check.True(ModelCostCalculator.TryEstimateReservation(price, textOnly, out long baseUnits), "text reservation computes");
        Check.Equal(24L, baseUnits, "conservative text reservation units");

        ModelImage image = ValidImage();
        var oneImage = new ModelChatRequest(
            [new ModelMessage("user", "hi", [image])],
            10,
            "high");
        Check.True(
            ModelCostCalculator.TryEstimateReservation(price, oneImage, out long oneImageUnits),
            "image + reasoning reservation computes");
        Check.Equal(16408L, oneImageUnits, "image reservation adds bounded per-image tokens");

        var fourImages = new ModelChatRequest(
            [new ModelMessage("user", "hi", [image, image, image, image])],
            10);
        Check.True(
            ModelCostCalculator.TryEstimateReservation(price, fourImages, out long fourImageUnits),
            "four images accepted by reservation");
        Check.Equal(65560L, fourImageUnits, "four image reservation units");

        var fiveImages = new ModelChatRequest(
            [new ModelMessage("user", "hi", [image, image, image, image, image])],
            10);
        Check.False(
            ModelCostCalculator.TryEstimateReservation(price, fiveImages, out _),
            "five images rejected by reservation");

        var invalidImage = new ModelImage("image/svg+xml", ImageBase64);
        Check.False(
            ModelCostCalculator.TryEstimateReservation(
                price,
                new ModelChatRequest([new ModelMessage("user", "hi", [invalidImage])], 10),
                out _),
            "invalid image rejected by reservation");

        Check.False(
            ModelCostCalculator.TryEstimateReservation(
                price,
                new ModelChatRequest([new ModelMessage("user", "hi")], 10, "extreme"),
                out _),
            "unsupported reasoning effort rejected by reservation");

        Check.False(
            ModelCostCalculator.TryEstimateReservation(
                price,
                new ModelChatRequest([new ModelMessage("user", "hi")], 0),
                out _),
            "non-positive output limit rejected");
    }

    private static void ReasoningValuesChecks()
    {
        foreach (string value in new[] { "none", "minimal", "low", "medium", "high", "max" })
        {
            Check.True(ModelReasoningEffort.IsSupported(value), $"{value} effort supported");
        }

        Check.False(ModelReasoningEffort.IsSupported("Medium"), "mixed-case effort is not accepted directly");
        Check.False(ModelReasoningEffort.IsSupported("extreme"), "unknown effort rejected");
        Check.False(ModelReasoningEffort.IsSupported(null), "null effort rejected");
    }

    private static async Task ProviderSerializationAsync()
    {
        using var env = new EnvScope();
        env.SetBase();
        env.Set(SecretKeyName, SecretSentinel);
        var resolver = new EnvironmentProviderSecretResolver();
        Check.True(resolver.TryResolve(SecretKeyName, out ProviderCredential? credential) && credential is not null,
            "unit secret resolves");
        Check.Equal("[redacted]", credential!.ToString(), "credential string redacts secret");

        // Multimodal content plus reasoning effort serialization.
        using (var handler = new ProviderHandler((_, _) =>
            Task.FromResult(SseResponse(HttpStatusCode.OK, SseBody))))
        using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
        {
            var provider = new OpenAiCompatibleModelProvider(client);
            ModelImage image = ValidImage();
            var request = new ModelChatRequest(
                [new ModelMessage("user", "hi", [image])],
                64,
                "high");
            ProviderCapture capture = await StreamAsync(provider, credential, request).ConfigureAwait(false);
            Check.True(capture.Failure is null, "multimodal provider stream succeeds");
            Check.Equal("ok", string.Concat(capture.Deltas), "multimodal stream text");
            Check.Equal(10, capture.Usage?.InputTokens ?? -1, "multimodal stream input usage");
            Check.Equal(5, capture.Usage?.OutputTokens ?? -1, "multimodal stream output usage");
            Check.Equal("stop", capture.FinishReason ?? string.Empty, "multimodal stream finish");

            Check.Equal(1, handler.Bodies.Count, "one provider request");
            Check.Equal($"Bearer {SecretSentinel}", handler.AuthorizationHeaders[0] ?? string.Empty,
                "credential only in authorization header");
            string body = handler.Bodies[0];
            Check.NotContains(SecretSentinel, body, "request body contains no credential");
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            Check.Equal("fixture-model", root.GetProperty("model").GetString() ?? string.Empty, "model id serialized");
            Check.Equal("high", root.GetProperty("reasoning_effort").GetString() ?? string.Empty,
                "reasoning_effort serialized");
            JsonElement message = root.GetProperty("messages")[0];
            Check.Equal("user", message.GetProperty("role").GetString() ?? string.Empty, "message role serialized");
            JsonElement content = message.GetProperty("content");
            Check.Equal(JsonValueKind.Array, content.ValueKind, "image message uses content array");
            Check.Equal(2, content.GetArrayLength(), "text and image parts present");
            Check.Equal("text", content[0].GetProperty("type").GetString() ?? string.Empty, "text part type");
            Check.Equal("hi", content[0].GetProperty("text").GetString() ?? string.Empty, "text part value");
            Check.Equal("image_url", content[1].GetProperty("type").GetString() ?? string.Empty, "image part type");
            Check.Equal(
                $"data:image/png;base64,{ImageBase64}",
                content[1].GetProperty("image_url").GetProperty("url").GetString() ?? string.Empty,
                "image data URL serialized");
        }

        // Image-only message with no reasoning effort omits reasoning_effort and text part.
        using (var handler = new ProviderHandler((_, _) =>
            Task.FromResult(SseResponse(HttpStatusCode.OK, SseBody))))
        using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
        {
            var provider = new OpenAiCompatibleModelProvider(client);
            var request = new ModelChatRequest(
                [new ModelMessage("user", string.Empty, [ValidImage()])],
                64);
            ProviderCapture capture = await StreamAsync(provider, credential, request).ConfigureAwait(false);
            Check.True(capture.Failure is null, "image-only request succeeds");
            using JsonDocument document = JsonDocument.Parse(handler.Bodies[0]);
            JsonElement root = document.RootElement;
            Check.False(root.TryGetProperty("reasoning_effort", out _), "absent effort is not serialized");
            JsonElement content = root.GetProperty("messages")[0].GetProperty("content");
            Check.Equal(1, content.GetArrayLength(), "empty text omitted from image-only content array");
            Check.Equal("image_url", content[0].GetProperty("type").GetString() ?? string.Empty, "image-only part type");
            Check.True(
                root.TryGetProperty("max_tokens", out JsonElement maxTokens)
                    && maxTokens.GetInt32() == 64,
                "max_tokens serialized as requested");
        }

        // Plain text content remains a string.
        using (var handler = new ProviderHandler((_, _) =>
            Task.FromResult(SseResponse(HttpStatusCode.OK, SseBody))))
        using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
        {
            var provider = new OpenAiCompatibleModelProvider(client);
            ProviderCapture capture = await StreamAsync(
                provider,
                credential,
                new ModelChatRequest([new ModelMessage("user", "plain")], 32)).ConfigureAwait(false);
            Check.True(capture.Failure is null, "plain request succeeds");
            using JsonDocument document = JsonDocument.Parse(handler.Bodies[0]);
            JsonElement root = document.RootElement;
            Check.Equal(JsonValueKind.String, root.GetProperty("messages")[0].GetProperty("content").ValueKind,
                "plain content stays a string");
            Check.Equal(32, root.GetProperty("max_tokens").GetInt32(), "max_tokens value");
            Check.False(root.TryGetProperty("reasoning_effort", out _), "plain request has no reasoning effort");
        }

        // Invalid image / effort fail before any HTTP request.
        using (var handler = new ProviderHandler((_, _) =>
            Task.FromResult(SseResponse(HttpStatusCode.OK, SseBody))))
        using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
        {
            var provider = new OpenAiCompatibleModelProvider(client);
            var invalidImageRequest = new ModelChatRequest(
                [new ModelMessage("user", "x", [new ModelImage("image/svg+xml", ImageBase64)])],
                32);
            ProviderCapture imageFailure = await StreamAsync(provider, credential, invalidImageRequest)
                .ConfigureAwait(false);
            Check.Equal(
                ModelProviderErrorCode.InvalidConfiguration,
                imageFailure.Failure?.Code ?? ModelProviderErrorCode.None,
                "invalid image yields typed invalid configuration");
            var invalidEffortRequest = new ModelChatRequest(
                [new ModelMessage("user", "x")],
                32,
                "extreme");
            ProviderCapture effortFailure = await StreamAsync(provider, credential, invalidEffortRequest)
                .ConfigureAwait(false);
            Check.Equal(
                ModelProviderErrorCode.InvalidConfiguration,
                effortFailure.Failure?.Code ?? ModelProviderErrorCode.None,
                "invalid reasoning effort yields typed invalid configuration");
            Check.Equal(0, handler.Bodies.Count, "invalid requests never reach HTTP");
        }
    }

    private static async Task<ProviderCapture> StreamAsync(
        IModelProvider provider,
        ProviderCredential credential,
        ModelChatRequest request)
    {
        var deltas = new List<string>();
        ModelUsage? usage = null;
        string? finish = null;
        ModelProviderFailure? failure = null;
        await foreach (ModelStreamEvent item in provider
                           .StreamAsync(Route, credential, request, CancellationToken.None)
                           .ConfigureAwait(false))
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
                    failure = failed.Failure;
                    break;
                default:
                    throw new CheckFailedException($"unexpected provider event {item.GetType().Name}");
            }
        }

        return new ProviderCapture(deltas, usage, finish, failure);
    }

    private static ModelImage ValidImage() =>
        new("image/png", ImageBase64);

    private static HttpResponseMessage SseResponse(HttpStatusCode status, string body) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        };
}
