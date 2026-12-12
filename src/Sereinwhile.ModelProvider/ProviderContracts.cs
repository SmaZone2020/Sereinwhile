using Sereinwhile.ControlPlane;

namespace Sereinwhile.ModelProvider;

/// <summary>
/// Typed provider failures. <see cref="None"/> is the only success value. A
/// failure never carries the credential, the prompt body or the raw provider
/// response.
/// </summary>
public enum ModelProviderErrorCode
{
    None = 0,
    InvalidConfiguration,
    AuthenticationFailed,
    PermissionDenied,
    RateLimited,
    RequestRejected,
    UpstreamUnavailable,
    ConnectionAmbiguous,
    StreamInterrupted,
    MalformedResponse,
    MalformedUsage,
    Unexpected,
}

/// <summary>
/// One chat message. It is data, never a credential or a system instruction.
/// </summary>
public sealed record ModelMessage(string Role, string Content);

/// <summary>
/// Provider-neutral chat request. The provider adapter selects the endpoint and
/// credential from trusted host configuration, never from this payload.
/// </summary>
public sealed record ModelChatRequest(IReadOnlyList<ModelMessage> Messages, int MaxOutputTokens);

/// <summary>
/// One typed source reference reported by the provider. It is optional metadata,
/// never a fabricated citation. Only absolute HTTP(S) URLs without embedded
/// credentials are accepted.
/// </summary>
public sealed record ModelSourceReference(string Title, string Url, string? Snippet = null)
{
    public const int MaximumTitleLength = 300;
    public const int MaximumUrlLength = 2048;
    public const int MaximumSnippetLength = 500;

    public static bool TryCreate(
        string? title,
        string? url,
        string? snippet,
        out ModelSourceReference? source)
    {
        source = null;
        string normalizedTitle = (title ?? string.Empty).Trim();
        string normalizedUrl = (url ?? string.Empty).Trim();
        string? normalizedSnippet = string.IsNullOrWhiteSpace(snippet) ? null : snippet.Trim();
        if (normalizedTitle.Length == 0
            || normalizedTitle.Length > MaximumTitleLength
            || normalizedUrl.Length == 0
            || normalizedUrl.Length > MaximumUrlLength
            || (normalizedSnippet is not null && normalizedSnippet.Length > MaximumSnippetLength)
            || ContainsControl(normalizedTitle)
            || ContainsControl(normalizedUrl)
            || (normalizedSnippet is not null && ContainsControl(normalizedSnippet)))
        {
            return false;
        }

        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        source = new ModelSourceReference(normalizedTitle, parsed.AbsoluteUri, normalizedSnippet);
        return true;
    }

    private static bool ContainsControl(string value) => value.Any(char.IsControl);
}

/// <summary>
/// Validated provider usage. Values are token counts reported by the provider and
/// must be non-negative before they can drive settlement.
/// </summary>
public sealed record ModelUsage(int InputTokens, int OutputTokens)
{
    public long TotalTokens => (long)InputTokens + OutputTokens;
}

/// <summary>
/// Explicit, host-supplied price in integer budget units per one million tokens.
/// There is no built-in production price. A route without a valid price cannot
/// execute.
/// </summary>
public sealed record ModelPrice(long InputUnitsPerMillionTokens, long OutputUnitsPerMillionTokens)
{
    public bool IsValid =>
        InputUnitsPerMillionTokens >= 0
        && OutputUnitsPerMillionTokens >= 0
        && (InputUnitsPerMillionTokens > 0 || OutputUnitsPerMillionTokens > 0);
}

/// <summary>
/// One trusted, configured route. The endpoint, model and secret-key name are
/// host configuration; the Agent configuration must match all three. The value of
/// the credential is never part of this record.
/// </summary>
public sealed record ModelProviderRoute(
    string Provider,
    string ModelId,
    Uri Endpoint,
    string SecretKeyName,
    ModelPrice Price)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Provider)
        && !string.IsNullOrWhiteSpace(ModelId)
        && Endpoint is not null
        && Endpoint.IsAbsoluteUri
        && (Endpoint.Scheme == Uri.UriSchemeHttps || Endpoint.Scheme == Uri.UriSchemeHttp)
        && !string.IsNullOrWhiteSpace(SecretKeyName)
        && Price is not null
        && Price.IsValid;
}

