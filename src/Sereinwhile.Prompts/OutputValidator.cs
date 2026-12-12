using System.Text.Json;

namespace Sereinwhile.Prompts;

internal static class OutputValidator
{
    internal static void Validate(JsonElement schema, JsonElement value)
    {
        if (schema.TryGetProperty("type", out var type) && !MatchesType(value, type))
        {
            throw OutputSchema.InvalidOutput();
        }

        if (schema.TryGetProperty("enum", out var allowed) && !IsEnumValue(allowed, value))
        {
            throw OutputSchema.InvalidOutput();
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                ValidateObject(schema, value);
                break;
            case JsonValueKind.Array:
                ValidateArray(schema, value);
                break;
            case JsonValueKind.Number:
                ValidateNumber(schema, value);
                break;
        }
    }

    private static bool MatchesType(JsonElement value, JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.String)
        {
            return MatchesType(value, type.GetString()!);
        }

        foreach (var item in type.EnumerateArray())
        {
            if (MatchesType(value, item.GetString()!))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number &&
                     JsonNumber.TryGetDecimal(value, out var number) &&
                     number == decimal.Truncate(number),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };

    private static void ValidateObject(JsonElement schema, JsonElement value)
    {
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray())
            {
                if (!value.TryGetProperty(name.GetString()!, out _))
                {
                    throw OutputSchema.InvalidOutput();
                }
            }
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties);
        var hasAdditional = schema.TryGetProperty("additionalProperties", out var additional);

        foreach (var property in value.EnumerateObject())
        {
            if (hasProperties && properties.TryGetProperty(property.Name, out var child))
            {
                Validate(child, property.Value);
            }
            else if (hasAdditional)
            {
                if (additional.ValueKind == JsonValueKind.False)
                {
                    throw OutputSchema.InvalidOutput();
                }

                if (additional.ValueKind == JsonValueKind.Object)
                {
                    Validate(additional, property.Value);
                }
            }
        }
    }

    private static void ValidateArray(JsonElement schema, JsonElement value)
    {
        var length = value.GetArrayLength();

        if (schema.TryGetProperty("minItems", out var minItems) &&
            length < GetDecimal(minItems))
        {
            throw OutputSchema.InvalidOutput();
        }

        if (schema.TryGetProperty("maxItems", out var maxItems) &&
            length > GetDecimal(maxItems))
        {
            throw OutputSchema.InvalidOutput();
        }

        if (schema.TryGetProperty("items", out var items))
        {
            foreach (var item in value.EnumerateArray())
            {
                Validate(items, item);
            }
        }
    }

    private static void ValidateNumber(JsonElement schema, JsonElement value)
    {
        var hasMinimum = schema.TryGetProperty("minimum", out var minimum);
        var hasMaximum = schema.TryGetProperty("maximum", out var maximum);

        if (!hasMinimum && !hasMaximum)
        {
            return;
        }

        if (!JsonNumber.TryGetDecimal(value, out var number))
        {
            throw OutputSchema.InvalidOutput();
        }

        if (hasMinimum && number < GetDecimal(minimum))
        {
            throw OutputSchema.InvalidOutput();
        }

        if (hasMaximum && number > GetDecimal(maximum))
        {
            throw OutputSchema.InvalidOutput();
        }
    }

    private static bool IsEnumValue(JsonElement allowed, JsonElement value)
    {
        foreach (var candidate in allowed.EnumerateArray())
        {
            if (JsonElement.DeepEquals(candidate, value))
            {
                return true;
            }
        }

        return false;
    }

    private static decimal GetDecimal(JsonElement value) =>
        JsonNumber.TryGetDecimal(value, out var number) ? number : throw OutputSchema.InvalidSchema();
}
