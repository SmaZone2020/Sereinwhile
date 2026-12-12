using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sereinwhile.Prompts;

// Untrusted variable values are held strictly as serialized data. A binding set maps
// variable names to plain string values, keeps a canonical JSON representation, and
// is validated for exact coverage and safe content before use. Values are never
// spliced into prompt instructions.
internal sealed class Bindings
{
    public const int MaxValueLength = 4096;

    private readonly IReadOnlyDictionary<string, string> _values;

    public Bindings(IReadOnlyDictionary<string, string> values, string serializedJson)
    {
        _values = values;
        SerializedJson = serializedJson;
    }

    public IReadOnlyDictionary<string, string> Values => _values;

    public string SerializedJson { get; }
}

internal static class BindingParser
{
    public static Bindings Parse(string json, IReadOnlyCollection<string> expectedVariables)
    {
        if (json is null)
        {
            throw new InvalidDataException("Bindings JSON is null.");
        }

        byte[] utf8;
        try
        {
            utf8 = new UTF8Encoding(false, true).GetBytes(json);
        }
        catch (EncoderFallbackException ex)
        {
            throw new InvalidDataException("Bindings JSON is not valid UTF-8.", ex);
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8,
        });

        try
        {
            if (!reader.Read())
            {
                throw new InvalidDataException("Bindings JSON is empty.");
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new InvalidDataException("Bindings must be a JSON object.");
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new InvalidDataException("Bindings must be a JSON object.");
                }

                string name = reader.GetString() ?? string.Empty;
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    throw new InvalidDataException($"Binding value for '{name}' must be a string.");
                }

                string value = reader.GetString() ?? string.Empty;
                if (values.ContainsKey(name))
                {
                    throw new InvalidDataException($"Duplicate binding '{name}'.");
                }

                ValidateValue(name, value);
                values.Add(name, value);
            }

            if (reader.Read())
            {
                throw new InvalidDataException("Bindings JSON has trailing content.");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed bindings JSON: " + ex.Message, ex);
        }

        ValidateCoverage(values, expectedVariables);
        return new Bindings(values, Serialize(values));
    }

    private static void ValidateValue(string name, string value)
    {
        if (value.Length > Bindings.MaxValueLength)
        {
            throw new InvalidDataException($"Binding '{name}' exceeds {Bindings.MaxValueLength.ToString(CultureInfo.InvariantCulture)} characters.");
        }

        foreach (char c in value)
        {
            if (c == '\0')
            {
                throw new InvalidDataException($"Binding '{name}' contains a null character.");
            }

            if (char.IsControl(c))
            {
                throw new InvalidDataException($"Binding '{name}' contains a control character.");
            }
        }
    }

    private static void ValidateCoverage(Dictionary<string, string> values, IReadOnlyCollection<string> expectedVariables)
    {
        var expected = new HashSet<string>(expectedVariables, StringComparer.Ordinal);
        foreach (string name in expected)
        {
            if (!values.ContainsKey(name))
            {
                throw new InvalidDataException($"Missing binding for '{name}'.");
            }
        }

        foreach (string name in values.Keys)
        {
            if (!expected.Contains(name))
            {
                throw new InvalidDataException($"Unknown binding '{name}'.");
            }
        }
    }

    private static string Serialize(Dictionary<string, string> values)
    {
        var sorted = new SortedDictionary<string, string>(values, StringComparer.Ordinal);
        return JsonSerializer.Serialize(sorted);
    }
}
