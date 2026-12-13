namespace Sereinwhile.WorldModel;

public sealed record WorldScope(string OwnerUserId, Guid AgentId, string ProjectId);

public enum ClaimStatus
{
    Active = 0,
    Superseded,
    Deleted,
}

public sealed record WorldSource(
    string Kind,
    string Reference,
    string ContentHash,
    DateTimeOffset ObservedAt);

public sealed record WorldClaim(
    Guid ClaimId,
    WorldScope Scope,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidUntil,
    WorldSource Source,
    ClaimStatus Status,
    IReadOnlyList<Guid> DerivedFrom,
    long Version,
    DateTimeOffset CreatedAt);

/// <summary>
/// A read-only file observation used as claim provenance. The path is relative
/// and must stay inside the project scope; the content hash is the evidence.
/// </summary>
public sealed record WorldFileEvent(
    Guid EventId,
    WorldScope Scope,
    string RelativePath,
    string Kind,
    string ContentHash,
    DateTimeOffset ObservedAt,
    DateTimeOffset? ValidUntil);

public enum WorldError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Conflict,
    Duplicate,
}

public sealed record WorldResult(
    WorldError Error,
    WorldClaim? Claim = null,
    WorldClaim? Conflict = null,
    string? Detail = null,
    int Affected = 0);
