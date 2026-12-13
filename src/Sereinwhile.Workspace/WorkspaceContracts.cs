namespace Sereinwhile.Workspace;

public enum WorkspaceOperation
{
    Read = 0,
    Write,
    Execute,
}

public enum WorkspaceState
{
    Active = 0,
    Locked,
    Offline,
}

/// <summary>
/// The one workspace root and the local ACL prefixes. The runtime performs no
/// filesystem I/O; an adapter must resolve symlinks and reparse points before it
/// opens a file.
/// </summary>
public sealed record WorkspaceScope(
    string WorkspaceId,
    string RootPath,
    IReadOnlyList<string> AllowedRelativePrefixes,
    IReadOnlySet<WorkspaceOperation> AllowedOperations);

/// <summary>
/// A scoped, revocable grant. Prefixes and operations narrow the local ACL; they
/// never widen it.
/// </summary>
public sealed record WorkspaceGrant(
    Guid GrantId,
    string OwnerUserId,
    Guid AgentId,
    string WorkspaceId,
    IReadOnlyList<string> RelativePrefixes,
    IReadOnlySet<WorkspaceOperation> Operations,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    long Version);

public sealed record WorkspaceRequest(
    string OwnerUserId,
    Guid AgentId,
    WorkspaceOperation Operation,
    string RelativePath);

public enum WorkspaceDecision
{
    Allowed = 0,
    DeniedNoGrant,
    DeniedScope,
    DeniedExpired,
    DeniedRevoked,
    DeniedOperation,
    DeniedEscape,
    DeniedState,
    DeniedInvalid,
}

public sealed record WorkspaceAuthorization(
    WorkspaceDecision Decision,
    string? NormalizedPath,
    string Reason);
