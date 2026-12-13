namespace Sereinwhile.Tools;

/// <summary>
/// Typed MCP outcomes. <see cref="None"/> is the only success value; tool calls
/// return the server's own <c>isError</c> flag separately from protocol errors.
/// </summary>
public enum McpError
{
    None = 0,
    InvalidRequest,
    NotInitialized,
    ProcessFailed,
    Transport,
    Timeout,
    Protocol,
    ServerError,
    ToolNotListed,
    TooLarge,
}

/// <summary>
/// Explicit MCP server configuration. The allowed tool list is required: the
/// client never exposes a tool the caller did not name in advance. Commands use
/// a process argument list, never a shell. The child environment is cleared and
/// only <see cref="EnvironmentVariables"/> is added.
/// </summary>
public sealed record McpServerOptions(
    string Command,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string>? Arguments = null,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    int MaxMessageBytes = 1_048_576,
    int MaxTools = 128,
    int MaxPages = 8,
    int MaxSchemaBytes = 32_768,
    int MaxArgumentsBytes = 65_536,
    TimeSpan? RequestTimeout = null)
{
    public TimeSpan EffectiveTimeout => RequestTimeout ?? TimeSpan.FromSeconds(30);
}

public sealed record McpServerInfo(string ProtocolVersion, string Name, string Version);

public sealed record McpTool(string Name, string Description, string InputSchemaJson);

public sealed record McpCallContent(string Type, string? Text);

/// <summary>
/// One tool result. <see cref="IsError"/> is the server-reported tool failure,
/// not a transport or protocol failure; those use <see cref="McpResult{T}"/>.
/// </summary>
public sealed record McpCallOutcome(IReadOnlyList<McpCallContent> Content, bool IsError);

public sealed record McpResult<T>(McpError Error, T? Value, string? Detail)
    where T : class;

internal interface IMcpTransport : IAsyncDisposable
{
    ValueTask SendAsync(string message, CancellationToken cancellationToken);

    ValueTask<string?> ReceiveAsync(CancellationToken cancellationToken);
}

internal sealed class McpTransportException(McpError error, string? detail = null) : Exception(detail)
{
    public McpError Error { get; } = error;
}

public enum SkillError
{
    None = 0,
    InvalidRequest,
    NotFound,
    TooLarge,
    InvalidManifest,
    HashMismatch,
    Duplicate,
    UnsafePath,
}

/// <summary>
/// A reviewed skill pin. The hash is the SHA-256 of the exact SKILL.md bytes
/// (lowercase hex). Only a matching pin makes the skill loadable.
/// </summary>
public sealed record SkillCatalogEntry(string Name, string RelativeDirectory, string Sha256);

public sealed record ReviewedSkill(
    string Name,
    string Description,
    string Body,
    string Sha256,
    bool HasScripts);

public sealed record SkillLoadResult(SkillError Error, ReviewedSkill? Skill, string? Detail)
{
    public static SkillLoadResult Loaded(ReviewedSkill skill) => new(SkillError.None, skill, null);

    public static SkillLoadResult Rejected(SkillError error, string detail) => new(error, null, detail);
}
