using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Sereinwhile.Host;

namespace Sereinwhile.Contracts.SW0032;

/// <summary>
/// Deterministic configuration checks for the SW-0032 container bind opt-in and
/// demo bootstrap settings. It reads no database and makes no network request.
/// </summary>
internal static class Program
{
    private const string Owner = "owner-sw0032-bind";
    private const string Database =
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused";

    private static readonly string[] KnownEnvironmentVariables =
    [
        "SEREINWHILE_OWNER_USER_ID",
        "SEREINWHILE_DATABASE",
        "SEREINWHILE_BIND_ADDRESS",
        "SEREINWHILE_ALLOW_CONTAINER_BIND",
        "SEREINWHILE_DEV_NO_AUTH",
        "SEREINWHILE_ALLOW_REMOTE",
        "SEREINWHILE_ACCESS_TOKEN",
        "SEREINWHILE_TLS_CERT_PATH",
        "SEREINWHILE_TLS_CERT_PASSWORD",
        "SEREINWHILE_PORT",
        "SEREINWHILE_WEB_ROOT",
        "SEREINWHILE_MAX_OUTPUT_TOKENS",
        "SEREINWHILE_DEADLINE_SECONDS",
        "SEREINWHILE_CHAT_CAPABILITY",
        "SEREINWHILE_CHAT_OPERATION",
        "SEREINWHILE_CHAT_PURPOSE",
        "SEREINWHILE_CHAT_SCOPE",
        "SEREINWHILE_CHAT_POLICY_VERSION",
        "SEREINWHILE_BOOTSTRAP_SCENARIO",
        "SEREINWHILE_DEMO_GRANT_EXPIRY",
        "SEREINWHILE_DEMO_INCLUDE_REVOKED",
        "SEREINWHILE_PROVIDER",
        "SEREINWHILE_MODEL",
        "SEREINWHILE_SECRET_KEY_NAME",
        "SEREINWHILE_ENDPOINT",
        "SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION",
        "SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION",
    ];

    private static int _failures;

