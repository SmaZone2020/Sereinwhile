using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Sereinwhile.Host;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;

namespace Sereinwhile.Contracts.SW0055;

internal static class Program
{
    private const string Owner = "owner-sw0055-unit";
    private const string Database =
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused";
    private const string Endpoint = "http://127.0.0.1:1/v1/chat/completions";
    private const string SecretKeyName = "SEREINWHILE_SW0055_UNIT_KEY";
    private const string SecretValue = "sw0055-unit-secret-sentinel";

    private static readonly string[] KnownEnvironment =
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
        "SEREINWHILE_PROVIDER",
        "SEREINWHILE_MODEL",
        "SEREINWHILE_SECRET_KEY_NAME",
        "SEREINWHILE_ENDPOINT",
        "SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION",
        "SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION",
        SecretKeyName,
    ];

    private static int _failures;

    private static int Main()
    {
        CredentialChecks();
        SetupCodeChecks();
        ProviderDiagnosticsChecks();
        LimiterChecks();
        CookieChecks();
        Console.WriteLine(
            _failures == 0
                ? "SW-0055 onboarding unit checks passed."
                : $"SW-0055 onboarding unit checks failed: {_failures}.");
        return _failures == 0 ? 0 : 1;
    }

    private static void CredentialChecks()
    {
        const string credential = "owner-passphrase-sw0055-unit";
        try
        {
            True(OwnerCredentialRules.IsValid(credential), "valid credential accepted");
            False(OwnerCredentialRules.IsValid("short"), "short credential rejected");
            False(OwnerCredentialRules.IsValid($" {credential}"), "leading space rejected");
            False(OwnerCredentialRules.IsValid($"{credential}\n"), "control character rejected");

            string hash = OwnerCredentialHasher.Hash(credential);
            True(hash.StartsWith("pbkdf2-sha256$600000$", StringComparison.Ordinal), "PBKDF2-SHA256 encoded hash");
            False(hash.Contains(credential, StringComparison.Ordinal), "hash does not contain plaintext");
            True(OwnerCredentialHasher.Verify(credential, hash), "correct credential verifies");
            False(OwnerCredentialHasher.Verify("owner-passphrase-sw0055-wrong", hash), "wrong credential rejected");
            False(OwnerCredentialHasher.Verify(credential, "not-a-hash"), "malformed hash rejected");
            False(
                OwnerCredentialHasher.Verify(
                    credential,
                    "pbkdf2-sha256$600000$***$***"),
                "invalid base64 hash rejected");
            True(
                !string.Equals(hash, OwnerCredentialHasher.Hash(credential), StringComparison.Ordinal),
                "random salt produces distinct encodings");
            Pass("PBKDF2-SHA256 credential hashing and verification");
        }
        catch (Exception exception)
        {
            Fail("credential hashing", exception.Message);
        }
    }

    private static void SetupCodeChecks()
    {
        try
        {
            var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
            SetupCodeChallenge challenge = SetupCodeChallenge.Create(clock);
            True(challenge.Code.Length == 32, "setup code has 32 hex characters");
            True(challenge.Code.All(Uri.IsHexDigit), "setup code is hex");
            True(challenge.IsAvailable(clock.GetUtcNow()), "fresh setup code is available");

            var attempts = SetupCodeChallenge.Create(clock, maximumAttempts: 3);
            Equal(SetupCodeResult.Invalid, attempts.TryConsume("NOT-THE-CODE", clock.GetUtcNow()), "first wrong attempt");
            Equal(SetupCodeResult.Invalid, attempts.TryConsume("NOT-THE-CODE", clock.GetUtcNow()), "second wrong attempt");
            Equal(SetupCodeResult.Locked, attempts.TryConsume("NOT-THE-CODE", clock.GetUtcNow()), "third wrong attempt locks");
            Equal(SetupCodeResult.Locked, attempts.TryConsume(attempts.Code, clock.GetUtcNow()), "locked code rejects correct value");
            False(attempts.IsAvailable(clock.GetUtcNow()), "locked code is unavailable");

            SetupCodeChallenge expiring = SetupCodeChallenge.Create(clock, lifetime: TimeSpan.FromMinutes(5));
            Equal(
                SetupCodeResult.Expired,
                expiring.TryConsume(expiring.Code, clock.GetUtcNow().AddMinutes(6)),
                "expired setup code rejected");

            SetupCodeChallenge singleUse = SetupCodeChallenge.Create(clock);
            Equal(SetupCodeResult.Consumed, singleUse.TryConsume(singleUse.Code, clock.GetUtcNow()), "correct code consumed");
            Equal(
                SetupCodeResult.AlreadyConsumed,
                singleUse.TryConsume(singleUse.Code, clock.GetUtcNow()),
                "consumed setup code cannot be reused");
            False(singleUse.IsAvailable(clock.GetUtcNow()), "consumed setup code is unavailable");
            Pass("one-time setup code expiry, attempt limit and single-use checks");
        }
        catch (Exception exception)
        {
            Fail("setup code challenge", exception.Message);
        }
    }

    private static void ProviderDiagnosticsChecks()
    {
        WithEnvironment(route: false, secret: false, () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(
                    configuration,
                    new EnvironmentProviderSecretResolver());
                False(readiness.Configured, "missing route is not configured");
                False(readiness.RouteValid, "missing route is not valid");
                False(readiness.SecretAvailable, "missing route has no secret");
                False(readiness.Ready, "missing route is not ready");
                Equal(HostProviderDiagnostics.NotConfiguredKey, readiness.GuidanceKey, "missing route guidance key");
                Pass("provider diagnostics report a missing route without a provider call");
            }
            catch (Exception exception)
            {
                Fail("missing route diagnostics", exception.Message);
            }
        });

        WithEnvironment(route: true, secret: false, () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(
                    configuration,
                    new EnvironmentProviderSecretResolver());
                True(readiness.Configured, "configured route present");
                True(readiness.RouteValid, "configured route valid");
                False(readiness.SecretAvailable, "missing secret detected");
                False(readiness.Ready, "route with missing secret is not ready");
                Equal(HostProviderDiagnostics.SecretMissingKey, readiness.GuidanceKey, "missing secret guidance key");
                string json = JsonSerializer.Serialize(readiness);
                False(json.Contains(Endpoint, StringComparison.Ordinal), "diagnostics hide endpoint");
                False(json.Contains(SecretKeyName, StringComparison.Ordinal), "diagnostics hide key name");
                Pass("provider diagnostics detect a missing host credential without exposing route details");
            }
            catch (Exception exception)
            {
                Fail("missing secret diagnostics", exception.Message);
            }
        });

        WithEnvironment(route: true, secret: true, () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                ProviderReadiness readiness = HostProviderDiagnostics.Evaluate(
                    configuration,
                    new EnvironmentProviderSecretResolver());
                True(readiness.Ready, "route and secret are ready");
                Equal(HostProviderDiagnostics.ReadyKey, readiness.GuidanceKey, "ready guidance key");
                string json = JsonSerializer.Serialize(readiness);
                False(json.Contains(SecretValue, StringComparison.Ordinal), "diagnostics hide secret value");
                False(json.Contains(Endpoint, StringComparison.Ordinal), "ready diagnostics hide endpoint");
                False(json.Contains(SecretKeyName, StringComparison.Ordinal), "ready diagnostics hide key name");
                Pass("provider readiness never exposes a secret, key name or endpoint");
            }
            catch (Exception exception)
            {
                Fail("ready diagnostics", exception.Message);
            }
        });
    }

    private static void LimiterChecks()
    {
        try
        {
            var limiter = new AuthFailureLimiter(2, TimeSpan.FromMinutes(1));
            False(limiter.IsBlocked("127.0.0.1"), "fresh limiter allows attempts");
            True(limiter.TryAcquire("127.0.0.1"), "first failure allowed");
            True(limiter.TryAcquire("127.0.0.1"), "second failure allowed");
            True(limiter.IsBlocked("127.0.0.1"), "limiter blocks after threshold");
            False(limiter.IsBlocked("127.0.0.2"), "limiter is scoped by address");
            Pass("failed-login limiter threshold and per-address scope");
        }
        catch (Exception exception)
        {
            Fail("auth failure limiter", exception.Message);
        }
    }

    private static void CookieChecks()
    {
        try
        {
            var service = new OwnerAuthService(
                Owner,
                new OwnerAuthStore(Database),
                TimeProvider.System,
                devNoAuth: false,
                setupChallenge: null);
            var secureContext = new DefaultHttpContext();
            DateTimeOffset expires = DateTimeOffset.UtcNow.AddDays(7);
            service.SetSessionCookie(secureContext.Response, "session-token-fixture", expires, secure: true);
            string secureHeader = secureContext.Response.Headers.SetCookie.ToString();
            True(secureHeader.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase), "cookie HttpOnly");
            True(secureHeader.Contains("SameSite=Strict", StringComparison.OrdinalIgnoreCase), "cookie SameSite");
            True(secureHeader.Contains("Secure", StringComparison.OrdinalIgnoreCase), "cookie Secure on HTTPS");

            var httpContext = new DefaultHttpContext();
            service.SetSessionCookie(httpContext.Response, "session-token-fixture", expires, secure: false);
            string httpHeader = httpContext.Response.Headers.SetCookie.ToString();
            False(httpHeader.Contains("Secure", StringComparison.OrdinalIgnoreCase), "cookie not Secure on HTTP");
            Pass("owner session cookie attributes follow HTTPS transport policy");
        }
        catch (Exception exception)
        {
            Fail("session cookie attributes", exception.Message);
        }
    }

    private static void WithEnvironment(bool route, bool secret, Action action)
    {
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            foreach (string name in KnownEnvironment)
            {
                previous[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, null);
            }

            Environment.SetEnvironmentVariable("SEREINWHILE_OWNER_USER_ID", Owner);
            Environment.SetEnvironmentVariable("SEREINWHILE_DATABASE", Database);
            if (route)
            {
                Environment.SetEnvironmentVariable("SEREINWHILE_PROVIDER", "synthetic");
                Environment.SetEnvironmentVariable("SEREINWHILE_MODEL", "fixture-model");
                Environment.SetEnvironmentVariable("SEREINWHILE_SECRET_KEY_NAME", SecretKeyName);
                Environment.SetEnvironmentVariable("SEREINWHILE_ENDPOINT", Endpoint);
                Environment.SetEnvironmentVariable("SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION", "1000000");
                Environment.SetEnvironmentVariable("SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION", "2000000");
            }

            if (secret)
            {
                Environment.SetEnvironmentVariable(SecretKeyName, SecretValue);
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

    private static void Pass(string name) => Console.WriteLine($"PASS  {name}");

    private static void Fail(string name, string message)
    {
        _failures++;
        Console.WriteLine($"FAIL  {name}: {message}");
    }

    private static void True(bool value, string message)
    {
        if (!value)
        {
            throw new InvalidOperationException($"expected true: {message}");
        }
    }

    private static void False(bool value, string message)
    {
        if (value)
        {
            throw new InvalidOperationException($"expected false: {message}");
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
        where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected '{expected}', got '{actual}'");
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
