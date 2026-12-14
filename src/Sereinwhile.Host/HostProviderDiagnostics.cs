using Sereinwhile.ModelProvider;

namespace Sereinwhile.Host;

/// <summary>
/// Secret-free provider readiness for onboarding. It reads the configured route
/// and checks whether the host-side credential resolves; it never calls a
/// provider and never exposes the endpoint, secret key name or credential value.
/// </summary>
public sealed record ProviderReadiness(
    bool Configured,
    bool RouteValid,
    bool SecretAvailable,
    bool Ready,
    string? Provider,
    string? Model,
    string GuidanceKey,
    string Guidance);

public static class HostProviderDiagnostics
{
    public const string NotConfiguredKey = "provider_not_configured";
    public const string RouteInvalidKey = "provider_route_invalid";
    public const string SecretMissingKey = "provider_secret_missing";
    public const string ReadyKey = "provider_ready";

    public static ProviderReadiness Evaluate(
        HostConfiguration configuration,
        IProviderSecretResolver secretResolver)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(secretResolver);

        ModelProviderRoute? route = configuration.Route;
        if (route is null)
        {
            return new ProviderReadiness(
                Configured: false,
                RouteValid: false,
                SecretAvailable: false,
                Ready: false,
                Provider: null,
                Model: null,
                GuidanceKey: NotConfiguredKey,
                Guidance: "Configure the host-side provider route and credential in the Host environment, "
                    + "then restart the Host. Provider keys are never collected or stored in the browser.");
        }

        bool routeValid = route.IsValid;
        bool secretAvailable = routeValid && secretResolver.TryResolve(route.SecretKeyName, out _);
        bool ready = routeValid && secretAvailable;
        string guidanceKey;
        string guidance;
        if (!routeValid)
        {
            guidanceKey = RouteInvalidKey;
            guidance = "The host-side provider route is invalid. Review the provider, model, endpoint and price "
                + "settings, then restart the Host.";
        }
        else if (!secretAvailable)
        {
            guidanceKey = SecretMissingKey;
            guidance = "The host-side provider credential is not available. Provide the configured provider "
                + "key environment variable to the Host, then restart the Host.";
        }
        else
        {
            guidanceKey = ReadyKey;
            guidance = "The host-side provider route and credential are configured. Setup performs no paid "
                + "provider test call.";
        }

        return new ProviderReadiness(
            Configured: true,
            RouteValid: routeValid,
            SecretAvailable: secretAvailable,
            Ready: ready,
            Provider: route.Provider,
            Model: route.ModelId,
            GuidanceKey: guidanceKey,
            Guidance: guidance);
    }
}
