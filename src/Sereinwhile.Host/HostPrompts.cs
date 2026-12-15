using Sereinwhile.Prompts;

namespace Sereinwhile.Host;

/// <summary>
/// Loads the reviewed English prompt catalog once at startup. An explicitly
/// configured root must be valid and hash-verified; otherwise the Host looks
/// for a local prompts directory and degrades to stored profile/chat data only.
/// </summary>
public sealed class HostPrompts
{
    public const string ConstitutionId = "core.constitution";
    public const string DefaultPersonaId = "profile.lvy-ma";
    public const string DefaultPersonaName = "Lvy Ma";

    private const string DefaultRuntimeConstraints =
        "Single-owner local Host; no autonomous external actions or background activity are active unless explicitly enabled; model access requires an active grant and hard budget.";
    private const string DefaultPolicySummary =
        "Chat completions use the configured model route, pre-approved capability grant and hard user-interaction budget.";
    private const string DefaultBudgetSummary =
        "The Host enforces the Agent's user-interaction hard budget; never claim spending or actions that were not observed.";

    private readonly IReadOnlyDictionary<string, PromptTemplate> _templates;

    private HostPrompts(IReadOnlyDictionary<string, PromptTemplate> templates)
    {
        _templates = templates;
    }

    public bool IsAvailable => _templates.Count > 0;

    public PromptTemplate? DefaultPersona =>
        _templates.TryGetValue(DefaultPersonaId, out PromptTemplate? template) ? template : null;

    public IReadOnlyList<PromptTemplate> ListTemplates() =>
        _templates.Values
            .OrderBy(template => template.Id, StringComparer.Ordinal)
            .ToArray();

    public static HostPrompts Load(string? configuredRoot, string contentRoot)
    {
        if (configuredRoot is not null)
        {
            string path = Path.IsPathRooted(configuredRoot)
                ? configuredRoot
                : Path.Combine(contentRoot, configuredRoot);
            if (!Directory.Exists(path))
            {
                throw new InvalidOperationException("The configured prompt catalog root does not exist.");
            }

            try
            {
                return new HostPrompts(PromptCatalog.Load(path));
            }
            catch (Exception exception) when (exception is InvalidDataException
                or IOException
                or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("The configured prompt catalog is invalid.", exception);
            }
        }

        // The reviewer root is the directory containing the fixed prompts/ tree.
        var candidates = new[] { contentRoot, Environment.CurrentDirectory };
        foreach (string candidate in candidates)
        {
            if (!Directory.Exists(Path.Combine(candidate, "prompts")))
            {
                continue;
            }

            try
            {
                return new HostPrompts(PromptCatalog.Load(candidate));
            }
            catch (Exception exception) when (exception is InvalidDataException
                or IOException
                or UnauthorizedAccessException)
            {
                // Local fallback: a missing or stale catalog must not expose a
                // partial template; continue without default prompts.
            }
        }

        return new HostPrompts(new Dictionary<string, PromptTemplate>(StringComparer.Ordinal));
    }

    public string BuildConstitution(string identity)
    {
        if (!_templates.TryGetValue(ConstitutionId, out PromptTemplate? template))
        {
            return string.Empty;
        }

        return template.Text
            .Replace("{{identity}}", identity, StringComparison.Ordinal)
            .Replace("{{runtime_constraints}}", DefaultRuntimeConstraints, StringComparison.Ordinal)
            .Replace("{{policy_summary}}", DefaultPolicySummary, StringComparison.Ordinal)
            .Replace("{{budget}}", DefaultBudgetSummary, StringComparison.Ordinal);
    }
}
