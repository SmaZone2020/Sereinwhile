using System.Globalization;

namespace Sereinwhile.Host;

public sealed record HostRateLimitOptions(
    int ChatSendPerMinute,
    int ToolExecutionPerMinute,
    int ManagementMutationPerMinute,
    int RadarTopicWritePerMinute)
{
    public static HostRateLimitOptions FromConfiguration(HostConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new HostRateLimitOptions(
            configuration.ChatRateLimitPerMinute,
            configuration.ToolRateLimitPerMinute,
            configuration.ManagementRateLimitPerMinute,
            configuration.RadarRateLimitPerMinute);
    }
}

public sealed record HostRateLimitDecision(bool Allowed, TimeSpan RetryAfter);

/// <summary>
/// Bounded in-process fixed-window rate limiter for sensitive API classes. It
/// is a singleton service with an injected clock so tests can use a virtual
/// clock. Restarting the Host clears the windows.
/// </summary>
public sealed class HostRateLimiter
{
    public const string ChatSend = "chat-send";
    public const string ToolExecution = "tool-execution";
    public const string ManagementMutation = "management-mutation";
    public const string RadarTopicWrite = "radar-topic-write";

    private const int MaximumKeys = 2_048;
    private readonly HostRateLimitOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _window = TimeSpan.FromMinutes(1);
    private readonly object _gate = new();
    private readonly Dictionary<string, WindowState> _windows = new(StringComparer.Ordinal);

    public HostRateLimiter(HostRateLimitOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _options = options;
        _timeProvider = timeProvider;
    }

    public HostRateLimitDecision Acquire(string routeClass, string? clientKey)
    {
        int limit = LimitFor(routeClass);
        string key = routeClass + "|" + (string.IsNullOrWhiteSpace(clientKey) ? "unknown" : clientKey);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_windows.Count >= MaximumKeys)
            {
                RemoveExpired(now);
            }

            if (!_windows.TryGetValue(key, out WindowState? state) || now >= state.Start + _window)
            {
                state = new WindowState(now, 0);
            }

            if (state.Count >= limit)
            {
                _windows[key] = state;
                TimeSpan retryAfter = state.Start + _window - now;
                return new HostRateLimitDecision(false, retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.Zero);
            }

            _windows[key] = new WindowState(state.Start, state.Count + 1);
            return new HostRateLimitDecision(true, TimeSpan.Zero);
        }
    }

    private int LimitFor(string routeClass) => routeClass switch
    {
        ChatSend => _options.ChatSendPerMinute,
        ToolExecution => _options.ToolExecutionPerMinute,
        ManagementMutation => _options.ManagementMutationPerMinute,
        RadarTopicWrite => _options.RadarTopicWritePerMinute,
        _ => throw new ArgumentOutOfRangeException(nameof(routeClass), "Unknown rate-limit class."),
    };

    private void RemoveExpired(DateTimeOffset now)
    {
        var expired = _windows
            .Where(pair => now >= pair.Value.Start + _window)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (string key in expired)
        {
            _windows.Remove(key);
        }

        if (_windows.Count >= MaximumKeys)
        {
            _windows.Clear();
        }
    }

    private sealed record WindowState(DateTimeOffset Start, int Count);
}

internal static class HostRateLimitHttp
{
    public static IResult? Check(HttpContext context, HostRateLimiter limiter, string routeClass)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(limiter);
        HostRateLimitDecision decision = limiter.Acquire(
            routeClass,
            context.Connection.RemoteIpAddress?.ToString());
        if (decision.Allowed)
        {
            return null;
        }

        int seconds = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Results.Json(
            new ApiError("TooManyRequests", "Too many requests for this route; try again later."),
            statusCode: StatusCodes.Status429TooManyRequests);
    }
}
