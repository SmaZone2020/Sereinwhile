using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Sereinwhile.Prompts;

// Validates a loaded English prompt body: LF-normalized SHA-256 must match the
// manifest, and the {{placeholder}} set must exactly match the manifest variables.
internal static class PromptValidator
{
    private static readonly Regex PlaceholderPattern = new("\\{\\{([^{}]*)\\}\\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VariableNamePattern = new("^[a-z][a-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static void Validate(string text, PromptManifest manifest, string moduleLabel)
    {
        if (text is null)
        {
            throw new InvalidDataException($"Prompt text for '{moduleLabel}' is null.");
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string computed = Convert.ToHexString(hash);
        if (!string.Equals(computed, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Prompt hash mismatch for '{moduleLabel}': expected {manifest.Sha256}, computed {computed.ToLowerInvariant()}.");
        }

        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in PlaceholderPattern.Matches(normalized))
        {
            string name = match.Groups[1].Value;
            if (!VariableNamePattern.IsMatch(name))
            {
                throw new InvalidDataException($"Invalid placeholder '{{{{{name}}}}}' in '{moduleLabel}'.");
            }

            placeholders.Add(name);
        }

        string leftover = PlaceholderPattern.Replace(normalized, string.Empty);
        if (leftover.Contains("{{", StringComparison.Ordinal) || leftover.Contains("}}", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unbalanced placeholder braces in '{moduleLabel}'.");
        }

        var declared = new HashSet<string>(manifest.Variables, StringComparer.Ordinal);
        foreach (string name in placeholders)
        {
            if (!declared.Contains(name))
            {
                throw new InvalidDataException($"Undeclared placeholder variable '{name}' in '{moduleLabel}'.");
            }
        }

        foreach (string name in declared)
        {
            if (!placeholders.Contains(name))
            {
                throw new InvalidDataException($"Declared variable '{name}' is not used in '{moduleLabel}'.");
            }
        }
    }
}
