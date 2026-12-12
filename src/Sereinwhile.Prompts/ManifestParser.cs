using System.Globalization;
using System.Text.RegularExpressions;

namespace Sereinwhile.Prompts;

// Strict parser for the manifest YAML subset used by the prompt library. It accepts
// only the known keys, rejects duplicate/missing/unknown keys, and validates every
// value (id, version, English-only runtime, locale, variables and LF-normalized
// sha256 shape) before returning a PromptManifest.
internal static class ManifestParser
{
    private static readonly string[] RequiredKeys =
    {
        "id", "version", "layer", "runtime", "translation", "locale",
        "translationLocale", "variables", "status", "sha256", "outputMode", "outputSchema",
    };

    private static readonly string[] OptionalKeys = { "scope" };

    private static readonly Regex IdPattern = new("^[a-z][a-z0-9._-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new("^[0-9]+\\.[0-9]+\\.[0-9]+([-+][0-9A-Za-z.-]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex LayerPattern = new("^[a-z][a-z0-9-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StatusPattern = new("^[a-z][a-z0-9_-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VariablePattern = new("^[a-z][a-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static PromptManifest Parse(string text, string moduleDirectory)
    {
        if (text is null)
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' is null.");
        }

        var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
        List<string>? variables = null;

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        bool inList = false;
        int lineNumber = 0;

        foreach (string raw in lines)
        {
            lineNumber++;

            if (raw.IndexOf('\t') >= 0)
            {
                throw ManifestError(moduleDirectory, lineNumber, "tab characters are not allowed.");
            }

            string line = raw.TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (!inList)
                {
                    throw ManifestError(moduleDirectory, lineNumber, "list item appears outside the 'variables' list.");
                }

                string item = line.Substring(2).Trim();
                if (item.Length == 0)
                {
                    throw ManifestError(moduleDirectory, lineNumber, "empty list item.");
                }

                if (!VariablePattern.IsMatch(item))
                {
                    throw ManifestError(moduleDirectory, lineNumber, $"invalid variable name '{item}'.");
                }

                if (variables is not null && variables.Contains(item))
                {
                    throw ManifestError(moduleDirectory, lineNumber, $"duplicate variable '{item}'.");
                }

                variables ??= new List<string>();
                variables.Add(item);
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                throw ManifestError(moduleDirectory, lineNumber, "expected 'key: value'.");
            }

            string key = line.Substring(0, colon).TrimEnd();
            string value = line.Substring(colon + 1).TrimStart();

            if (!IsKnownKey(key))
            {
                throw ManifestError(moduleDirectory, lineNumber, $"unknown key '{key}'.");
            }

            bool duplicate = string.Equals(key, "variables", StringComparison.Ordinal) ? variables is not null : scalars.ContainsKey(key);
            if (duplicate)
            {
                throw ManifestError(moduleDirectory, lineNumber, $"duplicate key '{key}'.");
            }

            inList = false;

            if (string.Equals(key, "variables", StringComparison.Ordinal))
            {
                if (value.Length == 0)
                {
                    variables = new List<string>();
                    inList = true;
                }
                else if (string.Equals(value, "[]", StringComparison.Ordinal))
                {
                    variables = new List<string>();
                }
                else
                {
                    throw ManifestError(moduleDirectory, lineNumber, "'variables' must be a list.");
                }

                continue;
            }

            if (value.Length == 0)
            {
                throw ManifestError(moduleDirectory, lineNumber, $"key '{key}' cannot hold an empty value.");
            }

            scalars[key] = value;
        }

        foreach (string required in RequiredKeys)
        {
            if (!string.Equals(required, "variables", StringComparison.Ordinal) && !scalars.ContainsKey(required))
            {
                throw new InvalidDataException($"Manifest in '{moduleDirectory}' is missing required key '{required}'.");
            }
        }

        if (variables is null)
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' is missing required key 'variables'.");
        }

        return Build(scalars, variables, moduleDirectory);
    }

    private static PromptManifest Build(Dictionary<string, string> scalars, List<string> variables, string moduleDirectory)
    {
        string id = scalars["id"];
        string version = scalars["version"];
        string layer = scalars["layer"];
        string runtime = scalars["runtime"];
        string translation = scalars["translation"];
        string locale = scalars["locale"];
        string translationLocale = scalars["translationLocale"];
        string status = scalars["status"];
        string sha256 = scalars["sha256"];
        string outputMode = scalars["outputMode"];
        string outputSchemaRaw = scalars["outputSchema"];
        string? outputSchema = string.Equals(outputSchemaRaw, "null", StringComparison.Ordinal) ? null : outputSchemaRaw;
        string? scope = scalars.GetValueOrDefault("scope");

        if (!IdPattern.IsMatch(id))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid id '{id}'.");
        }

        if (!VersionPattern.IsMatch(version))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid version '{version}'.");
        }

        if (!LayerPattern.IsMatch(layer))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid layer '{layer}'.");
        }

        if (!StatusPattern.IsMatch(status))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid status '{status}'.");
        }

        if (!Sha256Pattern.IsMatch(sha256))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid sha256 '{sha256}'.");
        }

        if (!string.Equals(runtime, TrustedCatalog.RuntimeFileName, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has non-English runtime '{runtime}'.");
        }

        if (!string.Equals(locale, "en", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has non-English locale '{locale}'.");
        }

        if (!string.Equals(translation, "prompt.zh-CN.md", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has unexpected translation '{translation}'.");
        }

        if (!string.Equals(translationLocale, "zh-CN", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has unexpected translationLocale '{translationLocale}'.");
        }

        bool structured = string.Equals(outputMode, "structured", StringComparison.Ordinal);
        bool instruction = string.Equals(outputMode, "instruction-layer", StringComparison.Ordinal);
        if (!structured && !instruction)
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' has invalid outputMode '{outputMode}'.");
        }

        if (structured)
        {
            if (!string.Equals(outputSchema, TrustedCatalog.SchemaFileName, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Manifest in '{moduleDirectory}' is structured but has outputSchema '{outputSchema ?? "null"}'.");
            }
        }
        else if (outputSchema is not null)
        {
            throw new InvalidDataException($"Manifest in '{moduleDirectory}' is instruction-layer but declares an output schema.");
        }

        return new PromptManifest(id, version, layer, scope, runtime, translation, locale,
            translationLocale, variables, status, sha256, outputMode, outputSchema);
    }

    private static bool IsKnownKey(string key)
    {
        foreach (string required in RequiredKeys)
        {
            if (string.Equals(key, required, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (string optional in OptionalKeys)
        {
            if (string.Equals(key, optional, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static InvalidDataException ManifestError(string moduleDirectory, int lineNumber, string message)
    {
        return new InvalidDataException($"Manifest in '{moduleDirectory}' line {lineNumber.ToString(CultureInfo.InvariantCulture)}: {message}");
    }
}
