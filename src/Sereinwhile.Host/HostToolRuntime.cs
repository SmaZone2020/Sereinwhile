using System.Text.Json;
using System.Text.Json.Serialization;
using Sereinwhile.Tools;

namespace Sereinwhile.Host;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HostMcpServerConfig(
    string Id,
    string Command,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string>? Arguments = null,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    int? RequestTimeoutSeconds = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HostMcpConfigFile(IReadOnlyList<HostMcpServerConfig> Servers);

public sealed record HostMcpToolDescriptor(string ToolName, string ServerId, string RawName);

/// <summary>
/// Loads the host-owned allowlisted MCP server configuration once at startup.
/// Configuration files are never returned, logged or exposed to the browser; a
/// malformed file or duplicate effective tool name fails closed at startup.
/// </summary>
public sealed class HostMcpRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, (string RawName, McpServerOptions Options)> _tools = new(StringComparer.Ordinal);

    public HostMcpRegistry(HostConfiguration configuration)
    {
        if (configuration.McpConfigFile is null)
        {
            return;
        }

        string path = Path.GetFullPath(configuration.McpConfigFile);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException("The configured MCP config file does not exist.");
        }

        var info = new FileInfo(path);
        if (info.Length > 262_144)
        {
            throw new InvalidOperationException("The configured MCP config file is too large.");
        }

        HostMcpConfigFile? file;
        try
        {
            file = JsonSerializer.Deserialize<HostMcpConfigFile>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The configured MCP config file is invalid.");
        }

        if (file?.Servers is null || file.Servers.Count > 8)
        {
            throw new InvalidOperationException("The configured MCP config file is invalid.");
        }

        var serverIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (HostMcpServerConfig server in file.Servers)
        {
            ValidateServer(server);
            if (!serverIds.Add(server.Id))
            {
                throw new InvalidOperationException("MCP server ids must be unique.");
            }

            var options = new McpServerOptions(
                server.Command,
                server.AllowedTools.ToArray(),
                server.Arguments?.ToArray(),
                server.WorkingDirectory,
                server.EnvironmentVariables?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                RequestTimeout: TimeSpan.FromSeconds(server.RequestTimeoutSeconds ?? 20));
            foreach (string rawName in server.AllowedTools)
            {
                string effective = EffectiveToolName(server.Id, rawName);
                if (!_tools.TryAdd(effective, (rawName, options)))
                {
                    throw new InvalidOperationException("MCP effective tool names must be unique.");
                }
            }
        }
    }

    public IReadOnlyList<HostMcpToolDescriptor> ListTools() =>
        _tools
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new HostMcpToolDescriptor(pair.Key, pair.Key[..pair.Key.IndexOf(':', StringComparison.Ordinal)], pair.Value.RawName))
            .ToArray();

    public bool Contains(string? effectiveToolName) =>
        effectiveToolName is not null && _tools.ContainsKey(effectiveToolName);

    public bool TryResolve(
        string effectiveToolName,
        out string rawName,
        out McpServerOptions options)
    {
        if (_tools.TryGetValue(effectiveToolName, out (string RawName, McpServerOptions Options) entry))
        {
            rawName = entry.RawName;
            options = entry.Options;
            return true;
        }

        rawName = string.Empty;
        options = null!;
        return false;
    }

    public static string EffectiveToolName(string serverId, string rawName) => $"{serverId}:{rawName}";

    private static void ValidateServer(HostMcpServerConfig server)
    {
        if (server is null
            || !IsServerId(server.Id)
            || string.IsNullOrWhiteSpace(server.Command)
            || server.Command.Length > 1_024
            || server.Command.Contains('\r')
            || server.Command.Contains('\n')
            || server.AllowedTools is null
            || server.AllowedTools.Count is 0 or > 64
            || server.AllowedTools.Any(name => !IsValidToolName(name))
            || (server.Arguments is not null
                && (server.Arguments.Count > 32
                    || server.Arguments.Any(argument => argument is null || argument.Length > 1_024 || argument.Any(char.IsControl))))
            || (server.WorkingDirectory is not null
                && (server.WorkingDirectory.Length == 0
                    || server.WorkingDirectory.Length > 512
                    || server.WorkingDirectory.Any(char.IsControl)))
            || (server.EnvironmentVariables is not null
                && (server.EnvironmentVariables.Count > 32
                    || server.EnvironmentVariables.Any(pair =>
                        !IsEnvironmentName(pair.Key)
                        || pair.Value is null
                        || pair.Value.Length > 2_048
                        || pair.Value.Any(character => character == '\0'))))
            || server.RequestTimeoutSeconds is < 1 or > 120)
        {
            throw new InvalidOperationException("The configured MCP server entry is invalid.");
        }
    }

    private static bool IsServerId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 32
        && value.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-')
        && !value.StartsWith('-');

    private static bool IsValidToolName(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

    private static bool IsEnvironmentName(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && (char.IsAsciiLetter(value[0]) || value[0] == '_')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}

/// <summary>
/// Loads a host-owned reviewed skill catalog through the SW-0019 pin checker.
/// Skills are metadata/text only; bundled scripts are flagged, never executed.
/// </summary>
public sealed class HostSkillCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, ReviewedSkill> _skills = new(StringComparer.Ordinal);

    public HostSkillCatalog(HostConfiguration configuration)
    {
        if (configuration.SkillsRoot is null || configuration.SkillsCatalogFile is null)
        {
            return;
        }

        string root = Path.GetFullPath(configuration.SkillsRoot);
        string catalogPath = Path.GetFullPath(configuration.SkillsCatalogFile);
        if (!Directory.Exists(root) || !File.Exists(catalogPath))
        {
            throw new InvalidOperationException("The configured skills root or catalog file does not exist.");
        }

        var info = new FileInfo(catalogPath);
        if (info.Length > 262_144)
        {
            throw new InvalidOperationException("The configured skills catalog file is too large.");
        }

        IReadOnlyList<SkillCatalogEntry>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<IReadOnlyList<SkillCatalogEntry>>(
                File.ReadAllText(catalogPath),
                JsonOptions);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The configured skills catalog file is invalid.");
        }

        if (entries is null || entries.Count > 128)
        {
            throw new InvalidOperationException("The configured skills catalog file is invalid.");
        }

        var loader = new ReviewedSkillLoader(root);
        foreach (SkillLoadResult result in loader.LoadAll(entries))
        {
            if (result.Error == SkillError.None && result.Skill is not null)
            {
                _skills[result.Skill.Name] = result.Skill;
            }
        }
    }

    public IReadOnlyList<ReviewedSkill> List() =>
        _skills.Values.OrderBy(skill => skill.Name, StringComparer.Ordinal).ToArray();

    public ReviewedSkill? Get(string name) =>
        _skills.TryGetValue(name, out ReviewedSkill? skill) ? skill : null;
}
