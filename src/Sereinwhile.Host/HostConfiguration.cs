using System.Globalization;
using System.Net;
using Sereinwhile.Chat;
using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

/// <summary>
/// Trusted host configuration. Owner identity, provider endpoint, credential key
/// name, integer price and chat authorization values are read only from the
/// environment. The browser never supplies them. The host is deliberately
/// loopback-only in this slice; broader exposure requires an authentication
/// decision that is not implemented here.
/// </summary>
public sealed class HostConfiguration
{
    public const string DefaultBindAddress = "127.0.0.1";
    public const int DefaultPort = 5217;
    public const int DefaultMaxOutputTokens = 512;
    public const int DefaultDeadlineSeconds = 120;

    private HostConfiguration(
        string ownerUserId,
        string connectionString,
        string bindAddress,
        int port,
        string webRoot,
        ModelProviderRoute? route,
        string capability,
        string operation,
        string purpose,
        string scopeId,
        int policyVersion,
        int maxOutputTokens,
        TimeSpan deadline,
        string? bootstrapScenario)
    {
        OwnerUserId = ownerUserId;
        ConnectionString = connectionString;
        BindAddress = bindAddress;
        Port = port;
        WebRoot = webRoot;
        Route = route;
        Capability = capability;
        Operation = operation;
        Purpose = purpose;
        ScopeId = scopeId;
        PolicyVersion = policyVersion;
        MaxOutputTokens = maxOutputTokens;
        Deadline = deadline;
        BootstrapScenario = bootstrapScenario;
    }

    public string OwnerUserId { get; }

    public string ConnectionString { get; }

    public string BindAddress { get; }

    public int Port { get; }

    public string WebRoot { get; }

    public ModelProviderRoute? Route { get; }

    public string Capability { get; }

    public string Operation { get; }

    public string Purpose { get; }

    public string ScopeId { get; }

    public int PolicyVersion { get; }

    public int MaxOutputTokens { get; }

    public TimeSpan Deadline { get; }

    public string? BootstrapScenario { get; }

    public ChatAuthorizationOptions Authorization =>
        new(Capability, Operation, Purpose, ScopeId, BudgetCategory.UserInteraction, PolicyVersion);

    public string ListenUrl =>
        BindAddress.Contains(':', StringComparison.Ordinal)
            ? $"http://[{BindAddress}]:{Port.ToString(CultureInfo.InvariantCulture)}"
            : $"http://{BindAddress}:{Port.ToString(CultureInfo.InvariantCulture)}";

    public static HostConfiguration Load()
    {
        string owner = Require("SEREINWHILE_OWNER_USER_ID");
        if (!IsIdentifier(owner))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_OWNER_USER_ID must be a bounded identifier without whitespace.");
        }

        string connectionString = Require("SEREINWHILE_DATABASE");
        string bindAddress = Optional("SEREINWHILE_BIND_ADDRESS") ?? DefaultBindAddress;
        if (!IsLoopback(bindAddress))
        {
            throw new InvalidOperationException(
                "SW-0017 is local-only. SEREINWHILE_BIND_ADDRESS must be a loopback address until host authentication is implemented.");
        }

        int port = ReadInt("SEREINWHILE_PORT", DefaultPort, 1, 65_535);
        string webRoot = Optional("SEREINWHILE_WEB_ROOT") ?? "wwwroot";
        int maxOutputTokens = ReadInt("SEREINWHILE_MAX_OUTPUT_TOKENS", DefaultMaxOutputTokens, 1, 1_000_000);
        int deadlineSeconds = ReadInt("SEREINWHILE_DEADLINE_SECONDS", DefaultDeadlineSeconds, 1, 600);
        string capability = Optional("SEREINWHILE_CHAT_CAPABILITY") ?? "model.completion";
        string operation = Optional("SEREINWHILE_CHAT_OPERATION") ?? "invoke";
        string purpose = Optional("SEREINWHILE_CHAT_PURPOSE") ?? "user-interaction";
        string scopeId = Optional("SEREINWHILE_CHAT_SCOPE") ?? "local";
        int policyVersion = ReadInt("SEREINWHILE_CHAT_POLICY_VERSION", 1, 1, int.MaxValue);
        if (!IsIdentifier(capability)
            || !IsIdentifier(operation)
            || !IsIdentifier(scopeId)
            || string.IsNullOrWhiteSpace(purpose)
            || purpose.Length > 256
            || purpose.Any(char.IsControl))
        {
            throw new InvalidOperationException("The chat authorization configuration is invalid.");
        }

