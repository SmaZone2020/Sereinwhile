namespace Sereinwhile.Prompts;

internal enum OutputMode
{
    InstructionLayer,
    Structured,
}

internal sealed record CatalogEntry(string Id, string RelativeDirectory, OutputMode Mode);

// Explicit, reviewed list of the prompt modules the loader is allowed to load.
// Paths are fixed relative to the repository root passed to the loader. It never
// globs, follows links, or accepts caller-supplied module paths.
internal static class TrustedCatalog
{
    public const string ManifestFileName = "manifest.yaml";
    public const string RuntimeFileName = "prompt.en.md";
    public const string SchemaFileName = "output.schema.json";

    public static IReadOnlyList<CatalogEntry> Entries { get; } = new CatalogEntry[]
    {
        new("core.constitution", "prompts/core/constitution", OutputMode.InstructionLayer),
        new("cognition.subconscious", "prompts/cognition/subconscious", OutputMode.Structured),
        new("cognition.consciousness", "prompts/cognition/consciousness", OutputMode.InstructionLayer),
        new("cognition.dreaming", "prompts/cognition/dreaming", OutputMode.InstructionLayer),
        new("cognition.execution", "prompts/cognition/execution", OutputMode.Structured),
        new("operations.decision", "prompts/operations/decision", OutputMode.Structured),
        new("operations.motivation", "prompts/operations/motivation", OutputMode.Structured),
        new("operations.exploration", "prompts/operations/exploration", OutputMode.Structured),
        new("operations.communication", "prompts/operations/communication", OutputMode.Structured),
        new("operations.memory", "prompts/operations/memory", OutputMode.Structured),
        new("operations.compression", "prompts/operations/compression", OutputMode.Structured),
        new("operations.reflection", "prompts/operations/reflection", OutputMode.Structured),
        new("profile.lvy-ma", "prompts/profiles/lvy-ma", OutputMode.InstructionLayer),
    };
}
