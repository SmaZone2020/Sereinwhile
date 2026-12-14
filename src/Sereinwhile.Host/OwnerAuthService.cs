using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Sereinwhile.Persistence;

namespace Sereinwhile.Host;

public enum OwnerAuthError
{
    None = 0,
    InvalidRequest,
    SetupDisabled,
    AuthDisabled,
    SetupAlreadyCompleted,
    InvalidSetupCode,
    OwnerNotConfigured,
    InvalidCredentials,
    StoreFailure,
}

public enum SetupCodeResult
{
    Consumed = 0,
    Invalid,
    Expired,
    AlreadyConsumed,
    Locked,
}

/// <summary>
/// Ephemeral one-time setup code state. The code lives only in Host memory, is
/// consumed once, expires after a bounded lifetime and locks after a bounded
/// number of failed attempts. A restart of a Host that still needs setup issues
/// a fresh code.
/// </summary>
public sealed class SetupCodeChallenge
{
    private readonly object _gate = new();
    private readonly string _code;
    private readonly DateTimeOffset _expiresAt;
    private readonly int _maximumAttempts;
    private int _failedAttempts;
    private bool _consumed;

    private SetupCodeChallenge(
        string code,
        DateTimeOffset expiresAt,
        int maximumAttempts)
    {
        _code = code;
        _expiresAt = expiresAt;
        _maximumAttempts = maximumAttempts;
    }

    public string Code => _code;

    public DateTimeOffset ExpiresAt => _expiresAt;

    public static SetupCodeChallenge Create(
        TimeProvider timeProvider,
        TimeSpan? lifetime = null,
        int maximumAttempts = HostAuthDefaults.SetupCodeMaximumAttempts)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        TimeSpan actualLifetime = lifetime ?? HostAuthDefaults.SetupCodeLifetime;
        if (actualLifetime <= TimeSpan.Zero || maximumAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return new SetupCodeChallenge(
            code,
            timeProvider.GetUtcNow() + actualLifetime,
            maximumAttempts);
    }

    public bool IsAvailable(DateTimeOffset now)
    {
        lock (_gate)
        {
            return !_consumed && _failedAttempts < _maximumAttempts && now < _expiresAt;
        }
    }

    public SetupCodeResult TryConsume(string? candidate, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_consumed)
            {
                return SetupCodeResult.AlreadyConsumed;
            }

            if (_failedAttempts >= _maximumAttempts)
            {
                return SetupCodeResult.Locked;
            }

            if (now >= _expiresAt)
            {
                return SetupCodeResult.Expired;
            }

            string normalized = (candidate ?? string.Empty).Trim().ToUpperInvariant();
            if (!FixedEquals(normalized, _code))
            {
                _failedAttempts++;
                return _failedAttempts >= _maximumAttempts
                    ? SetupCodeResult.Locked
                    : SetupCodeResult.Invalid;
            }

            _consumed = true;
            return SetupCodeResult.Consumed;
        }
    }

    private static bool FixedEquals(string candidate, string expected)
    {
        byte[] left = Encoding.UTF8.GetBytes(candidate);
        byte[] right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}

public static class HostAuthDefaults
{
    public const string SessionCookieName = "sereinwhile_session";
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan SetupCodeLifetime = TimeSpan.FromMinutes(15);
    public const int SetupCodeMaximumAttempts = 5;
}

public sealed record OwnerSetupCompletion(
    OwnerAuthError Error,
    string? SessionToken,
    DateTimeOffset ExpiresAt);

