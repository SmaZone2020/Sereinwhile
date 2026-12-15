using System.Text.Json;
using Sereinwhile.Host;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;

namespace Sereinwhile.Contracts.SW0057;

internal static class Program
{
    private const string Owner = "owner-sw0057-unit";
    private const string Database =
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=1;Command Timeout=1";
    private const string Endpoint = "http://127.0.0.1:1/v1/chat/completions";
    private const string SecretKeyName = "SEREINWHILE_SW0057_UNIT_KEY";
    private const string SecretValue = "sw0057-unit-secret-sentinel";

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
        "SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE",
        "SEREINWHILE_RATE_LIMIT_TOOL_PER_MINUTE",
        "SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE",
        "SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE",
        SecretKeyName,
    ];

    private static int _failures;

    private static async Task<int> Main()
    {
        RateLimiterChecks();
        AuthLimiterChecks();
        ConfigurationChecks();
        AuditCursorChecks();
        await ReadinessChecksAsync();
        Console.WriteLine(
            _failures == 0
                ? "SW-0057 operations unit checks passed."
                : $"SW-0057 operations unit checks failed: {_failures}.");
        return _failures == 0 ? 0 : 1;
    }

    private static void RateLimiterChecks()
    {
        try
        {
            var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
            var limiter = new HostRateLimiter(
                new HostRateLimitOptions(
                    ChatSendPerMinute: 2,
                    ToolExecutionPerMinute: 1,
                    ManagementMutationPerMinute: 2,
                    RadarTopicWritePerMinute: 1),
                clock);
            True(limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.1").Allowed, "chat first allowed");
            True(limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.1").Allowed, "chat second allowed");
            HostRateLimitDecision chatDenied = limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.1");
            False(chatDenied.Allowed, "chat third denied");
            True(chatDenied.RetryAfter > TimeSpan.Zero && chatDenied.RetryAfter <= TimeSpan.FromMinutes(1),
                "chat denial carries bounded retry-after");
            True(limiter.Acquire(HostRateLimiter.ToolExecution, "127.0.0.1").Allowed,
                "tool class is independent from chat");
            HostRateLimitDecision toolDenied = limiter.Acquire(HostRateLimiter.ToolExecution, "127.0.0.1");
            False(toolDenied.Allowed, "tool second denied");
            True(limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.2").Allowed,
                "rate limits are scoped by client address");
            True(limiter.Acquire(HostRateLimiter.ManagementMutation, "127.0.0.1").Allowed,
                "management first allowed");
            True(limiter.Acquire(HostRateLimiter.ManagementMutation, "127.0.0.1").Allowed,
                "management second allowed");
            False(limiter.Acquire(HostRateLimiter.ManagementMutation, "127.0.0.1").Allowed,
                "management third denied");
            True(limiter.Acquire(HostRateLimiter.RadarTopicWrite, "127.0.0.1").Allowed,
                "radar first allowed");
            False(limiter.Acquire(HostRateLimiter.RadarTopicWrite, "127.0.0.1").Allowed,
                "radar second denied");

            clock.Advance(TimeSpan.FromSeconds(30));
            HostRateLimitDecision halfway = limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.1");
            False(halfway.Allowed, "window still blocks halfway");
            True(halfway.RetryAfter <= TimeSpan.FromSeconds(30), "retry-after shrinks with virtual clock");
            clock.Advance(TimeSpan.FromSeconds(31));
            True(limiter.Acquire(HostRateLimiter.ChatSend, "127.0.0.1").Allowed,
                "window resets after one minute");
            Pass("route rate limiter windows, per-class independence and virtual-clock reset");
        }
        catch (Exception exception)
        {
            Fail("rate limiter", exception.Message);
        }
    }

    private static void AuthLimiterChecks()
    {
        try
        {
            var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
            var limiter = new AuthFailureLimiter(2, TimeSpan.FromMinutes(1), clock);
            True(limiter.TryAcquire("127.0.0.1"), "auth first failure allowed");
            True(limiter.TryAcquire("127.0.0.1"), "auth second failure allowed");
            True(limiter.IsBlocked("127.0.0.1"), "auth blocked after threshold");
            True(limiter.RetryAfter("127.0.0.1") > TimeSpan.Zero, "auth retry-after reported");
            clock.Advance(TimeSpan.FromMinutes(2));
            False(limiter.IsBlocked("127.0.0.1"), "auth limiter resets with virtual clock");
            Pass("auth failure limiter uses virtual clock and reports retry-after");
        }
        catch (Exception exception)
        {
            Fail("auth limiter", exception.Message);
        }
    }

    private static void ConfigurationChecks()
    {
        WithEnvironment(extra: [], () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                Equal(60, configuration.ChatRateLimitPerMinute, "default chat limit");
                Equal(30, configuration.ToolRateLimitPerMinute, "default tool limit");
                Equal(60, configuration.ManagementRateLimitPerMinute, "default management limit");
                Equal(60, configuration.RadarRateLimitPerMinute, "default radar limit");
                Pass("rate limit configuration defaults are bounded");
            }
            catch (Exception exception)
            {
                Fail("default rate limit configuration", exception.Message);
            }
        });

        WithEnvironment(extra: [("SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE", "0")], () =>
        {
            try
            {
                HostConfiguration.Load();
                throw new InvalidOperationException("invalid rate limit was accepted");
            }
            catch (InvalidOperationException exception)
                when (exception.Message.Contains("SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE", StringComparison.Ordinal))
            {
                Pass("invalid rate limit environment is rejected");
            }
            catch (Exception exception)
            {
                Fail("invalid rate limit configuration", exception.Message);
            }
        });
    }

    private static void AuditCursorChecks()
    {
        try
        {
            True(HostAuditStore.IsValidCategory("management"), "management audit category accepted");
            False(HostAuditStore.IsValidCategory("prompt"), "unknown audit category rejected");
            False(HostAuditStore.IsValidCategory(null), "null audit category rejected");
            True(HostAuditStore.TryParseCursor("639000000000000000:audit-1", out _, out string? id),
                "valid cursor parsed");
            Equal("audit-1", id ?? string.Empty, "cursor id parsed");
            False(HostAuditStore.TryParseCursor("not-a-cursor", out _, out _), "malformed cursor rejected");
            False(HostAuditStore.TryParseCursor("0:audit-1", out _, out _), "zero-tick cursor rejected");
            Pass("host audit category and cursor validation");
        }
        catch (Exception exception)
        {
            Fail("audit cursor", exception.Message);
        }
    }

    private static async Task ReadinessChecksAsync()
    {
        await WithEnvironmentAsync(extra: [], async () =>
        {
            try
            {
                HostConfiguration configuration = HostConfiguration.Load();
                ReadinessDto readiness = await HostReadinessEvaluator.EvaluateAsync(
                    configuration,
                    new EnvironmentProviderSecretResolver());
                Equal(HostReadinessEvaluator.Unavailable, readiness.Status, "unreachable database is unavailable");
                False(readiness.Checks.Database, "unreachable database detected");
                False(readiness.Checks.Migrations, "unreachable migrations detected");
                False(readiness.Checks.Outbox, "unreachable outbox detected");
                True(readiness.Checks.ProviderReady, "provider route ready is still reported");
                False(readiness.Checks.Loops.DreamingEnabled, "loop flags default off");
                string json = JsonSerializer.Serialize(readiness);
                False(json.Contains(SecretValue, StringComparison.Ordinal), "readiness hides secret value");
                False(json.Contains(SecretKeyName, StringComparison.Ordinal), "readiness hides key name");
                False(json.Contains(Endpoint, StringComparison.Ordinal), "readiness hides endpoint");
                False(json.Contains("Password=", StringComparison.Ordinal), "readiness hides connection details");
                Pass("readiness evaluation reports unavailable dependencies without secrets");
            }
            catch (Exception exception)
            {
                Fail("readiness evaluation", exception.Message);
            }
        });
    }

    private static void WithEnvironment(
        (string Name, string Value)[] extra,
        Action action)
    {
        var previous = SaveEnvironment();
        try
        {
            ApplyEnvironment(extra);
            action();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static async Task WithEnvironmentAsync(
        (string Name, string Value)[] extra,
        Func<Task> action)
    {
        var previous = SaveEnvironment();
        try
        {
            ApplyEnvironment(extra);
            await action();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static Dictionary<string, string?> SaveEnvironment()
    {
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (string name in KnownEnvironment)
        {
            previous[name] = Environment.GetEnvironmentVariable(name);
        }

        return previous;
    }

    private static void ApplyEnvironment((string Name, string Value)[] extra)
    {
        foreach (string name in KnownEnvironment)
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        Environment.SetEnvironmentVariable("SEREINWHILE_OWNER_USER_ID", Owner);
        Environment.SetEnvironmentVariable("SEREINWHILE_DATABASE", Database);
        Environment.SetEnvironmentVariable("SEREINWHILE_PROVIDER", "synthetic");
        Environment.SetEnvironmentVariable("SEREINWHILE_MODEL", "fixture-model");
        Environment.SetEnvironmentVariable("SEREINWHILE_SECRET_KEY_NAME", SecretKeyName);
        Environment.SetEnvironmentVariable("SEREINWHILE_ENDPOINT", Endpoint);
        Environment.SetEnvironmentVariable("SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION", "1000000");
        Environment.SetEnvironmentVariable("SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION", "2000000");
        Environment.SetEnvironmentVariable(SecretKeyName, SecretValue);
        foreach ((string name, string value) in extra)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static void RestoreEnvironment(Dictionary<string, string?> previous)
    {
        foreach (KeyValuePair<string, string?> pair in previous)
        {
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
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

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }
}
