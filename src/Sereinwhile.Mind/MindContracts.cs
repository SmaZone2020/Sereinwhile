namespace Sereinwhile.Mind;

public sealed record MindScope(string OwnerUserId, Guid AgentId);

public sealed record MindSnapshot(
    MindScope Scope,
    IReadOnlyDictionary<string, string> Values,
    long Version,
    DateTimeOffset UpdatedAt);

public enum JournalVisibility
{
    Private = 0,
    Shared,
}

public sealed record JournalEntry(
    Guid EntryId,
    MindScope Scope,
    string Content,
    IReadOnlyList<string> Tags,
    JournalVisibility Visibility,
    DateTimeOffset CreatedAt);

public enum PromptStatus
{
    Draft = 0,
    Reviewed,
    Active,
    Superseded,
}

public sealed record PromptVersion(
    Guid PromptId,
    MindScope Scope,
    string Name,
    int Version,
    string Content,
    string ContentHash,
    PromptStatus Status,
    string CreatedBy,
    string? ReviewedBy,
    DateTimeOffset CreatedAt);

public sealed record DiffLine(string Kind, string Text);

public sealed record PromptDiff(
    string Name,
    int FromVersion,
    int ToVersion,
    IReadOnlyList<DiffLine> Lines);

public enum MindError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Conflict,
    NotReviewed,
    InvalidState,
}

public sealed record MindResult(
    MindError Error,
    MindSnapshot? Snapshot = null,
    JournalEntry? Journal = null,
    PromptVersion? Prompt = null,
    IReadOnlyList<PromptVersion>? Versions = null,
    PromptDiff? Diff = null,
    string? Detail = null);
