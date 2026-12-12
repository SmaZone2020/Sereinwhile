using System.Text.Json;

namespace Sereinwhile.Prompts;

// The operations.decision schema proves structure only. The host adds the semantic
// checks RFC-0017 requires: every candidate id is non-empty, ids are distinct, and
// preferred_id names one of them under ordinal comparison. Messages stay generic so
// candidate content and other private values never reach logs.
internal static class DecisionOutput
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 128,
    };

    internal static void Validate(string schemaJson, string outputJson)
    {
        OutputSchema.Validate(schemaJson, outputJson);

        using JsonDocument output = Parse(outputJson);
        JsonElement root = output.RootElement;

        if (!root.TryGetProperty("candidates", out JsonElement candidates) ||
            candidates.ValueKind != JsonValueKind.Array)
        {
            throw OutputSchema.InvalidOutput();
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind != JsonValueKind.Object ||
                !candidate.TryGetProperty("id", out JsonElement idElement) ||
                idElement.ValueKind != JsonValueKind.String)
            {
                throw OutputSchema.InvalidOutput();
            }

            string id = idElement.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(id))
            {
                throw EmptyCandidateId();
            }

            if (!ids.Add(id))
            {
                throw DuplicateCandidateId();
            }
        }

        if (!root.TryGetProperty("preferred_id", out JsonElement preferredElement) ||
            preferredElement.ValueKind != JsonValueKind.String ||
            !ids.Contains(preferredElement.GetString() ?? string.Empty))
        {
            throw UnknownPreferredId();
        }
    }

    private static JsonDocument Parse(string outputJson)
    {
        try
        {
            return JsonDocument.Parse(outputJson, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw OutputSchema.InvalidOutput(ex);
        }
    }

    private static InvalidDataException EmptyCandidateId() =>
        new("The decision output is invalid: a candidate id is empty.");

    private static InvalidDataException DuplicateCandidateId() =>
        new("The decision output is invalid: candidate ids are not distinct.");

    private static InvalidDataException UnknownPreferredId() =>
        new("The decision output is invalid: preferred_id does not name a candidate.");
}