public sealed record OwnerLoginCompletion(
    OwnerAuthError Error,
    string? SessionToken,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Single-owner authentication service: owner credential creation/exchange,
/// login/logout and hashed session validation. It never logs or returns a
/// credential or session token other than the one newly issued to the caller.
/// </summary>
public sealed class OwnerAuthService
{
    private readonly string _ownerUserId;
    private readonly OwnerAuthStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly SetupCodeChallenge? _setupChallenge;

    public OwnerAuthService(
        string ownerUserId,
        OwnerAuthStore store,
        TimeProvider timeProvider,
        bool devNoAuth,
        SetupCodeChallenge? setupChallenge)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerUserId);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _ownerUserId = ownerUserId;
        _store = store;
        _timeProvider = timeProvider;
        DevNoAuth = devNoAuth;
        _setupChallenge = setupChallenge;
    }

    public bool DevNoAuth { get; }

    public SetupCodeChallenge? SetupChallenge => _setupChallenge;

    public Task<bool> IsOwnerConfiguredAsync(CancellationToken cancellationToken = default) =>
        _store.HasCredentialAsync(_ownerUserId, cancellationToken);

    public async Task<OwnerSetupCompletion> CompleteSetupAsync(
        string? setupCode,
        string? credential,
        CancellationToken cancellationToken = default)
    {
        if (DevNoAuth)
        {
            return Failure(OwnerAuthError.SetupDisabled);
        }

        if (!OwnerCredentialRules.IsValid(credential))
        {
            return Failure(OwnerAuthError.InvalidRequest);
        }

        if (_setupChallenge is null)
        {
            return Failure(OwnerAuthError.InvalidSetupCode);
        }

        try
        {
            if (await _store.HasCredentialAsync(_ownerUserId, cancellationToken).ConfigureAwait(false))
            {
                return Failure(OwnerAuthError.SetupAlreadyCompleted);
            }

            SetupCodeResult codeResult = _setupChallenge.TryConsume(
                setupCode,
                _timeProvider.GetUtcNow());
            if (codeResult != SetupCodeResult.Consumed)
            {
                return Failure(OwnerAuthError.InvalidSetupCode);
            }

            string hash = OwnerCredentialHasher.Hash(credential!);
            bool created = await _store.TryCreateCredentialAsync(
                _ownerUserId,
                hash,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            if (!created)
            {
                return Failure(OwnerAuthError.SetupAlreadyCompleted);
            }

            return await CreateSessionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            return Failure(OwnerAuthError.StoreFailure);
        }
    }

    public async Task<OwnerLoginCompletion> LoginAsync(
        string? credential,
        CancellationToken cancellationToken = default)
    {
        if (DevNoAuth)
        {
            return new OwnerLoginCompletion(OwnerAuthError.AuthDisabled, null, default);
        }

        if (!OwnerCredentialRules.IsValid(credential))
        {
            return new OwnerLoginCompletion(OwnerAuthError.InvalidRequest, null, default);
        }

        try
        {
            string? hash = await _store.ReadCredentialHashAsync(_ownerUserId, cancellationToken)
                .ConfigureAwait(false);
            if (hash is null)
            {
                return new OwnerLoginCompletion(OwnerAuthError.OwnerNotConfigured, null, default);
            }

            if (!OwnerCredentialHasher.Verify(credential!, hash))
            {
                return new OwnerLoginCompletion(OwnerAuthError.InvalidCredentials, null, default);
            }

            OwnerSetupCompletion session = await CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            return new OwnerLoginCompletion(session.Error, session.SessionToken, session.ExpiresAt);
        }
        catch (DbException)
        {
            return new OwnerLoginCompletion(OwnerAuthError.StoreFailure, null, default);
        }
    }

    public async Task<bool> ValidateSessionAsync(
        string? token,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 512)
        {
            return false;
        }

        return await _store.IsSessionValidAsync(
            HashToken(token),
            _ownerUserId,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task LogoutAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 512)
        {
            return;
        }

        await _store.DeleteSessionAsync(HashToken(token), cancellationToken).ConfigureAwait(false);
    }

    public string? ReadSessionCookie(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Cookies[HostAuthDefaults.SessionCookieName];
    }

    public void SetSessionCookie(
        HttpResponse response,
        string token,
        DateTimeOffset expiresAt,
        bool secure)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrEmpty(token);
        response.Cookies.Append(
            HostAuthDefaults.SessionCookieName,
            token,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = secure,
                Path = "/",
                Expires = expiresAt,
                IsEssential = true,
            });
    }

    public void ClearSessionCookie(HttpResponse response, bool secure)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Cookies.Delete(
            HostAuthDefaults.SessionCookieName,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = secure,
                Path = "/",
            });
    }

    private async Task<OwnerSetupCompletion> CreateSessionAsync(CancellationToken cancellationToken)
    {
        string token = CreateOpaqueToken();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset expiresAt = now + HostAuthDefaults.SessionLifetime;
        await _store.DeleteExpiredSessionsAsync(now, cancellationToken).ConfigureAwait(false);
        await _store.CreateSessionAsync(
            HashToken(token),
            _ownerUserId,
            now,
            expiresAt,
            cancellationToken).ConfigureAwait(false);
        return new OwnerSetupCompletion(OwnerAuthError.None, token, expiresAt);
    }

    private static OwnerSetupCompletion Failure(OwnerAuthError error) =>
        new(error, null, default);

    private static string CreateOpaqueToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