/// <summary>
/// One provider adapter. Implementations must never log or persist the credential,
/// prompt body or raw response.
/// </summary>
public interface IModelProvider
{
    IAsyncEnumerable<ModelStreamEvent> StreamAsync(
        ModelProviderRoute route,
        ProviderCredential credential,
        ModelChatRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Typed provider failure payload yielded by a stream. The message is a stable,
/// secret-free description.
/// </summary>
public sealed record ModelProviderFailure(
    ModelProviderErrorCode Code,
    string Message,
    int? HttpStatusCode = null);

/// <summary>
/// Streaming events produced by a provider adapter.
/// </summary>
public abstract record ModelStreamEvent;

public sealed record ModelTextDelta(string Text) : ModelStreamEvent;

public sealed record ModelUsageReported(ModelUsage Usage) : ModelStreamEvent;

public sealed record ModelSourceReported(ModelSourceReference Source) : ModelStreamEvent;

public sealed record ModelStreamCompleted(string? FinishReason) : ModelStreamEvent;

public sealed record ModelStreamFailed(ModelProviderFailure Failure) : ModelStreamEvent;

/// <summary>
/// Credential wrapper. It deliberately hides the value from <see cref="ToString"/>
/// so accidental interpolation cannot print it.
/// </summary>
public sealed class ProviderCredential
{
    private readonly string _value;

    internal ProviderCredential(string value)
    {
        _value = value;
    }

    internal string Reveal() => _value;

    public override string ToString() => "[redacted]";
}

/// <summary>
/// Trusted host-side secret lookup by environment-style key name.
/// </summary>
public interface IProviderSecretResolver
{
    bool TryResolve(string secretKeyName, out ProviderCredential? credential);
}

/// <summary>
/// Environment-backed secret resolver for the local host. The key name is
/// validated before any environment read so an arbitrary variable cannot be
/// selected.
/// </summary>
public sealed class EnvironmentProviderSecretResolver : IProviderSecretResolver
{
    public bool TryResolve(string secretKeyName, out ProviderCredential? credential)
    {
        credential = null;
        if (!IsValidKeyName(secretKeyName))
        {
            return false;
        }

        string? value = Environment.GetEnvironmentVariable(secretKeyName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        credential = new ProviderCredential(value);
        return true;
    }

    internal static bool IsValidKeyName(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128 || !char.IsAsciiLetterUpper(value[0]))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!char.IsAsciiLetterUpper(character)
                && !char.IsAsciiDigit(character)
                && character != '_')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Resolves the trusted route for one Agent model configuration. A route only
/// matches when provider, model and secret-key name are exactly the configured
/// values, so neither chat input nor a changed key name can redirect egress.
/// </summary>
public interface IProviderRouteResolver
{
    bool TryResolve(AgentModelConfiguration model, out ModelProviderRoute? route);
}

public sealed class ConfiguredProviderRouteResolver : IProviderRouteResolver
{
    private readonly IReadOnlyList<ModelProviderRoute> _routes;

    public ConfiguredProviderRouteResolver(IReadOnlyList<ModelProviderRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        _routes = routes;
    }

    public bool TryResolve(AgentModelConfiguration model, out ModelProviderRoute? route)
    {
        route = null;
        if (model is null)
        {
            return false;
        }

        foreach (ModelProviderRoute candidate in _routes)
        {
            if (candidate is null || !candidate.IsValid)
            {
                continue;
            }

            if (!string.Equals(candidate.Provider, model.Provider, StringComparison.Ordinal)
                || !string.Equals(candidate.ModelId, model.Model, StringComparison.Ordinal)
                || !string.Equals(candidate.SecretKeyName, model.SecretKeyName, StringComparison.Ordinal))
            {
                continue;
            }

            route = candidate;
            return true;
        }

        return false;
    }
}

/// <summary>
/// Nonnegative integer cost conversion. The reservation is an upper bound derived
/// from the request and the configured price; actual settlement always uses the
/// validated provider usage.
/// </summary>
public static class ModelCostCalculator
{
    private const long TokensPerPriceUnit = 1_000_000;
    private const int MessageOverheadTokens = 8;

    public static bool TryCompute(
        ModelPrice price,
        int inputTokens,
        int outputTokens,
        out long units)
    {
        units = 0;
        if (price is null
            || !price.IsValid
            || inputTokens < 0
            || outputTokens < 0)
        {
            return false;
        }

        Int128 inputProduct = (Int128)inputTokens * price.InputUnitsPerMillionTokens;
        Int128 outputProduct = (Int128)outputTokens * price.OutputUnitsPerMillionTokens;
        Int128 total = CeilingDivide(inputProduct) + CeilingDivide(outputProduct);
        if (total > long.MaxValue)
        {
            return false;
        }

        units = (long)total;
        return true;
    }

    /// <summary>
    /// Conservative reservation estimate. UTF-8 bytes are treated as an upper
    /// bound on input tokens and the configured maximum output is charged in full.
    /// </summary>
    public static bool TryEstimateReservation(
        ModelPrice price,
        ModelChatRequest request,
        out long units)
    {
        units = 0;
        if (request is null || request.MaxOutputTokens <= 0)
        {
            return false;
        }

        long inputBytes = 0;
        foreach (ModelMessage message in request.Messages)
        {
            if (message is null || string.IsNullOrEmpty(message.Role))
            {
                return false;
            }

            try
            {
                inputBytes = checked(
                    inputBytes
                    + MessageOverheadTokens
                    + System.Text.Encoding.UTF8.GetByteCount(message.Role)
                    + System.Text.Encoding.UTF8.GetByteCount(message.Content ?? string.Empty));
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        if (inputBytes > int.MaxValue)
        {
            return false;
        }

        return TryCompute(price, (int)inputBytes, request.MaxOutputTokens, out units);
    }

    private static Int128 CeilingDivide(Int128 product)
    {
        if (product <= 0)
        {
            return 0;
        }

        return (product + TokensPerPriceUnit - 1) / TokensPerPriceUnit;
    }
}
