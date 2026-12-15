using System.Globalization;
using Sereinwhile.Chat;
using Sereinwhile.ModelProvider;
using Sereinwhile.Policy;

namespace Sereinwhile.Host;

/// <summary>
/// Trusted host configuration. Owner identity, provider endpoint, credential key
/// name, integer price and chat authorization values are read only from the
/// environment. The browser never supplies them. The product default requires
/// owner authentication; the explicit <c>SEREINWHILE_DEV_NO_AUTH=1</c> opt-in is
/// reserved for local development/test stacks and cannot be combined with remote
/// exposure or a host access token.
/// </summary>
public sealed class HostConfiguration
{
    public const string DefaultBindAddress = HostBindPolicy.DefaultBindAddress;
    public const string DevNoAuthVariable = "SEREINWHILE_DEV_NO_AUTH";
    public const int DefaultPort = 5217;
    public const int DefaultMaxOutputTokens = 512;
    public const int DefaultDeadlineSeconds = 120;
    public const string DefaultDemoGrantExpiry = "2030-12-31T23:59:59Z";

    private static readonly DateTimeOffset DefaultDemoGrantExpiryValue = DateTimeOffset.Parse(
        DefaultDemoGrantExpiry,
        CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal);

    private HostConfiguration(
        string ownerUserId,
        string connectionString,
        string bindAddress,
        bool allowContainerBind,
        bool allowRemote,
        bool devNoAuth,
        string? accessToken,
        string? tlsCertPath,
        string? tlsCertPassword,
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
        string? bootstrapScenario,
        DateTimeOffset demoGrantExpiry,
        bool includeRevokedDemoAgent,
        int? dreamingIntervalSeconds,
        int? cognitiveIntervalSeconds,
        string? promptsRoot,
        string? reasoningEffort,
        IReadOnlyList<string> effortOptions,
        bool imageInputEnabled,
        int? radarIntervalSeconds,
        IReadOnlyList<Uri> radarFeeds,
        IReadOnlyList<string> radarAllowedHostSuffixes,
        bool radarAllowLoopbackHttp,
        bool toolCallingEnabled,
        int? memoryExtractionIntervalSeconds,
        string? mcpConfigFile,
        string? skillsRoot,
        string? skillsCatalogFile,
        string? worldWatchConfigFile,
        string? workspaceCommandsFile,
        int chatRateLimitPerMinute,
        int toolRateLimitPerMinute,
        int managementRateLimitPerMinute,
        int radarRateLimitPerMinute)
    {
        OwnerUserId = ownerUserId;
        ConnectionString = connectionString;
        BindAddress = bindAddress;
        AllowContainerBind = allowContainerBind;
        AllowRemote = allowRemote;
        DevNoAuth = devNoAuth;
        AccessToken = accessToken;
        TlsCertPath = tlsCertPath;
        TlsCertPassword = tlsCertPassword;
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
        DemoGrantExpiry = demoGrantExpiry;
        IncludeRevokedDemoAgent = includeRevokedDemoAgent;
        DreamingIntervalSeconds = dreamingIntervalSeconds;
        CognitiveIntervalSeconds = cognitiveIntervalSeconds;
        PromptsRoot = promptsRoot;
        ReasoningEffort = reasoningEffort;
        EffortOptions = effortOptions;
        ImageInputEnabled = imageInputEnabled;
        RadarIntervalSeconds = radarIntervalSeconds;
        RadarFeeds = radarFeeds;
        RadarAllowedHostSuffixes = radarAllowedHostSuffixes;
        RadarAllowLoopbackHttp = radarAllowLoopbackHttp;
        ToolCallingEnabled = toolCallingEnabled;
        MemoryExtractionIntervalSeconds = memoryExtractionIntervalSeconds;
        McpConfigFile = mcpConfigFile;
        SkillsRoot = skillsRoot;
        SkillsCatalogFile = skillsCatalogFile;
        WorldWatchConfigFile = worldWatchConfigFile;
        WorkspaceCommandsFile = workspaceCommandsFile;
        ChatRateLimitPerMinute = chatRateLimitPerMinute;
        ToolRateLimitPerMinute = toolRateLimitPerMinute;
        ManagementRateLimitPerMinute = managementRateLimitPerMinute;
        RadarRateLimitPerMinute = radarRateLimitPerMinute;
    }

