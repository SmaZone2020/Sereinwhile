using System.Data.Common;
using Microsoft.AspNetCore.Http;

namespace Sereinwhile.Host;

/// <summary>
/// Owner authentication boundary for the product profile. Static assets and the
/// minimal public setup/auth endpoints stay reachable so the setup UI can load;
/// every other API route requires an owner session cookie or the optional
/// decision-B access token. Mutating API requests are rejected when their Origin
/// names another authority.
/// </summary>
internal static class HostAuthMiddleware
{
    public const string AuthMethodItemKey = "Sereinwhile.AuthMethod";

    public static async Task InvokeAsync(
        HttpContext context,
        RequestDelegate next,
        HostConfiguration configuration,
        OwnerAuthService authService,
        AuthFailureLimiter limiter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(authService);
        ArgumentNullException.ThrowIfNull(limiter);

        string path = context.Request.Path.Value ?? "/";
        bool isApi = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, "/api", StringComparison.OrdinalIgnoreCase);
        if (isApi
            && HostAccessControl.IsMutating(context.Request)
            && !HostAccessControl.IsSameOrigin(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new ApiError("OriginRejected", "The request origin is not allowed.")).ConfigureAwait(false);
            return;
        }

        if (!isApi)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (string.Equals(path, "/api/health", StringComparison.Ordinal)
            || (string.Equals(path, "/api/readiness", StringComparison.Ordinal)
                && HttpMethods.IsGet(context.Request.Method))
            || (string.Equals(path, "/api/setup/status", StringComparison.Ordinal)
                && HttpMethods.IsGet(context.Request.Method))
            || (string.Equals(path, "/api/auth/login", StringComparison.Ordinal)
                && HttpMethods.IsPost(context.Request.Method))
            || (string.Equals(path, "/api/setup/complete", StringComparison.Ordinal)
                && HttpMethods.IsPost(context.Request.Method)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        bool tokenAuthorized = configuration.AccessToken is not null
            && HostAccessControl.IsAuthorized(context.Request, configuration.AccessToken);
        if (tokenAuthorized)
        {
            context.Items[AuthMethodItemKey] = "access-token";
            await next(context).ConfigureAwait(false);
            return;
        }

        string? sessionToken = authService.ReadSessionCookie(context.Request);
        if (!string.IsNullOrEmpty(sessionToken))
        {
            bool valid;
            try
            {
                valid = await authService
                    .ValidateSessionAsync(sessionToken, context.RequestAborted)
                    .ConfigureAwait(false);
            }
            catch (DbException)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(
                    new ApiError("StoreFailure", "The owner session store is unavailable.")).ConfigureAwait(false);
                return;
            }

            if (valid)
            {
                context.Items[AuthMethodItemKey] = "session";
                await next(context).ConfigureAwait(false);
                return;
            }
        }

        string? address = context.Connection.RemoteIpAddress?.ToString();
        if (!limiter.TryAcquire(address))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = Math.Max(
                1,
                (int)Math.Ceiling(limiter.RetryAfter(address).TotalSeconds)).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            await context.Response.WriteAsJsonAsync(
                new ApiError("TooManyRequests", "Too many failed authentication attempts.")).ConfigureAwait(false);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (configuration.AccessToken is not null)
        {
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"Sereinwhile\", charset=\"UTF-8\"";
        }

        await context.Response.WriteAsJsonAsync(
            new ApiError("Unauthorized", "Owner authentication is required.")).ConfigureAwait(false);
    }
}
