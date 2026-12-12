namespace Sereinwhile.Prompts;

internal sealed record PromptManifest(
    string Id,
    string Version,
    string Layer,
    string? Scope,
    string Runtime,
    string Translation,
    string Locale,
    string TranslationLocale,
    IReadOnlyList<string> Variables,
    string Status,
    string Sha256,
    string OutputMode,
    string? OutputSchema);

internal sealed record PromptModule(
    CatalogEntry Entry,
    PromptManifest Manifest,
    string PromptText,
    string? OutputSchemaJson);
