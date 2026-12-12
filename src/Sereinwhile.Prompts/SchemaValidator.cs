using System.Text.Json;

namespace Sereinwhile.Prompts;

internal static class SchemaValidator
{
    private static readonly HashSet<string> SchemaKeywords = new(StringComparer.Ordinal)
    {
        "type", "properties", "required", "additionalProperties", "items",
        "enum", "minimum", "maximum", "minItems", "maxItems", "$schema",
    };

    private static readonly HashSet<string> TypeNames = new(StringComparer.Ordinal)
    {
        "object", "array", "string", "number", "integer", "boolean", "null",
    };

    internal static void Validate(JsonElement schema) => ValidateNode(schema, isRoot: true);

    private static void ValidateNode(JsonElement schema, bool isRoot)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw OutputSchema.InvalidSchema();
        }

        if (isRoot && !HasObjectType(schema))
        {
            throw OutputSchema.InvalidSchema();
        }

        foreach (var property in schema.EnumerateObject())
        {
            if (!SchemaKeywords.Contains(property.Name))
            {
                throw OutputSchema.InvalidSchema();
            }

            ValidateKeyword(property, isRoot);
        }

        if (isRoot)
        {
            ValidateRootContract(schema);
        }

        ValidateConsistentBounds(schema);
    }

    private static void ValidateKeyword(JsonProperty property, bool isRoot)
    {
        switch (property.Name)
        {
            case "$schema":
                if (!isRoot ||
                    property.Value.ValueKind != JsonValueKind.String ||
                    !string.Equals(
                        property.Value.GetString(),
                        OutputSchema.Draft202012,
                        StringComparison.Ordinal))
                {
                    throw OutputSchema.InvalidSchema();
                }

                break;
            case "type":
                ValidateType(property.Value);
                break;
            case "properties":
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    throw OutputSchema.InvalidSchema();
                }

                foreach (var child in property.Value.EnumerateObject())
                {
                    ValidateNode(child.Value, isRoot: false);
                }

                break;
            case "required":
                ValidateRequired(property.Value);
                break;
            case "additionalProperties":
                if (property.Value.ValueKind == JsonValueKind.Object)
                {
                    ValidateNode(property.Value, isRoot: false);
                }
                else if (property.Value.ValueKind != JsonValueKind.False)
                {
                    throw OutputSchema.InvalidSchema();
                }

                break;
            case "items":
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    throw OutputSchema.InvalidSchema();
                }

                ValidateNode(property.Value, isRoot: false);
                break;
            case "enum":
                ValidateEnum(property.Value);
                break;
            case "minimum":
            case "maximum":
                RequireNumber(property.Value);
                break;
            case "minItems":
            case "maxItems":
                RequireItemCount(property.Value);
                break;
        }
    }

    private static bool HasObjectType(JsonElement schema) =>
        schema.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String &&
        string.Equals(type.GetString(), "object", StringComparison.Ordinal);

    // The host accepts only closed, non-empty object contracts. Nested subschemas may
    // omit "type" because real modules use keyword-only properties such as enum.
    private static void ValidateRootContract(JsonElement schema)
    {
        if (!schema.TryGetProperty("$schema", out _) ||
            !schema.TryGetProperty("properties", out var properties) ||
            !HasProperties(properties) ||
            !schema.TryGetProperty("required", out var required) ||
            !schema.TryGetProperty("additionalProperties", out var additional) ||
            additional.ValueKind != JsonValueKind.False)
        {
            throw OutputSchema.InvalidSchema();
        }

        foreach (var name in required.EnumerateArray())
        {
            if (!properties.TryGetProperty(name.GetString()!, out _))
            {
                throw OutputSchema.InvalidSchema();
            }
        }
    }

    private static bool HasProperties(JsonElement properties)
    {
        var enumerator = properties.EnumerateObject();
        return enumerator.MoveNext();
    }

    private static void ValidateType(JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.String)
        {
            if (!TypeNames.Contains(type.GetString() ?? string.Empty))
            {
                throw OutputSchema.InvalidSchema();
            }

            return;
        }

        if (type.ValueKind != JsonValueKind.Array || type.GetArrayLength() == 0)
        {
            throw OutputSchema.InvalidSchema();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in type.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw OutputSchema.InvalidSchema();
            }

            var name = item.GetString() ?? string.Empty;
            if (!TypeNames.Contains(name) || !seen.Add(name))
            {
                throw OutputSchema.InvalidSchema();
            }
        }
    }

    private static void ValidateRequired(JsonElement required)
    {
        if (required.ValueKind != JsonValueKind.Array || required.GetArrayLength() == 0)
        {
            throw OutputSchema.InvalidSchema();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in required.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !seen.Add(item.GetString()!))
            {
                throw OutputSchema.InvalidSchema();
            }
        }
    }

    private static void ValidateEnum(JsonElement allowed)
    {
        if (allowed.ValueKind != JsonValueKind.Array || allowed.GetArrayLength() == 0)
        {
            throw OutputSchema.InvalidSchema();
        }

        var values = allowed.EnumerateArray().ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = i + 1; j < values.Length; j++)
            {
                if (JsonElement.DeepEquals(values[i], values[j]))
                {
                    throw OutputSchema.InvalidSchema();
                }
            }
        }
    }

    private static void RequireNumber(JsonElement value)
    {
        if (!JsonNumber.TryGetDecimal(value, out _))
        {
            throw OutputSchema.InvalidSchema();
        }
    }

    private static void RequireItemCount(JsonElement value)
    {
        if (!JsonNumber.TryGetDecimal(value, out var count) ||
            count < 0 ||
            count != decimal.Truncate(count))
        {
            throw OutputSchema.InvalidSchema();
        }
    }

    private static void ValidateConsistentBounds(JsonElement schema)
    {
        if (schema.TryGetProperty("minimum", out var minimum) &&
            schema.TryGetProperty("maximum", out var maximum) &&
            GetDecimal(minimum) > GetDecimal(maximum))
        {
            throw OutputSchema.InvalidSchema();
        }

        if (schema.TryGetProperty("minItems", out var minItems) &&
            schema.TryGetProperty("maxItems", out var maxItems) &&
            GetDecimal(minItems) > GetDecimal(maxItems))
        {
            throw OutputSchema.InvalidSchema();
        }
    }

    private static decimal GetDecimal(JsonElement value) =>
        JsonNumber.TryGetDecimal(value, out var number) ? number : throw OutputSchema.InvalidSchema();
}
