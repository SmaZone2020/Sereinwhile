using System.Text.Json;

namespace Sereinwhile.Prompts;

internal static class OutputSchema
{
    internal const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 128,
    };

    internal static void Validate(string schemaJson, string outputJson)
    {
        using var schema = ParseSchema(schemaJson);
        SchemaValidator.Validate(schema.RootElement);

        if (outputJson is null)
        {
            throw InvalidOutput();
        }

        using var output = ParseJson(outputJson, isSchema: false);
        OutputValidator.Validate(schema.RootElement, output.RootElement);
    }

    // The loader calls this at load time so an unusable schema is rejected before
    // any prompt is executed, using the same parser and rules as Validate.
    internal static void ValidateSchema(string schemaJson)
    {
        using var schema = ParseSchema(schemaJson);
        SchemaValidator.Validate(schema.RootElement);
    }

    internal static InvalidDataException InvalidSchema(Exception? inner = null) =>
        new("The schema is invalid or uses unsupported features.", inner);

    internal static InvalidDataException InvalidOutput(Exception? inner = null) =>
        new("The output does not conform to the schema.", inner);

    private static JsonDocument ParseSchema(string schemaJson)
    {
        if (schemaJson is null)
        {
            throw InvalidSchema();
        }

        return ParseJson(schemaJson, isSchema: true);
    }

    private static JsonDocument ParseJson(string json, bool isSchema)
    {
        try
        {
            return JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw isSchema ? InvalidSchema(ex) : InvalidOutput(ex);
        }
    }
}