    public string OwnerUserId { get; }

    public string ConnectionString { get; }

    public string BindAddress { get; }

    /// <summary>
    /// True when the explicit container opt-in is enabled. It permits only a
    /// wildcard bind; a specific non-loopback address is still rejected. It does
    /// not change the Compose host-side loopback publication default.
    /// </summary>
    public bool AllowContainerBind { get; }

    /// <summary>
    /// True when the owner explicitly enabled the remote single-user profile. It
    /// requires an access token and a TLS certificate; the default remains
    /// loopback-only.
    /// </summary>
    public bool AllowRemote { get; }

    /// <summary>
    /// Explicit local development/test opt-in. It disables owner authentication
    /// and is rejected together with remote exposure or an access token. The
    /// product default is false and requires owner setup/session authentication.
    /// </summary>
    public bool DevNoAuth { get; }

    public string? AccessToken { get; }

    public string? TlsCertPath { get; }

    public string? TlsCertPassword { get; }

    public bool RequiresAuth => !DevNoAuth;

    public bool UsesHttps => TlsCertPath is not null;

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

    /// <summary>
    /// Synthetic local demo grant expiry. It is fixed so repeated host starts keep
    /// the original grant rather than rotating it. It is not a production grant.
    /// </summary>
    public DateTimeOffset DemoGrantExpiry { get; }

    /// <summary>
    /// Adds the local revoked-Agent seed so the fail-closed revocation path can be
    /// inspected and smoke-tested. It is off by default and only used by the demo
    /// bootstrap.
    /// </summary>
    public bool IncludeRevokedDemoAgent { get; }

    /// <summary>
    /// Opt-in period for the local Dreaming scheduler loop. Null disables the
    /// loop; a value is clamped by the host parser to 1-3600 seconds.
    /// </summary>
    public int? DreamingIntervalSeconds { get; }

    /// <summary>
    /// Opt-in period for the local deterministic cognitive reflection loop. Null
    /// disables the loop; a value is clamped by the host parser to 1-3600 seconds.
    /// </summary>
    public int? CognitiveIntervalSeconds { get; }

    /// <summary>
    /// Optional trusted root containing the fixed prompts/ tree. When set it
    /// must exist and pass hash validation; otherwise the Host looks for a local
    /// prompts/ tree.
    /// </summary>
    public string? PromptsRoot { get; }

    /// <summary>
    /// Optional host-selected OpenAI-compatible reasoning effort. Null leaves the
    /// provider default unchanged; supported values are none/minimal/low/medium/high/max.
    /// </summary>
    public string? ReasoningEffort { get; }

    /// <summary>
    /// Ordered lowercase effort values allowed for per-request chat selection. Empty
    /// when the Host advertises no effort options; otherwise includes the default
    /// configured effort when one is set.
    /// </summary>
    public IReadOnlyList<string> EffortOptions { get; }

    /// <summary>
    /// True only when the host operator enables inline image input for chat turns.
    /// </summary>
    public bool ImageInputEnabled { get; }

    /// <summary>
    /// Validates an optional request reasoning effort against the supported values
    /// and the Host-configured option list. Null means the caller omitted it and
    /// the Host default applies.
    /// </summary>
    public bool TryValidateReasoningEffort(
        string? requested,
        out string? normalized,
        out string? error)
    {
        normalized = null;
        error = null;
        if (requested is null)
        {
            return true;
        }

        string candidate = requested.Trim().ToLowerInvariant();
        if (!ModelReasoningEffort.IsSupported(candidate))
        {
            error = "The reasoning effort is not supported. Allowed values: none, minimal, low, medium, high, max.";
            return false;
        }

        if (!EffortOptions.Contains(candidate, StringComparer.Ordinal))
        {
            error = "The reasoning effort is not enabled for this Host.";
            return false;
        }

        normalized = candidate;
        return true;
    }

