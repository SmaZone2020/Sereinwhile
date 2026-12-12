using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Sereinwhile.ModelProvider;

/// <summary>
/// Minimal OpenAI-compatible streaming adapter built on the BCL HttpClient. It
/// reads server-sent events, extracts text deltas and the final usage object, and
/// turns every failure into a typed event. It never logs the request, response,
/// prompt or credential, and it does not read the error body of a failed request.
/// </summary>
public sealed class OpenAiCompatibleModelProvider : IModelProvider
{
    private readonly HttpClient _client;

    public OpenAiCompatibleModelProvider(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (route is null || !route.IsValid || credential is null || request is null || request.MaxOutputTokens <= 0)
        {
            yield return Failure(ModelProviderErrorCode.InvalidConfiguration, "The provider request is invalid.");
            yield break;
        }

        string? body = null;
        bool bodyInvalid = false;
        try
        {
            body = BuildBody(route, request);
        }
        catch (ArgumentException)
        {
            bodyInvalid = true;
        }

        if (bodyInvalid || body is null)
        {
            yield return Failure(ModelProviderErrorCode.InvalidConfiguration, "The provider request is invalid.");
            yield break;
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, route.Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Reveal());
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage? response = null;
        ModelProviderFailure? sendFailure = null;
        try
        {
            response = await _client
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            sendFailure = new ModelProviderFailure(
                ModelProviderErrorCode.ConnectionAmbiguous,
                "The provider connection outcome is unknown.");
        }
        catch (IOException)
        {
            sendFailure = new ModelProviderFailure(
                ModelProviderErrorCode.ConnectionAmbiguous,
                "The provider connection outcome is unknown.");
        }

        if (sendFailure is not null || response is null)
        {
            yield return new ModelStreamFailed(sendFailure ?? new ModelProviderFailure(
                ModelProviderErrorCode.ConnectionAmbiguous,
                "The provider connection outcome is unknown."));
            yield break;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                ModelProviderErrorCode code = MapStatus(response.StatusCode);
                yield return new ModelStreamFailed(
                    new ModelProviderFailure(code, DescribeStatus(code), (int)response.StatusCode));
                yield break;
            }

            Stream? stream = null;
            ModelProviderFailure? openFailure = null;
            try
            {
                stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                openFailure = new ModelProviderFailure(
                    ModelProviderErrorCode.StreamInterrupted,
                    "The provider stream ended unexpectedly.");
            }

            if (openFailure is not null || stream is null)
            {
                yield return new ModelStreamFailed(openFailure ?? new ModelProviderFailure(
                    ModelProviderErrorCode.StreamInterrupted,
                    "The provider stream ended unexpectedly."));
                yield break;
            }

            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096,
                leaveOpen: false);
            string? finishReason = null;
            ModelUsage? usage = null;
            bool completed = false;
            while (!completed)
            {
                string? line = null;
                bool readFailed = false;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (IOException)
                {
                    readFailed = true;
                }

                if (readFailed)
                {
                    yield return Failure(
                        ModelProviderErrorCode.StreamInterrupted,
                        "The provider stream ended unexpectedly.");
                    yield break;
                }

                if (line is null)
                {
                    break;
                }

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                string data = line.AsSpan(5).Trim().ToString();
                if (data.Length == 0)
                {
                    continue;
                }

                if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
                {
                    completed = true;
                    break;
                }

                ModelStreamEvent? parsed = ParseChunk(data, ref finishReason, ref usage);
                if (parsed is ModelStreamFailed)
                {
                    yield return parsed;
                    yield break;
                }

                if (parsed is not null)
                {
                    yield return parsed;
                }
            }

