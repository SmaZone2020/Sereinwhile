namespace Sereinwhile.Workspace;

/// <summary>
/// Deterministic local workspace authorization. It performs no file I/O; the
/// caller must still resolve symlinks/reparse points and open the file. A path
/// that leaves the workspace lexically is always denied.
/// </summary>
public sealed class WorkspaceRuntime
{
    private readonly WorkspaceScope _scope;
    private readonly string[] _scopePrefixes;

    public WorkspaceRuntime(WorkspaceScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (string.IsNullOrWhiteSpace(scope.WorkspaceId)
            || string.IsNullOrWhiteSpace(scope.RootPath)
            || scope.AllowedRelativePrefixes is null
            || scope.AllowedOperations is null
            || scope.AllowedOperations.Count == 0)
        {
            throw new ArgumentException("The workspace scope is invalid.", nameof(scope));
        }

        _scopePrefixes = NormalizePrefixes(scope.AllowedRelativePrefixes);
        _scope = scope;
    }

    public WorkspaceScope Scope => _scope;

    public WorkspaceState State { get; private set; } = WorkspaceState.Active;

    public void Lock() => State = WorkspaceState.Locked;

    public void Unlock()
    {
        if (State == WorkspaceState.Locked)
        {
            State = WorkspaceState.Active;
        }
    }

    public void GoOffline() => State = WorkspaceState.Offline;

    public void GoOnline()
    {
        if (State == WorkspaceState.Offline)
        {
            State = WorkspaceState.Active;
        }
    }

    public WorkspaceGrant Issue(
        Guid grantId,
        string ownerUserId,
        Guid agentId,
        IReadOnlyList<string> relativePrefixes,
        IReadOnlySet<WorkspaceOperation> operations,
        DateTimeOffset now,
        DateTimeOffset? expiresAt = null)
    {
        if (grantId == Guid.Empty
            || string.IsNullOrWhiteSpace(ownerUserId)
            || agentId == Guid.Empty
            || relativePrefixes is null
            || relativePrefixes.Count == 0
            || operations is null
            || operations.Count == 0
            || now == default)
        {
            throw new ArgumentException("The workspace grant is invalid.");
        }

        return new WorkspaceGrant(
            grantId,
            ownerUserId,
            agentId,
            _scope.WorkspaceId,
            NormalizePrefixes(relativePrefixes),
            new HashSet<WorkspaceOperation>(operations),
            now,
            expiresAt,
            RevokedAt: null,
            Version: 1);
    }

    public WorkspaceGrant Revoke(WorkspaceGrant grant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (now == default)
        {
            throw new ArgumentException("A revocation time is required.", nameof(now));
        }

        return grant.RevokedAt is not null
            ? grant
            : grant with { RevokedAt = now, Version = grant.Version + 1 };
    }

    public WorkspaceAuthorization Authorize(
        WorkspaceGrant? grant,
        WorkspaceRequest request,
        DateTimeOffset now)
    {
        string relativePath = string.Empty;
        string pathError = "invalid request";
        if (request is null
            || !IsIdentifier(request.OwnerUserId)
            || request.AgentId == Guid.Empty
            || now == default
            || !TryNormalizeRelative(request.RelativePath, out relativePath, out pathError))
        {
            return Denied(WorkspaceDecision.DeniedInvalid, pathError);
        }

        if (State != WorkspaceState.Active)
        {
            return Denied(WorkspaceDecision.DeniedState, State == WorkspaceState.Locked ? "workspace locked" : "workspace offline");
        }

        if (grant is null)
        {
            return Denied(WorkspaceDecision.DeniedNoGrant, "no grant");
        }

        if (grant.RevokedAt is not null)
        {
            return Denied(WorkspaceDecision.DeniedRevoked, "grant revoked");
        }

        if (grant.ExpiresAt is not null && now >= grant.ExpiresAt)
        {
            return Denied(WorkspaceDecision.DeniedExpired, "grant expired");
        }

        if (!string.Equals(grant.WorkspaceId, _scope.WorkspaceId, StringComparison.Ordinal)
            || !string.Equals(grant.OwnerUserId, request.OwnerUserId, StringComparison.Ordinal)
            || grant.AgentId != request.AgentId)
        {
            return Denied(WorkspaceDecision.DeniedScope, "grant does not match the owner, Agent or workspace");
        }

        if (!grant.Operations.Contains(request.Operation)
            || !_scope.AllowedOperations.Contains(request.Operation))
        {
            return Denied(WorkspaceDecision.DeniedOperation, "operation not granted");
        }

        if (grant.RelativePrefixes is null
            || grant.RelativePrefixes.Count == 0
            || !grant.RelativePrefixes.All(prefix => prefix.Length == 0 || TryNormalizeRelative(prefix, out _, out _)))
        {
            return Denied(WorkspaceDecision.DeniedEscape, "grant prefixes are invalid");
        }

        if (!PrefixesContain(grant.RelativePrefixes, relativePath)
            || !PrefixesContain(_scopePrefixes, relativePath))
        {
            return Denied(WorkspaceDecision.DeniedEscape, "path is outside the granted prefix");
        }

        return new WorkspaceAuthorization(WorkspaceDecision.Allowed, relativePath, "allowed");
    }

    private static WorkspaceAuthorization Denied(WorkspaceDecision decision, string reason) =>
        new(decision, null, reason);

    private static bool PrefixesContain(IReadOnlyList<string> prefixes, string relativePath)
    {
        foreach (string prefix in prefixes)
        {
            if (prefix.Length == 0
                || string.Equals(relativePath, prefix, StringComparison.OrdinalIgnoreCase)
                || relativePath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] NormalizePrefixes(IReadOnlyList<string> prefixes)
    {
        var normalized = new List<string>(prefixes.Count);
        foreach (string prefix in prefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                normalized.Add(string.Empty);
                continue;
            }

            if (!TryNormalizeRelative(prefix, out string value, out string reason))
            {
                throw new ArgumentException(reason, nameof(prefixes));
            }

            normalized.Add(value);
        }

        return normalized.ToArray();
    }

    public static bool TryNormalizeRelative(string? path, out string normalized, out string reason)
    {
        normalized = string.Empty;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1_024)
        {
            reason = "empty or oversized path";
            return false;
        }

        if (path.Any(char.IsControl))
        {
            reason = "control character in path";
            return false;
        }

        string replaced = path.Replace('\\', '/');
        if (replaced.StartsWith('/') || replaced.Contains(':', StringComparison.Ordinal))
        {
            reason = "absolute or alternate path";
            return false;
        }

        string[] segments = replaced.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0
                || segment is "." or ".."
                || segment.EndsWith(' ')
                || segment.EndsWith('.')
                || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || segment.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0)
            {
                reason = "invalid or escaping segment";
                return false;
            }
        }

        normalized = string.Join('/', segments);
        return true;
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