    /// <summary>
    /// Opt-in period for the Radar feed loop. Null disables all network Radar
    /// activity; enabling requires at least one configured HTTPS feed.
    /// </summary>
    public int? RadarIntervalSeconds { get; }

    public IReadOnlyList<Uri> RadarFeeds { get; }

    public IReadOnlyList<string> RadarAllowedHostSuffixes { get; }

    /// <summary>
    /// Explicit test/dev opt-in allowing HTTP Radar feeds on loopback hosts only.
    /// HTTPS remains required for every other feed by default.
    /// </summary>
    public bool RadarAllowLoopbackHttp { get; }

    /// <summary>
    /// Explicit Host opt-in for owner-triggered bounded model tool-calling runs.
    /// Default false; tool calling additionally requires per-Agent opt-in and an
    /// Available Agent.
    /// </summary>
    public bool ToolCallingEnabled { get; }

    /// <summary>
    /// Opt-in period for the local reviewed memory-extraction loop. Null disables
    /// extraction; a value is clamped by the parser to 1-3600 seconds.
    /// </summary>
    public int? MemoryExtractionIntervalSeconds { get; }

    /// <summary>
    /// Optional host-owned JSON file listing allowlisted MCP servers. No server is
    /// started at startup; each execution connects to one configured server.
    /// </summary>
    public string? McpConfigFile { get; }

    public string? SkillsRoot { get; }

    public string? SkillsCatalogFile { get; }

    /// <summary>
    /// Optional host-owned JSON file listing local directories to watch as
    /// read-only World Model file-event sources. Null disables file watching.
    /// </summary>
    public string? WorldWatchConfigFile { get; }

    /// <summary>
    /// Optional host-owned JSON catalog of allowlisted named commands for
    /// authorized workspace Execute operations. Null disables execution.
    /// </summary>
    public string? WorkspaceCommandsFile { get; }

    public int ChatRateLimitPerMinute { get; }

    public int ToolRateLimitPerMinute { get; }

    public int ManagementRateLimitPerMinute { get; }

    public int RadarRateLimitPerMinute { get; }

    public ChatAuthorizationOptions Authorization =>
        new(Capability, Operation, Purpose, ScopeId, BudgetCategory.UserInteraction, PolicyVersion);

    public string ListenUrl =>
        BindAddress.Contains(':', StringComparison.Ordinal)
            ? $"{(UsesHttps ? "https" : "http")}://[{BindAddress}]:{Port.ToString(CultureInfo.InvariantCulture)}"
            : $"{(UsesHttps ? "https" : "http")}://{BindAddress}:{Port.ToString(CultureInfo.InvariantCulture)}";

    public static HostConfiguration Load()
    {
        string owner = Require("SEREINWHILE_OWNER_USER_ID");
        if (!IsIdentifier(owner))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_OWNER_USER_ID must be a bounded identifier without whitespace.");
        }