    private static int Main()
    {
        ExpectSuccess(
            "default bind remains loopback and fail-closed",
            Overrides(),
            configuration =>
            {
                Equal("127.0.0.1", configuration.BindAddress);
                False(configuration.AllowContainerBind);
            });

        ExpectSuccess(
            "localhost is accepted",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "localhost")),
            configuration => Equal("localhost", configuration.BindAddress));

        ExpectSuccess(
            "IPv4 loopback is accepted",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "127.0.0.1")),
            configuration => Equal("127.0.0.1", configuration.BindAddress));

        ExpectSuccess(
            "IPv6 loopback is accepted",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "::1")),
            configuration => Equal("::1", configuration.BindAddress));

        ExpectFailure(
            "IPv4 wildcard is rejected without the container opt-in",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "0.0.0.0")),
            "local-only");

        ExpectFailure(
            "IPv6 wildcard is rejected without the container opt-in",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "::")),
            "local-only");

        ExpectSuccess(
            "IPv4 wildcard is accepted with the explicit container opt-in",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "0.0.0.0"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1")),
            configuration =>
            {
                Equal("0.0.0.0", configuration.BindAddress);
                True(configuration.AllowContainerBind);
            });

        ExpectSuccess(
            "IPv6 wildcard is accepted with the explicit container opt-in",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "::"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1")),
            configuration => Equal("::", configuration.BindAddress));

        ExpectFailure(
            "a specific non-loopback address is rejected even with the opt-in",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "192.0.2.10"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1")),
            "unspecified");

        ExpectFailure(
            "a malformed opt-in value is rejected",
            Overrides(("SEREINWHILE_ALLOW_CONTAINER_BIND", "yes")),
            "0 or 1");

        ExpectSuccess(
            "the product default requires owner authentication",
            Overrides(),
            configuration =>
            {
                False(configuration.DevNoAuth);
                True(configuration.RequiresAuth);
            });

        ExpectSuccess(
            "explicit dev no-auth mode is accepted for local development",
            Overrides(("SEREINWHILE_DEV_NO_AUTH", "1")),
            configuration =>
            {
                True(configuration.DevNoAuth);
                False(configuration.RequiresAuth);
            });

        ExpectFailure(
            "dev no-auth cannot be combined with remote exposure",
            Overrides(
                ("SEREINWHILE_DEV_NO_AUTH", "1"),
                ("SEREINWHILE_ALLOW_REMOTE", "1"),
                ("SEREINWHILE_ACCESS_TOKEN", "0123456789abcdef0123456789abcdef01234567"),
                ("SEREINWHILE_TLS_CERT_PATH", "C:\\certs\\sereinwhile.pfx")),
            "cannot be combined with SEREINWHILE_ALLOW_REMOTE");

        ExpectFailure(
            "dev no-auth cannot be combined with an access token",
            Overrides(
                ("SEREINWHILE_DEV_NO_AUTH", "1"),
                ("SEREINWHILE_ACCESS_TOKEN", "0123456789abcdef0123456789abcdef01234567")),
            "cannot be combined with SEREINWHILE_ACCESS_TOKEN");

        ExpectFailure(
            "a non-IP bind address is rejected",
            Overrides(("SEREINWHILE_BIND_ADDRESS", "not-an-ip")),
            "loopback address or an IP address");

        const string Token = "0123456789abcdef0123456789abcdef01234567";
        ExpectSuccess(
            "the remote single-owner profile requires and accepts token and TLS",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "0.0.0.0"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1"),
                ("SEREINWHILE_ALLOW_REMOTE", "1"),
                ("SEREINWHILE_ACCESS_TOKEN", Token),
                ("SEREINWHILE_TLS_CERT_PATH", "C:\\certs\\sereinwhile.pfx")),
            configuration =>
            {
                True(configuration.AllowRemote);
                True(configuration.RequiresAuth);
                True(configuration.UsesHttps);
                Equal("https://0.0.0.0:5217", configuration.ListenUrl);
            });

        ExpectSuccess(
            "a specific LAN address is accepted with the remote profile",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "192.0.2.10"),
                ("SEREINWHILE_ALLOW_REMOTE", "1"),
                ("SEREINWHILE_ACCESS_TOKEN", Token),
                ("SEREINWHILE_TLS_CERT_PATH", "C:\\certs\\sereinwhile.pfx")),
            configuration => Equal("192.0.2.10", configuration.BindAddress));

        ExpectFailure(
            "the remote profile without a token is rejected",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "0.0.0.0"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1"),
                ("SEREINWHILE_ALLOW_REMOTE", "1"),
                ("SEREINWHILE_TLS_CERT_PATH", "C:\\certs\\sereinwhile.pfx")),
            "requires SEREINWHILE_ACCESS_TOKEN");

        ExpectFailure(
            "the remote profile without TLS is rejected",
            Overrides(
                ("SEREINWHILE_BIND_ADDRESS", "0.0.0.0"),
                ("SEREINWHILE_ALLOW_CONTAINER_BIND", "1"),
                ("SEREINWHILE_ALLOW_REMOTE", "1"),
                ("SEREINWHILE_ACCESS_TOKEN", Token)),
            "requires SEREINWHILE_ACCESS_TOKEN and SEREINWHILE_TLS_CERT_PATH");

        ExpectFailure(
            "a short access token is rejected",
            Overrides(("SEREINWHILE_ACCESS_TOKEN", "short")),
            "32-256");

        ExpectSuccess(
            "TLS and a token are accepted on loopback",
            Overrides(
                ("SEREINWHILE_ACCESS_TOKEN", Token),
                ("SEREINWHILE_TLS_CERT_PATH", "C:\\certs\\sereinwhile.pfx")),
            configuration =>
            {
                True(configuration.RequiresAuth);
                True(configuration.UsesHttps);
                Equal("https://127.0.0.1:5217", configuration.ListenUrl);
            });

        AccessControlChecks(Token);

        ExpectSuccess(
            "demo grant expiry and revoked seed have deterministic defaults",
            Overrides(
                ("SEREINWHILE_DEV_NO_AUTH", "1"),
                ("SEREINWHILE_BOOTSTRAP_SCENARIO", "demo")),
            configuration =>
            {
                Equal(
                    DateTimeOffset.Parse(
                        "2030-12-31T23:59:59Z",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal),
                    configuration.DemoGrantExpiry);
                False(configuration.IncludeRevokedDemoAgent);
            },
            addRoute: true);

        ExpectSuccess(
            "demo grant expiry and revoked seed are configurable",
            Overrides(
                ("SEREINWHILE_DEV_NO_AUTH", "1"),
                ("SEREINWHILE_BOOTSTRAP_SCENARIO", "demo"),
                ("SEREINWHILE_DEMO_GRANT_EXPIRY", "2031-01-01T00:00:00Z"),
                ("SEREINWHILE_DEMO_INCLUDE_REVOKED", "1")),
            configuration =>
            {
                Equal(
                    DateTimeOffset.Parse(
                        "2031-01-01T00:00:00Z",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal),
                    configuration.DemoGrantExpiry);
                True(configuration.IncludeRevokedDemoAgent);
            },
            addRoute: true);

        ExpectFailure(
            "demo bootstrap requires the explicit dev no-auth opt-in",
            Overrides(("SEREINWHILE_BOOTSTRAP_SCENARIO", "demo")),
            "SEREINWHILE_DEV_NO_AUTH=1");

        ExpectFailure(
            "an invalid demo grant expiry is rejected",
            Overrides(
                ("SEREINWHILE_DEMO_GRANT_EXPIRY", "not-a-date")),
            "ISO 8601");

        ExpectFailure(
            "an invalid revoked seed flag is rejected",
            Overrides(("SEREINWHILE_DEMO_INCLUDE_REVOKED", "2")),
            "0 or 1");

        Console.WriteLine(
            _failures == 0
                ? "SW-0032 host bind and bootstrap configuration checks passed."
                : $"SW-0032 host bind and bootstrap configuration checks failed: {_failures}.");
        return _failures == 0 ? 0 : 1;
    }

    private static void AccessControlChecks(string token)
    {
        try
        {
            var context = new DefaultHttpContext();
            False(HostAccessControl.IsAuthorized(context.Request, token));

            context.Request.Headers.Authorization = $"Bearer {token}";
            True(HostAccessControl.IsAuthorized(context.Request, token));

            context.Request.Headers.Authorization =
                $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"owner:{token}"))}";
            True(HostAccessControl.IsAuthorized(context.Request, token));

            context.Request.Headers.Authorization = "Bearer wrong-token";
            False(HostAccessControl.IsAuthorized(context.Request, token));

            context.Request.Headers.Authorization = "Basic not-base64!";
            False(HostAccessControl.IsAuthorized(context.Request, token));

            var sameOrigin = new DefaultHttpContext();
            sameOrigin.Request.Scheme = "https";
            sameOrigin.Request.Host = new HostString("sereinwhile.test:5217");
            sameOrigin.Request.Headers.Origin = "https://sereinwhile.test:5217";
            True(HostAccessControl.IsSameOrigin(sameOrigin.Request));

            sameOrigin.Request.Headers.Origin = "https://attacker.test:5217";
            False(HostAccessControl.IsSameOrigin(sameOrigin.Request));

            sameOrigin.Request.Headers.Origin = string.Empty;
            True(HostAccessControl.IsSameOrigin(sameOrigin.Request));

            sameOrigin.Request.Method = HttpMethods.Post;
            True(HostAccessControl.IsMutating(sameOrigin.Request));
            sameOrigin.Request.Method = HttpMethods.Get;
            False(HostAccessControl.IsMutating(sameOrigin.Request));

            Pass("token, Basic/Bearer, origin and mutating-method checks");
        }
        catch (Exception exception)
        {
            Fail("access control checks", exception.Message);
        }
    }

    private static void ExpectSuccess(
        string name,
        Dictionary<string, string?> overrides,
        Action<HostConfiguration> assert,
        bool addRoute = false)
    {
        WithEnvironment(overrides, addRoute, () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                assert(configuration);
                Pass(name);
            }
            catch (Exception exception)
            {
                Fail(name, exception.Message);
            }
        });
    }

    private static void ExpectFailure(
        string name,
        Dictionary<string, string?> overrides,
        string expectedFragment)
    {
        WithEnvironment(overrides, addRoute: false, () =>
        {
            try
            {
                _ = HostConfiguration.Load();
                Fail(name, "expected a configuration failure");
            }
            catch (InvalidOperationException exception)
            {
                if (!exception.Message.Contains(expectedFragment, StringComparison.Ordinal))
                {
                    Fail(
                        name,
                        $"message did not contain '{expectedFragment}': {exception.Message}");
                    return;
                }

                Pass(name);
            }
            catch (Exception exception)
            {
                Fail(name, $"unexpected exception type: {exception.GetType().Name}: {exception.Message}");
            }
        });
    }

    private static void WithEnvironment(
        Dictionary<string, string?> overrides,
        bool addRoute,
        Action action)
    {
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            foreach (string name in KnownEnvironmentVariables)
            {
                previous[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, null);
            }

            Environment.SetEnvironmentVariable("SEREINWHILE_OWNER_USER_ID", Owner);
            Environment.SetEnvironmentVariable("SEREINWHILE_DATABASE", Database);
            if (addRoute)
            {
                Environment.SetEnvironmentVariable("SEREINWHILE_PROVIDER", "synthetic");
                Environment.SetEnvironmentVariable("SEREINWHILE_MODEL", "synthetic-1");
                Environment.SetEnvironmentVariable("SEREINWHILE_SECRET_KEY_NAME", "SW0032_TEST_KEY");
                Environment.SetEnvironmentVariable(
                    "SEREINWHILE_ENDPOINT",
                    "http://127.0.0.1:1/v1/chat/completions");
                Environment.SetEnvironmentVariable(
                    "SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION",
                    "1000000");
                Environment.SetEnvironmentVariable(
                    "SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION",
                    "2000000");
            }

            foreach (KeyValuePair<string, string?> pair in overrides)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }

            action();
        }
        finally
        {
            foreach (KeyValuePair<string, string?> pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }

    private static Dictionary<string, string?> Overrides(
        params (string Name, string? Value)[] values)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach ((string name, string? value) in values)
        {
            result[name] = value;
        }

        return result;
    }

    private static void Equal<T>(T expected, T actual)
        where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"expected '{expected}', got '{actual}'");
        }
    }

    private static void True(bool value)
    {
        if (!value)
        {
            throw new InvalidOperationException("expected true, got false");
        }
    }

    private static void False(bool value)
    {
        if (value)
        {
            throw new InvalidOperationException("expected false, got true");
        }
    }

    private static void Pass(string name) =>
        Console.WriteLine($"PASS  {name}");

    private static void Fail(string name, string message)
    {
        _failures++;
        Console.WriteLine($"FAIL  {name}: {message}");
    }
}
