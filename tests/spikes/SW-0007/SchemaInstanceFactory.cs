using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PromptProbe;

// Deterministically builds a minimal schema-valid JSON instance for a structured
// module. The mock model uses this to produce outputs that always pass
// OutputSchema.Validate without any external call.
internal static class SchemaInstanceFactory
{
    public static string CreateMinimalInstance(string schemaJson)
    {
        using JsonDocument doc = Parse(schemaJson);
        JsonNode? node = Build(doc.RootElement);
        return node is null ? "null" : node.ToJsonString();
    }

    private static JsonDocument Parse(string schemaJson)
    {
        try
        {
            return JsonDocument.Parse(schemaJson, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed schema JSON: " + ex.Message, ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("Malformed schema JSON: " + ex.Message, ex);
        }
    }

    private static JsonNode? Build(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Unsupported schema node kind.");
        }

        if (schema.TryGetProperty("enum", out JsonElement enumElement)
            && enumElement.ValueKind == JsonValueKind.Array
            && enumElement.GetArrayLength() > 0)
        {
            return JsonNode.Parse(enumElement[0].GetRawText());
        }

        string type = ResolveType(schema);
        switch (type)
        {
            case "object":
                return BuildObject(schema);
            case "array":
                return BuildArray(schema);
            case "string":
                return JsonValue.Create(string.Empty);
            case "number":
                return JsonValue.Create(ClampNumber(schema, 0.0));
            case "integer":
                return JsonValue.Create((long)Math.Round(ClampNumber(schema, 0.0)));
            case "boolean":
                return JsonValue.Create(false);
            case "null":
                return null;
            default:
                return null;
        }
    }

    private static string ResolveType(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out JsonElement typeElement))
        {
            return string.Empty;
        }

        if (typeElement.ValueKind == JsonValueKind.String)
        {
            return typeElement.GetString() ?? string.Empty;
        }

        if (typeElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement candidate in typeElement.EnumerateArray())
            {
                string name = candidate.ValueKind == JsonValueKind.String ? (candidate.GetString() ?? string.Empty) : string.Empty;
                if (name.Length > 0 && !string.Equals(name, "null", StringComparison.Ordinal))
                {
                    return name;
                }
            }

            return "null";
        }

        return string.Empty;
    }

    private static JsonNode BuildObject(JsonElement schema)
    {
        var obj = new JsonObject();
        if (schema.TryGetProperty("properties", out JsonElement properties)
            && properties.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("required", out JsonElement required)
            && required.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement nameElement in required.EnumerateArray())
            {
                if (nameElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string name = nameElement.GetString() ?? string.Empty;
                JsonNode? value = properties.TryGetProperty(name, out JsonElement propertySchema) ? Build(propertySchema) : null;
                obj[name] = value;
            }
        }

        return obj;
    }

    private static JsonNode BuildArray(JsonElement schema)
    {
        var array = new JsonArray();
        int count = 0;
        if (schema.TryGetProperty("minItems", out JsonElement minItems)
            && minItems.ValueKind == JsonValueKind.Number
            && minItems.TryGetInt32(out int minimum))
        {
            count = minimum;
        }

        for (int i = 0; i < count; i++)
        {
            array.Add(schema.TryGetProperty("items", out JsonElement items) ? Build(items) : null);
        }

        return array;
    }

    private static double ClampNumber(JsonElement schema, double start)
    {
        double value = start;
        if (schema.TryGetProperty("minimum", out JsonElement minimum) && minimum.ValueKind == JsonValueKind.Number)
        {
            value = Math.Max(value, minimum.GetDouble());
        }

        if (schema.TryGetProperty("maximum", out JsonElement maximum) && maximum.ValueKind == JsonValueKind.Number)
        {
            value = Math.Min(value, maximum.GetDouble());
        }

        return value;
    }
}