        string connectionString = Require("SEREINWHILE_DATABASE");
        bool allowContainerBind = ReadBoolean(HostBindPolicy.ContainerOptInVariable, fallback: false);
        bool allowRemote = ReadBoolean("SEREINWHILE_ALLOW_REMOTE", fallback: false);
        bool devNoAuth = ReadBoolean(DevNoAuthVariable, fallback: false);
        string bindAddress = HostBindPolicy.Resolve(
            Optional("SEREINWHILE_BIND_ADDRESS"),
            allowContainerBind,
            allowRemote);
        string? accessToken = Optional("SEREINWHILE_ACCESS_TOKEN");
        string? tlsCertPath = Optional("SEREINWHILE_TLS_CERT_PATH");
        string? tlsCertPassword = Optional("SEREINWHILE_TLS_CERT_PASSWORD");
        if (accessToken is not null
            && (accessToken.Length is < 32 or > 256 || accessToken.Any(char.IsWhiteSpace) || accessToken.Any(char.IsControl)))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_ACCESS_TOKEN must be 32-256 non-whitespace, non-control characters.");
        }

        if (allowRemote && (accessToken is null || tlsCertPath is null))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_ALLOW_REMOTE=1 requires SEREINWHILE_ACCESS_TOKEN and SEREINWHILE_TLS_CERT_PATH.");
        }

        if (devNoAuth && allowRemote)
        {
            throw new InvalidOperationException(
                "SEREINWHILE_DEV_NO_AUTH=1 cannot be combined with SEREINWHILE_ALLOW_REMOTE=1.");
        }

        if (devNoAuth && accessToken is not null)
        {
            throw new InvalidOperationException(
                "SEREINWHILE_DEV_NO_AUTH=1 cannot be combined with SEREINWHILE_ACCESS_TOKEN.");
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

        if (bootstrapScenario is not null && !devNoAuth)
        {
            throw new InvalidOperationException(
                "SEREINWHILE_BOOTSTRAP_SCENARIO=demo requires SEREINWHILE_DEV_NO_AUTH=1 and is for local development only.");
        }

        DateTimeOffset demoGrantExpiry = ReadDateTimeOffset(
            "SEREINWHILE_DEMO_GRANT_EXPIRY",
            DefaultDemoGrantExpiryValue);
        bool includeRevokedDemoAgent = ReadBoolean(
            "SEREINWHILE_DEMO_INCLUDE_REVOKED",
            fallback: false);
        string? promptsRoot = Optional("SEREINWHILE_PROMPTS_ROOT");
        if (promptsRoot is not null
            && (promptsRoot.Length > 512 || promptsRoot.Any(char.IsControl)))
        {
            throw new InvalidOperationException("SEREINWHILE_PROMPTS_ROOT is invalid.");
        }

        int? dreamingIntervalSeconds = null;
        string? dreamingInterval = Optional("SEREINWHILE_DREAMING_INTERVAL_SECONDS");
        if (dreamingInterval is not null)
        {
            if (!int.TryParse(
                    dreamingInterval,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int interval)
                || interval is < 1 or > 3_600)
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_DREAMING_INTERVAL_SECONDS must be an integer between 1 and 3600.");
            }

            dreamingIntervalSeconds = interval;
        }

        int? cognitiveIntervalSeconds = null;
        string? cognitiveInterval = Optional("SEREINWHILE_COGNITIVE_INTERVAL_SECONDS");
        if (cognitiveInterval is not null)
        {
            if (!int.TryParse(
                    cognitiveInterval,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int interval)
                || interval is < 1 or > 3_600)
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_COGNITIVE_INTERVAL_SECONDS must be an integer between 1 and 3600.");
            }

            cognitiveIntervalSeconds = interval;
        }

        string? reasoningEffort = Optional("SEREINWHILE_REASONING_EFFORT");
        if (reasoningEffort is not null)
        {
            reasoningEffort = reasoningEffort.ToLowerInvariant();
            if (!ModelReasoningEffort.IsSupported(reasoningEffort))
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_REASONING_EFFORT must be one of none, minimal, low, medium, high, max.");
            }
        }

        string? effortOptionsText = Optional("SEREINWHILE_EFFORT_OPTIONS");
        var effortOptions = new List<string>();
        if (effortOptionsText is not null)
        {
            string[] options = effortOptionsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (options.Length == 0
                || options.Any(option => !ModelReasoningEffort.IsSupported(option.ToLowerInvariant())))
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_EFFORT_OPTIONS must list supported efforts and include the selected reasoning effort.");
            }

            foreach (string option in options)
            {
                string normalized = option.ToLowerInvariant();
                if (!effortOptions.Contains(normalized, StringComparer.Ordinal))
                {
                    effortOptions.Add(normalized);
                }
            }
        }

        if (reasoningEffort is not null)
        {
            if (effortOptions.Count == 0)
            {
                effortOptions.Add(reasoningEffort);
            }
            else if (!effortOptions.Contains(reasoningEffort, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_EFFORT_OPTIONS must list supported efforts and include the selected reasoning effort.");
            }
        }

        bool imageInputEnabled = ReadBoolean("SEREINWHILE_IMAGE_INPUT", fallback: false);

        bool radarAllowLoopbackHttp = ReadBoolean("SEREINWHILE_RADAR_ALLOW_LOOPBACK", fallback: false);
        var radarFeeds = new List<Uri>();
        string? radarFeedsText = Optional("SEREINWHILE_RADAR_FEEDS");
        if (radarFeedsText is not null)
        {
            string[] parts = radarFeedsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 0 or > 8)
            {
                throw new InvalidOperationException("SEREINWHILE_RADAR_FEEDS must list between 1 and 8 URLs.");
            }

            foreach (string part in parts)
            {
                if (!Uri.TryCreate(part, UriKind.Absolute, out Uri? feed)
                    || (!IsAllowedRadarFeedUri(feed, radarAllowLoopbackHttp))
                    || !string.IsNullOrEmpty(feed.UserInfo)
                    || feed.AbsoluteUri.Length > 2048
                    || string.IsNullOrWhiteSpace(feed.Host))
                {
                    throw new InvalidOperationException(
                        "Each Radar feed must be an absolute HTTPS URL without credentials"
                        + " (HTTP is allowed only on loopback with SEREINWHILE_RADAR_ALLOW_LOOPBACK=1).");
                }

                if (radarFeeds.Any(existing => string.Equals(existing.AbsoluteUri, feed.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("Radar feed URLs must be unique.");
                }

                radarFeeds.Add(feed);
            }
        }

        var radarAllowedHosts = new List<string>();
        string? radarAllowedText = Optional("SEREINWHILE_RADAR_ALLOWED_HOSTS");
        if (radarAllowedText is not null)
        {
            string[] parts = radarAllowedText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 0 or > 32)
            {
                throw new InvalidOperationException("SEREINWHILE_RADAR_ALLOWED_HOSTS must list between 1 and 32 host suffixes.");
            }

            foreach (string part in parts)
            {
                if (part.Length > 253
                    || part.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))
                    || part.Contains('/', StringComparison.Ordinal)
                    || part.Contains(':', StringComparison.Ordinal)
                    || !part.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-'))
                {
                    throw new InvalidOperationException("SEREINWHILE_RADAR_ALLOWED_HOSTS contains an invalid host suffix.");
                }

                radarAllowedHosts.Add(part.ToLowerInvariant());
            }
        }
        else
        {
            radarAllowedHosts.AddRange(radarFeeds.Select(feed => feed.Host.ToLowerInvariant()).Distinct(StringComparer.Ordinal));
        }

        if (radarFeeds.Count > 0 && radarFeeds.Any(feed => !radarAllowedHosts.Any(suffix =>
            feed.Host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || feed.Host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_RADAR_ALLOWED_HOSTS must allow every configured Radar feed host.");
        }

        int? radarIntervalSeconds = null;
        string? radarInterval = Optional("SEREINWHILE_RADAR_INTERVAL_SECONDS");
        if (radarInterval is not null)
        {
            if (!int.TryParse(radarInterval, NumberStyles.None, CultureInfo.InvariantCulture, out int interval)
                || interval is < 1 or > 3_600)
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_RADAR_INTERVAL_SECONDS must be an integer between 1 and 3600.");
            }

            if (radarFeeds.Count == 0)
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_RADAR_INTERVAL_SECONDS requires SEREINWHILE_RADAR_FEEDS.");
            }

            radarIntervalSeconds = interval;
        }

        bool toolCallingEnabled = ReadBoolean("SEREINWHILE_TOOL_CALLING", fallback: false);

        int? memoryExtractionIntervalSeconds = null;
        string? memoryExtractionInterval = Optional("SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS");
        if (memoryExtractionInterval is not null)
        {
            if (!int.TryParse(
                    memoryExtractionInterval,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int interval)
                || interval is < 1 or > 3_600)
            {
                throw new InvalidOperationException(
                    "SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS must be an integer between 1 and 3600.");
            }

            memoryExtractionIntervalSeconds = interval;
        }

        string? skillsRoot = OptionalPath("SEREINWHILE_SKILLS_ROOT");
        string? skillsCatalogFile = OptionalPath("SEREINWHILE_SKILLS_CATALOG_FILE");
        if ((skillsRoot is null) != (skillsCatalogFile is null))
        {
            throw new InvalidOperationException(
                "SEREINWHILE_SKILLS_ROOT and SEREINWHILE_SKILLS_CATALOG_FILE must be set together.");
        }

        ModelProviderRoute? route = LoadRoute();
        if (bootstrapScenario is not null && route is null)
        {
            throw new InvalidOperationException(
                "The demo bootstrap requires a complete trusted provider route and price.");
        }

        int chatRateLimit = ReadInt("SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE", 60, 1, 100_000);
        int toolRateLimit = ReadInt("SEREINWHILE_RATE_LIMIT_TOOL_PER_MINUTE", 30, 1, 100_000);
        int managementRateLimit = ReadInt("SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE", 60, 1, 100_000);
        int radarRateLimit = ReadInt("SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE", 60, 1, 100_000);

        return new HostConfiguration(
            owner,
            connectionString,
            bindAddress,
            allowContainerBind,
            allowRemote,
            devNoAuth,
            accessToken,
            tlsCertPath,
            tlsCertPassword,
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
            bootstrapScenario,
            demoGrantExpiry,
            includeRevokedDemoAgent,
            dreamingIntervalSeconds,
            cognitiveIntervalSeconds,
            promptsRoot,
            reasoningEffort,
            effortOptions,
            imageInputEnabled,
            radarIntervalSeconds,
            radarFeeds,
            radarAllowedHosts,
            radarAllowLoopbackHttp,
            toolCallingEnabled,
            memoryExtractionIntervalSeconds,
            OptionalPath("SEREINWHILE_MCP_CONFIG_FILE"),
            skillsRoot,
            skillsCatalogFile,
            OptionalPath("SEREINWHILE_WORLD_WATCH_CONFIG_FILE"),
            OptionalPath("SEREINWHILE_WORKSPACE_COMMANDS_FILE"),
            chatRateLimit,
            toolRateLimit,
            managementRateLimit,
            radarRateLimit);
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

    private static bool IsAllowedRadarFeedUri(Uri? feed, bool allowLoopbackHttp) =>
        feed is not null
        && (feed.Scheme == Uri.UriSchemeHttps
            || (allowLoopbackHttp
                && feed.Scheme == Uri.UriSchemeHttp
                && (feed.Host.Equals("127.0.0.1", StringComparison.Ordinal)
                    || feed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                    || feed.Host.Equals("::1", StringComparison.Ordinal))));

    private static string? OptionalPath(string name)
    {
        string? value = Optional(name);
        if (value is not null && (value.Length > 512 || value.Any(char.IsControl)))
        {
            throw new InvalidOperationException($"{name} is invalid.");
        }

        return value;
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

    private static bool ReadBoolean(string name, bool fallback)
    {
        string? text = Optional(name);
        if (text is null)
        {
            return fallback;
        }

        if (string.Equals(text, "1", StringComparison.Ordinal)
            || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(text, "0", StringComparison.Ordinal)
            || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new InvalidOperationException($"{name} must be 0 or 1.");
    }

    private static DateTimeOffset ReadDateTimeOffset(string name, DateTimeOffset fallback)
    {
        string? text = Optional(name);
        if (text is null)
        {
            return fallback;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset value)
            || value == default)
        {
            throw new InvalidOperationException($"{name} must be an ISO 8601 date-time with an offset.");
        }

        return value;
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
