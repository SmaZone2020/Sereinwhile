namespace Sereinwhile.Prompts;

/// <summary>
/// One validated English runtime prompt template. Only reviewed catalog entries
/// are loaded; localized reference files are never read at runtime.
/// </summary>
public sealed record PromptTemplate(
    string Id,
    string Version,
    string Text,
    IReadOnlyList<string> Variables);

/// <summary>
/// Public, validated access to the reviewed prompt catalog. Loading validates
/// every manifest, SHA-256 digest, placeholder set and structured schema before
/// returning any template.
/// </summary>
public static class PromptCatalog
{
    public static IReadOnlyDictionary<string, PromptTemplate> Load(string root)
    {
        IReadOnlyList<PromptModule> modules = new PromptFileLoader(root).LoadAll();
        var result = new Dictionary<string, PromptTemplate>(modules.Count, StringComparer.Ordinal);
        foreach (PromptModule module in modules)
        {
            result.Add(
                module.Entry.Id,
                new PromptTemplate(
                    module.Entry.Id,
                    module.Manifest.Version,
                    module.PromptText,
                    module.Manifest.Variables.ToArray()));
        }

        return result;
    }
}
