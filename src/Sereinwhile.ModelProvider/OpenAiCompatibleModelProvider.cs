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
            var sourceUrls = new HashSet<string>(StringComparer.Ordinal);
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

                List<ModelStreamEvent> parsed = ParseChunk(data, ref finishReason, ref usage);
                foreach (ModelStreamEvent item in parsed)
                {
                    if (item is ModelStreamFailed)
                    {
                        yield return item;
                        yield break;
                    }

                    if (item is ModelSourceReported source)
                    {
                        if (source.Source is not null
                            && ModelSourceReference.TryCreate(
                                source.Source.Title,
                                source.Source.Url,
                                source.Source.Snippet,
                                out ModelSourceReference? validated)
                            && validated is not null
                            && sourceUrls.Add(validated.Url))
                        {
                            yield return new ModelSourceReported(validated);
                        }

                        continue;
                    }

                    yield return item;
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
                if (message.Images is { Count: > 0 } images)
                {
                    if (images.Count > ModelImage.MaximumPerMessage)
                    {
                        throw new ArgumentException("Too many images.", nameof(request));
                    }

                    writer.WritePropertyName("content");
                    writer.WriteStartArray();
                    if (!string.IsNullOrEmpty(message.Content))
                    {
                        writer.WriteStartObject();
                        writer.WriteString("type", "text");
                        writer.WriteString("text", message.Content);
                        writer.WriteEndObject();
                    }

                    foreach (ModelImage image in images)
                    {
                        if (image is null
                            || !ModelImage.TryCreate(image.MediaType, image.Base64Data, out ModelImage? validated)
                            || validated is null)
                        {
                            throw new ArgumentException("An image is invalid.", nameof(request));
                        }

                        writer.WriteStartObject();
                        writer.WriteString("type", "image_url");
                        writer.WritePropertyName("image_url");
                        writer.WriteStartObject();
                        writer.WriteString("url", $"data:{validated.MediaType};base64,{validated.Base64Data}");
                        writer.WriteEndObject();
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }
                else
                {
                    writer.WriteString("content", message.Content ?? string.Empty);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("stream", true);
            writer.WritePropertyName("stream_options");
            writer.WriteStartObject();
            writer.WriteBoolean("include_usage", true);
            writer.WriteEndObject();
            writer.WriteNumber("max_tokens", request.MaxOutputTokens);
            if (request.ReasoningEffort is not null)
            {
                if (!ModelReasoningEffort.IsSupported(request.ReasoningEffort))
                {
                    throw new ArgumentException("The reasoning effort is invalid.", nameof(request));
                }

                writer.WriteString("reasoning_effort", request.ReasoningEffort);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static List<ModelStreamEvent> ParseChunk(
        string data,
        ref string? finishReason,
        ref ModelUsage? usage)
    {
        var events = new List<ModelStreamEvent>(capacity: 3);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            events.Add(Failure(ModelProviderErrorCode.MalformedResponse, "The provider response is malformed."));
            return events;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                events.Add(Failure(ModelProviderErrorCode.MalformedResponse, "The provider response is malformed."));
                return events;
            }

            if (root.TryGetProperty("error", out _))
            {
                events.Add(Failure(ModelProviderErrorCode.UpstreamUnavailable, "The provider reported an error."));
                return events;
            }

            if (root.TryGetProperty("usage", out JsonElement usageElement)
                && usageElement.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseUsage(usageElement, out ModelUsage? parsed) || parsed is null)
                {
                    events.Add(Failure(ModelProviderErrorCode.MalformedUsage, "The provider usage is invalid."));
                    return events;
                }

                if (usage is not null
                    && (usage.InputTokens != parsed.InputTokens
                        || usage.OutputTokens != parsed.OutputTokens))
                {
                    events.Add(Failure(
                        ModelProviderErrorCode.MalformedUsage,
                        "The provider usage changed within one stream."));
                    return events;
                }

                usage = parsed;
                events.Add(new ModelUsageReported(parsed));
                return events;
            }

            if (root.TryGetProperty("sources", out JsonElement rootSources))
            {
                AddSources(rootSources, events);
            }

            if (!root.TryGetProperty("choices", out JsonElement choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return events;
            }

            JsonElement choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out JsonElement finish)
                && finish.ValueKind == JsonValueKind.String)
            {
                finishReason = finish.GetString();
            }

            if (!choice.TryGetProperty("delta", out JsonElement delta)
                || delta.ValueKind != JsonValueKind.Object)
            {
                return events;
            }

            if (delta.TryGetProperty("sources", out JsonElement deltaSources))
            {
                AddSources(deltaSources, events);
            }

            if (delta.TryGetProperty("annotations", out JsonElement annotations))
            {
                AddSources(annotations, events);
            }

            if (delta.TryGetProperty("content", out JsonElement content)
                && content.ValueKind == JsonValueKind.String)
            {
                string? text = content.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    events.Add(new ModelTextDelta(text));
                }
            }

            return events;
        }
    }

    /// <summary>
    /// Reads optional source references from a provider payload. A malformed entry
    /// is ignored because citations are optional metadata; a valid entry is emitted
    /// only when its URL and title pass the typed source validation. Nothing is
    /// invented when the provider supplies no source.
    /// </summary>
    private static void AddSources(JsonElement element, List<ModelStreamEvent> events)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (item.TryGetProperty("url_citation", out JsonElement citation)
                && citation.ValueKind == JsonValueKind.Object)
            {
                AddSource(
                    ReadString(citation, "title") ?? ReadString(citation, "url"),
                    ReadString(citation, "url"),
                    ReadString(citation, "content") ?? ReadString(citation, "snippet"),
                    events);
                continue;
            }

            if (item.TryGetProperty("url", out _))
            {
                AddSource(
                    ReadString(item, "title") ?? ReadString(item, "name") ?? ReadString(item, "url"),
                    ReadString(item, "url"),
                    ReadString(item, "snippet") ?? ReadString(item, "content"),
                    events);
            }
        }
    }

    private static void AddSource(
        string? title,
        string? url,
        string? snippet,
        List<ModelStreamEvent> events)
    {
        if (ModelSourceReference.TryCreate(title, url, snippet, out ModelSourceReference? source)
            && source is not null)
        {
            events.Add(new ModelSourceReported(source));
        }
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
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