            yield return new ModelStreamCompleted(finishReason);
        }
    }

    private static string BuildBody(ModelProviderRoute route, ModelChatRequest request)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("model", route.ModelId);
            writer.WritePropertyName("messages");
            writer.WriteStartArray();
            foreach (ModelMessage message in request.Messages)
            {
                if (message is null || string.IsNullOrWhiteSpace(message.Role))
                {
                    throw new ArgumentException("A message role is required.", nameof(request));
                }

                writer.WriteStartObject();
                writer.WriteString("role", message.Role);
                writer.WriteString("content", message.Content ?? string.Empty);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("stream", true);
            writer.WritePropertyName("stream_options");
            writer.WriteStartObject();
            writer.WriteBoolean("include_usage", true);
            writer.WriteEndObject();
            writer.WriteNumber("max_tokens", request.MaxOutputTokens);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static ModelStreamEvent? ParseChunk(
        string data,
        ref string? finishReason,
        ref ModelUsage? usage)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return Failure(ModelProviderErrorCode.MalformedResponse, "The provider response is malformed.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failure(ModelProviderErrorCode.MalformedResponse, "The provider response is malformed.");
            }

            if (root.TryGetProperty("error", out _))
            {
                return Failure(ModelProviderErrorCode.UpstreamUnavailable, "The provider reported an error.");
            }

            if (root.TryGetProperty("usage", out JsonElement usageElement)
                && usageElement.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseUsage(usageElement, out ModelUsage? parsed) || parsed is null)
                {
                    return Failure(ModelProviderErrorCode.MalformedUsage, "The provider usage is invalid.");
                }

                if (usage is not null
                    && (usage.InputTokens != parsed.InputTokens
                        || usage.OutputTokens != parsed.OutputTokens))
                {
                    return Failure(ModelProviderErrorCode.MalformedUsage, "The provider usage changed within one stream.");
                }

                usage = parsed;
                return new ModelUsageReported(parsed);
            }

            if (!root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return null;
            }

            JsonElement choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out JsonElement finish)
                && finish.ValueKind == JsonValueKind.String)
            {
                finishReason = finish.GetString();
            }

            if (choice.TryGetProperty("delta", out JsonElement delta)
                && delta.ValueKind == JsonValueKind.Object
                && delta.TryGetProperty("content", out JsonElement content)
                && content.ValueKind == JsonValueKind.String)
            {
                string? text = content.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    return new ModelTextDelta(text);
                }
            }

            return null;
        }
    }

    private static bool TryParseUsage(JsonElement element, out ModelUsage? usage)
    {
        usage = null;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("prompt_tokens", out JsonElement prompt)
            || !prompt.TryGetInt32(out int inputTokens)
            || inputTokens < 0
            || !element.TryGetProperty("completion_tokens", out JsonElement completion)
            || !completion.TryGetInt32(out int outputTokens)
            || outputTokens < 0
            || !element.TryGetProperty("total_tokens", out JsonElement total)
            || !total.TryGetInt64(out long totalTokens)
            || totalTokens != (long)inputTokens + outputTokens)
        {
            return false;
        }

        usage = new ModelUsage(inputTokens, outputTokens);
        return true;
    }

    private static ModelProviderErrorCode MapStatus(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized => ModelProviderErrorCode.AuthenticationFailed,
        HttpStatusCode.Forbidden => ModelProviderErrorCode.PermissionDenied,
        HttpStatusCode.TooManyRequests => ModelProviderErrorCode.RateLimited,
        _ when (int)statusCode >= 500 => ModelProviderErrorCode.UpstreamUnavailable,
        _ => ModelProviderErrorCode.RequestRejected,
    };

    private static string DescribeStatus(ModelProviderErrorCode code) => code switch
    {
        ModelProviderErrorCode.AuthenticationFailed => "The provider rejected the credential.",
        ModelProviderErrorCode.PermissionDenied => "The provider denied the request.",
        ModelProviderErrorCode.RateLimited => "The provider rate-limited the request.",
        ModelProviderErrorCode.UpstreamUnavailable => "The provider is unavailable.",
        _ => "The provider rejected the request.",
    };

    private static ModelStreamFailed Failure(ModelProviderErrorCode code, string message) =>
        new(new ModelProviderFailure(code, message));
}