        string? bootstrapScenario = Optional("SEREINWHILE_BOOTSTRAP_SCENARIO");
        if (bootstrapScenario is not null
            && !string.Equals(bootstrapScenario, "demo", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SEREINWHILE_BOOTSTRAP_SCENARIO supports only 'demo'.");
        }

        ModelProviderRoute? route = LoadRoute();
        if (bootstrapScenario is not null && route is null)
        {
            throw new InvalidOperationException(
                "The demo bootstrap requires a complete trusted provider route and price.");
        }

        return new HostConfiguration(
            owner,
            connectionString,
            bindAddress,
            port,
            webRoot,
            route,
            capability,
            operation,
            purpose,
            scopeId,
            policyVersion,
            maxOutputTokens,
            TimeSpan.FromSeconds(deadlineSeconds),
            bootstrapScenario);
    }

    private static ModelProviderRoute? LoadRoute()
    {
        string? provider = Optional("SEREINWHILE_PROVIDER");
        string? model = Optional("SEREINWHILE_MODEL");
        string? secretKeyName = Optional("SEREINWHILE_SECRET_KEY_NAME");
        string? endpointText = Optional("SEREINWHILE_ENDPOINT");
        string? inputPriceText = Optional("SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION");
        string? outputPriceText = Optional("SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION");
        bool any = provider is not null
            || model is not null
            || secretKeyName is not null
            || endpointText is not null
            || inputPriceText is not null
            || outputPriceText is not null;
        if (!any)
        {
            return null;
        }

        if (provider is null
            || model is null
            || secretKeyName is null
            || endpointText is null
            || inputPriceText is null
            || outputPriceText is null)
        {
            throw new InvalidOperationException(
                "A configured route requires provider, model, secret-key name, endpoint and both prices.");
        }

        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out Uri? endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new InvalidOperationException("SEREINWHILE_ENDPOINT must be an absolute HTTP(S) endpoint.");
        }

        if (!long.TryParse(inputPriceText, NumberStyles.None, CultureInfo.InvariantCulture, out long inputPrice)
            || !long.TryParse(outputPriceText, NumberStyles.None, CultureInfo.InvariantCulture, out long outputPrice))
        {
            throw new InvalidOperationException("The configured price must be a non-negative integer.");
        }

        var route = new ModelProviderRoute(
            provider,
            model,
            endpoint,
            secretKeyName,
            new ModelPrice(inputPrice, outputPrice));
        if (!route.IsValid)
        {
            throw new InvalidOperationException(
                "The configured route is invalid; the price must be positive and all selectors bounded.");
        }

        return route;
    }

    private static string Require(string name) =>
        Optional(name) ?? throw new InvalidOperationException($"{name} is required.");

    private static string? Optional(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static int ReadInt(string name, int fallback, int minimum, int maximum)
    {
        string? text = Optional(name);
        if (text is null)
        {
            return fallback;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < minimum
            || value > maximum)
        {
            throw new InvalidOperationException($"{name} must be an integer between {minimum} and {maximum}.");
        }

        return value;
    }

    private static bool IsLoopback(string value)
    {
        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(value, out IPAddress? address) && IPAddress.IsLoopback(address);
    }

    private static bool IsIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return false;
            }

            if (!char.IsLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or ':' or '/' or '@'))
            {
                return false;
            }
        }

        return true;
    }
}
