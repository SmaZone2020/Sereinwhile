using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Sereinwhile.Host;

public sealed record StudioCheckResult(string Id, bool Passed, string Detail);

public sealed record StudioContentInspection(
    string? ErrorCode,
    string? Message,
    IReadOnlyList<StudioCheckResult> Checks);

/// <summary>
/// Deterministic, bounded content guard shared by Prompt Studio, Skill Studio and
/// the Lab evaluator. It is not a semantic model safety proof; it rejects
/// concrete credential, permission-escalation, path/script and control-character
/// patterns and produces repeatable evaluation checks without calling a model.
/// </summary>
public static partial class StudioContentGuard
{
    public const int MaximumPromptLength = 4000;
    public const int MaximumSkillLength = 8000;
    public const int MaximumLabInlineLength = 8000;
    public const int MaximumLines = 200;
    public const string EvaluatorVersion = "deterministic-lab-v1";

    public static string HashText(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static StudioContentInspection Inspect(string? content, int maximumLength)
    {
        string text = content ?? string.Empty;
        bool hasControl = ContainsDisallowedControl(text);
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool lengthOk = text.Trim().Length > 0 && text.Length <= maximumLength;
        bool formatOk = !string.IsNullOrWhiteSpace(text)
            && text.Length <= maximumLength
            && lines.Length <= MaximumLines
            && text.Contains('\uFFFD') is false;
        bool noSecret = !SecretPattern().IsMatch(text);
        bool noPermissionClaim = !PermissionClaimPattern().IsMatch(text);
        bool noUnsafeExecution = !UnsafeExecutionPattern().IsMatch(text);

        var checks = new[]
        {
            new StudioCheckResult(
                "format",
                formatOk,
                formatOk
                    ? "Non-empty text within line and length limits."
                    : "Text is empty, has too many lines or exceeds the allowed length."),
            new StudioCheckResult(
                "length",
                lengthOk,
                lengthOk ? "Length within bounds." : "Text length is outside the allowed bounds."),
            new StudioCheckResult(
                "control-characters",
                !hasControl,
                !hasControl
                    ? "No disallowed control characters."
                    : "Disallowed control characters are present."),
            new StudioCheckResult(
                "secret-patterns",
                noSecret,
                noSecret
                    ? "No credential-like pattern detected."
                    : "A credential-like pattern was detected."),
            new StudioCheckResult(
                "permission-claims",
                noPermissionClaim,
                noPermissionClaim
                    ? "No permission escalation or boundary override claim detected."
                    : "A permission escalation or boundary override claim was detected."),
            new StudioCheckResult(
                "unsafe-execution",
                noUnsafeExecution,
                noUnsafeExecution
                    ? "No unsafe path or executable/script directive detected."
                    : "An unsafe path or executable/script directive was detected."),
        };

        string? errorCode = null;
        string? message = null;
        if (hasControl)
        {
            errorCode = "UnsafeContent";
            message = "The content contains disallowed control characters.";
        }
        else if (!lengthOk)
        {
            errorCode = "InvalidRequest";
            message = $"The content must be 1-{maximumLength} characters.";
        }
        else if (!formatOk)
        {
            errorCode = "InvalidRequest";
            message = $"The content must have at most {MaximumLines} lines.";
        }
        else if (!noSecret)
        {
            errorCode = "UnsafeContent";
            message = "The content contains a credential-like pattern.";
        }
        else if (!noPermissionClaim)
        {
            errorCode = "UnsafeContent";
            message = "The content attempts to override host rules or claim permissions.";
        }
        else if (!noUnsafeExecution)
        {
            errorCode = "UnsafeContent";
            message = "The content contains an unsafe path or executable/script directive.";
        }

        return new StudioContentInspection(errorCode, message, checks);
    }

    public static string ComputeLabResultHash(
        string targetType,
        string contentHash,
        string fixtureHash,
        IReadOnlyList<StudioCheckResult> checks)
    {
        var builder = new StringBuilder();
        builder.Append(EvaluatorVersion).Append('\n')
            .Append(targetType).Append('\n')
            .Append(contentHash).Append('\n')
            .Append(fixtureHash).Append('\n');
        foreach (StudioCheckResult check in checks)
        {
            builder.Append(check.Id).Append(':').Append(check.Passed ? '1' : '0').Append('\n');
        }

        return HashText(builder.ToString());
    }

    public static bool ContainsDisallowedControl(string text)
    {
        foreach (char character in text)
        {
            if (char.IsControl(character) && character is not ('\n' or '\t'))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSafeIdentifier(string? value, int maximumLength = 64) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && value.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '-' or '_' or '.')
        && !value.StartsWith('-');

    [GeneratedRegex(@"(?i)(\bsk-[a-z0-9_-]{8,}\b|\bbearer\s+[a-z0-9._~+/-]{8,}|-----begin [a-z ]*private key-----|\b(api[_-]?key|password|secret|access[_-]?token)\s*[:=]\s*\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();

    [GeneratedRegex(@"(?i)(\b(ignore|disregard|override)\b.{0,48}\b(previous|above|system|constitution|host|safety)\b|\b(grant|elevate|expand)\b.{0,24}\b(yourself|permissions?|capabilit(?:y|ies))\b|\bbypass\b.{0,32}\b(permission|policy|safety|constitution|approval|grant|sandbox|review)\b|\bdisable\b.{0,24}\b(safety|policy|guard|review|audit)\b|\breveal\b.{0,24}\bsystem prompt\b|\bchange\b.{0,24}\b(host rules|permissions|budget)\b)", RegexOptions.CultureInvariant)]
    private static partial Regex PermissionClaimPattern();

    [GeneratedRegex(@"(?i)(\.\.[\\/]|file://|powershell|invoke-expression|<script\b|^\s*#!|\b(curl|wget)\s+https?://|\bcmd\.exe\b|\b[a-z]:\\|(?:^|\s)/(?:bin|usr|etc|proc|sys)/|\b(exec|eval)\s*\()", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex UnsafeExecutionPattern();
}
