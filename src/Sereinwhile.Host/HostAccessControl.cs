using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.Host;

/// <summary>
/// Single-owner access boundary for the optional remote profile. The caller can
/// use a Bearer token or the browser's native Basic-auth prompt; both carry the
/// same host-side token over TLS. Health checks remain open for the container.
/// </summary>
public static class HostAccessControl
{
    public static bool IsAuthorized(HttpRequest request, string accessToken)
    {
        string? header = request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return FixedEquals(header["Bearer ".Length..].Trim(), accessToken);
        }

        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            byte[] decoded = Convert.FromBase64String(header["Basic ".Length..].Trim());
            string value = Encoding.UTF8.GetString(decoded);
            int separator = value.IndexOf(':', StringComparison.Ordinal);
            return separator >= 0
                && FixedEquals(value[(separator + 1)..], accessToken);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool IsMutating(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        || HttpMethods.IsPut(request.Method)
        || HttpMethods.IsPatch(request.Method)
        || HttpMethods.IsDelete(request.Method);

    /// <summary>
    /// Rejects a browser request whose Origin names another authority. Non-browser
    /// clients usually omit Origin and are allowed; a cookie or ambient credential
    /// is not used by this Host.
    /// </summary>
    public static bool IsSameOrigin(HttpRequest request)
    {
        string? origin = request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        return Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
            && string.Equals(uri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static bool FixedEquals(string candidate, string expected)
    {
        byte[] left = Encoding.UTF8.GetBytes(candidate);
        byte[] right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }
}

/// <summary>
/// A tiny per-address limiter for failed authentication. It is process-local and
/// intentionally bounded; restarting the Host clears it. It does not rate-limit
/// successful traffic.
/// </summary>
public sealed class AuthFailureLimiter
{
    private const int MaxFailuresPerWindow = 20;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, WindowState> _state = new(StringComparer.Ordinal);

    public bool TryAcquire(string? address)
    {
        string key = string.IsNullOrWhiteSpace(address) ? "unknown" : address;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        WindowState state = _state.AddOrUpdate(
            key,
            _ => new WindowState(1, now),
            (_, existing) => existing.Start + Window <= now
                ? new WindowState(1, now)
                : existing with { Count = existing.Count + 1 });
        return state.Count <= MaxFailuresPerWindow;
    }

    private sealed record WindowState(int Count, DateTimeOffset Start);
}
