using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Sereinwhile.Tools;

/// <summary>
/// Loads only explicitly catalogued skill directories whose exact SKILL.md bytes
/// match a reviewed SHA-256 pin. A skill is text plus metadata; this loader never
/// executes a script, follows a link or grants a permission. The caller remains
/// responsible for tool approval and capability grants.
/// </summary>
public sealed partial class ReviewedSkillLoader
{
    private const string SkillFileName = "SKILL.md";
    private const int MaxSkillBytes = 262_144;
    private const int MaxDescriptionLength = 500;
    private const int MaxScriptEntries = 1_024;
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);
    private static readonly string[] ScriptExtensions =
    [
        ".ps1", ".psm1", ".sh", ".bash", ".zsh", ".bat", ".cmd",
        ".py", ".js", ".mjs", ".cjs", ".ts", ".exe", ".dll",
    ];
    private static readonly char[] PathSeparators =
    [
        Path.DirectorySeparatorChar,
        Path.AltDirectorySeparatorChar,
    ];

    private readonly string _root;
    private readonly string _rootPrefix;

    public ReviewedSkillLoader(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new ArgumentException("An existing skill root is required.", nameof(root));
        }

        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _rootPrefix = Path.EndsInDirectorySeparator(_root)
            ? _root
            : _root + Path.DirectorySeparatorChar;
    }

    public IReadOnlyList<SkillLoadResult> LoadAll(IReadOnlyList<SkillCatalogEntry> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var results = new List<SkillLoadResult>(catalog.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (SkillCatalogEntry entry in catalog)
        {
            if (string.IsNullOrWhiteSpace(entry.Name)
                || !SkillName().IsMatch(entry.Name)
                || string.IsNullOrWhiteSpace(entry.RelativeDirectory)
                || string.IsNullOrWhiteSpace(entry.Sha256)
                || !Sha256Hex().IsMatch(entry.Sha256))
            {
                results.Add(SkillLoadResult.Rejected(SkillError.InvalidRequest, "invalid catalog entry"));
                continue;
            }

            if (!names.Add(entry.Name))
            {
                results.Add(SkillLoadResult.Rejected(SkillError.Duplicate, "duplicate skill name"));
                continue;
            }

            results.Add(LoadOne(entry));
        }

        return results;
    }

    private SkillLoadResult LoadOne(SkillCatalogEntry entry)
    {
        string? directory = ResolveDirectory(entry.RelativeDirectory);
        if (directory is null)
        {
            return SkillLoadResult.Rejected(SkillError.UnsafePath, "the skill directory is not safely under the root");
        }

        string skillPath = Path.Combine(directory, SkillFileName);
        if (HasReparsePoint(skillPath) || !File.Exists(skillPath))
        {
            return SkillLoadResult.Rejected(SkillError.NotFound, "the skill file is missing or is a link");
        }

        byte[] bytes;
        try
        {
            var info = new FileInfo(skillPath);
            if (info.Length > MaxSkillBytes)
            {
                return SkillLoadResult.Rejected(SkillError.TooLarge, "the skill file exceeds the size limit");
            }

            bytes = File.ReadAllBytes(skillPath);
        }
        catch (IOException)
        {
            return SkillLoadResult.Rejected(SkillError.NotFound, "the skill file could not be read");
        }
        catch (UnauthorizedAccessException)
        {
            return SkillLoadResult.Rejected(SkillError.NotFound, "the skill file could not be read");
        }

        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return SkillLoadResult.Rejected(SkillError.HashMismatch, "the skill file does not match the reviewed hash");
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return SkillLoadResult.Rejected(SkillError.InvalidManifest, "the skill file is not valid UTF-8");
        }

        if (!TryParse(text, out string? name, out string? description, out string? body))
        {
            return SkillLoadResult.Rejected(SkillError.InvalidManifest, "the skill frontmatter is invalid");
        }

        if (!string.Equals(name, entry.Name, StringComparison.Ordinal))
        {
            return SkillLoadResult.Rejected(SkillError.InvalidManifest, "the skill name does not match the catalog");
        }

        return SkillLoadResult.Loaded(
            new ReviewedSkill(name, description, body, hash, HasScripts(directory)));
    }

    private string? ResolveDirectory(string relativeDirectory)
    {
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(_root, relativeDirectory));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }

        bool withinRoot = string.Equals(full, _root, StringComparison.Ordinal)
            || full.StartsWith(_rootPrefix, StringComparison.Ordinal);
        if (!withinRoot || !Directory.Exists(full))
        {
            return null;
        }

        if (HasReparsePoint(_root))
        {
            return null;
        }

        string current = _root;
        foreach (string segment in Path.GetRelativePath(_root, full)
                     .Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (HasReparsePoint(current))
            {
                return null;
            }
        }

        return full;
    }

    private static bool HasScripts(string directory)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 4,
            };

            int count = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", options))
            {
                count++;
                if (count > MaxScriptEntries)
                {
                    return true;
                }

                string extension = Path.GetExtension(file);
                if (ScriptExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }

        return false;
    }

    private static bool TryParse(
        string text,
        out string name,
        out string description,
        out string body)
    {
        name = "";
        description = "";
        body = "";

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        if (lines.Length < 3 || !string.Equals(lines[0].TrimEnd(), "---", StringComparison.Ordinal))
        {
            return false;
        }

        int end = -1;
        for (int index = 1; index < lines.Length; index++)
        {
            if (string.Equals(lines[index].TrimEnd(), "---", StringComparison.Ordinal))
            {
                end = index;
                break;
            }
        }

        if (end < 0)
        {
            return false;
        }

        for (int index = 1; index < end; index++)
        {
            string line = lines[index];
            int separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            string key = line[..separator].Trim();
            string value = Unquote(line[(separator + 1)..].Trim());
            if (string.Equals(key, "name", StringComparison.Ordinal))
            {
                name = value;
            }
            else if (string.Equals(key, "description", StringComparison.Ordinal))
            {
                description = value;
            }
        }

        body = string.Join("\n", lines[(end + 1)..]).Trim();
        return !string.IsNullOrWhiteSpace(name)
            && !string.IsNullOrWhiteSpace(description)
            && description.Length <= MaxDescriptionLength
            && !string.IsNullOrWhiteSpace(body);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    private static bool HasReparsePoint(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SkillName();

    [GeneratedRegex("^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Hex();
}
