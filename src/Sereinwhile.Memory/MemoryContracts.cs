namespace Sereinwhile.Memory;

/// <summary>
/// Memory lifecycle. Superseded facts remain for provenance; Deleted facts are
/// excluded from recall and propagated to derived facts.
/// </summary>
public enum MemoryStatus
{
    Active = 0,
    Superseded = 1,
    Deleted = 2,
}

/// <summary>
/// Provenance for one memory fact. The reference is a short identifier, not a
/// private document body or credential.
/// </summary>
public sealed record MemorySource(
    string SourceId,
    string Kind,
    string Reference,
    DateTimeOffset ObservedAt,
    double Confidence);

/// <summary>
/// A candidate fact before it is stored. MemoryId is supplied by the caller so
/// writes and derived links are deterministic.
/// </summary>
public sealed record MemoryCandidate(
    Guid MemoryId,
    string OwnerUserId,
    Guid AgentId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidUntil,
    MemorySource Source,
    IReadOnlyList<Guid>? DerivedFrom = null);

/// <summary>
/// One stored fact with its validity interval, provenance and lifecycle.
/// </summary>
public sealed record MemoryFact(
    Guid MemoryId,
    string OwnerUserId,
    Guid AgentId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidUntil,
    MemorySource Source,
    MemoryStatus Status,
    DateTimeOffset? ExcludedUntil,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<Guid> DerivedFrom);

public enum MemoryError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Duplicate,
    Conflict,
}

public sealed record MemoryWriteResult(
    MemoryError Error,
    MemoryFact? Fact,
    MemoryFact? Conflict);

public sealed record MemoryActionResult(
    MemoryError Error,
    int Affected = 0);

/// <summary>
/// In-memory deterministic memory boundary. It is not durable and is not wired
/// to the Host or model provider yet.
/// </summary>
public interface IMemoryStore
{
    ValueTask<MemoryWriteResult> RememberAsync(
        MemoryCandidate candidate,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<MemoryFact>> RecallAsync(
        string ownerUserId,
        Guid agentId,
        DateTimeOffset at,
        string? subject,
        string? predicate,
        CancellationToken cancellationToken);

    ValueTask<MemoryActionResult> ExcludeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset until,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    ValueTask<MemoryActionResult> DeleteAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    ValueTask<MemoryActionResult> SupersedeAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    ValueTask<MemoryFact?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid memoryId,
        CancellationToken cancellationToken);

    /// <summary>
    /// All facts in the scope, including expired/superseded/deleted ones, for
    /// Dreaming and audit. Callers must filter lifecycle/time themselves.
    /// </summary>
    ValueTask<IReadOnlyList<MemoryFact>> ListAllAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken);
}
