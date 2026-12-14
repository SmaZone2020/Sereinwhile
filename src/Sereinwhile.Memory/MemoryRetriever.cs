using System.Text;

namespace Sereinwhile.Memory;

/// <summary>
/// A bounded lexical memory query. The retriever uses the store's half-open
/// recall, so expired, superseded, deleted and excluded facts never enter the
/// ranking. It is deterministic and makes no model or vector call.
/// </summary>
public sealed record MemoryRetrievalRequest(
    string OwnerUserId,
    Guid AgentId,
    DateTimeOffset At,
    string? Subject = null,
    string? Predicate = null,
    string? Query = null,
    int MaxResults = 12,
    int MaxCharacters = 8_000);

public sealed record MemoryRetrievalHit(
    MemoryFact Fact,
    double Score,
    IReadOnlyList<string> MatchedTerms);

public sealed record MemoryRetrievalResult(
    MemoryError Error,
    IReadOnlyList<MemoryRetrievalHit> Hits,
    int Considered,
    string? Detail = null);

/// <summary>
/// Deterministic lexical retrieval over <see cref="IMemoryStore.RecallAsync"/>.
/// Terms match the subject, predicate and value with field weights, and the score
/// adds source confidence and a 30-day recency decay. Ordering is score,
/// ValidFrom descending, then MemoryId. The caller decides how to pack the
/// returned text into a model context.
/// </summary>
public sealed class MemoryRetriever
{
    private const int MaxQueryLength = 512;
    private const int MaxFieldLength = 256;
    private const int MaxTerms = 32;

    public async ValueTask<MemoryRetrievalResult> RetrieveAsync(
        IMemoryStore store,
        MemoryRetrievalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(request);

        if (!IsIdentifier(request.OwnerUserId)
            || request.AgentId == Guid.Empty
            || request.At == default
            || request.Subject is { Length: > MaxFieldLength }
            || request.Predicate is { Length: > MaxFieldLength }
            || request.Query is { Length: > MaxQueryLength }
            || request.MaxResults is < 1 or > 64
            || request.MaxCharacters is < 256 or > 32_768)
        {
            return new MemoryRetrievalResult(
                MemoryError.InvalidRequest,
                Array.Empty<MemoryRetrievalHit>(),
                0,
                "the retrieval request is invalid");
        }

        IReadOnlyList<MemoryFact> facts = await store.RecallAsync(
            request.OwnerUserId,
            request.AgentId,
            request.At,
            request.Subject,
            request.Predicate,
            cancellationToken).ConfigureAwait(false);

        string query = Normalize(request.Query);
        IReadOnlyList<string> terms = Tokenize(query);
        bool hasMetadataFilter = request.Subject is not null || request.Predicate is not null;
        var scored = new List<MemoryRetrievalHit>();

        foreach (MemoryFact fact in facts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string subject = Normalize(fact.Subject);
            string predicate = Normalize(fact.Predicate);
            string value = Normalize(fact.Value);
            var matched = new List<string>(Math.Min(terms.Count, 8));

            double score = fact.Source.Confidence;
            double ageDays = Math.Max(0, (request.At - fact.ValidFrom).TotalDays);
            score += Math.Exp(-ageDays / 30.0);

            int matchedTerms = 0;
            if (query.Length > 0
                && (subject.Contains(query, StringComparison.Ordinal)
                    || predicate.Contains(query, StringComparison.Ordinal)
                    || value.Contains(query, StringComparison.Ordinal)))
            {
                score += 4;
            }

            foreach (string term in terms)
            {
                bool hit = false;
                if (subject.Contains(term, StringComparison.Ordinal))
                {
                    score += 3;
                    hit = true;
                }

                if (predicate.Contains(term, StringComparison.Ordinal))
                {
                    score += 2;
                    hit = true;
                }

                if (value.Contains(term, StringComparison.Ordinal))
                {
                    score += 1;
                    hit = true;
                }

                if (hit)
                {
                    matchedTerms++;
                    if (matched.Count < 8)
                    {
                        matched.Add(term);
                    }
                }
            }

            if (terms.Count > 0 && matchedTerms == 0)
            {
                continue;
            }

            if (hasMetadataFilter)
            {
                score += 0.5;
            }

            scored.Add(new MemoryRetrievalHit(fact, score, matched));
        }

        MemoryRetrievalHit[] ordered = scored
            .OrderByDescending(hit => hit.Score)
            .ThenByDescending(hit => hit.Fact.ValidFrom)
            .ThenBy(hit => hit.Fact.MemoryId)
            .ToArray();

        var hits = new List<MemoryRetrievalHit>(Math.Min(ordered.Length, request.MaxResults));
        int characters = 0;
        foreach (MemoryRetrievalHit hit in ordered)
        {
            int cost = hit.Fact.Subject.Length + hit.Fact.Predicate.Length + hit.Fact.Value.Length + 32;
            if (characters + cost > request.MaxCharacters)
            {
                continue;
            }

            characters += cost;
            hits.Add(hit);
            if (hits.Count >= request.MaxResults)
            {
                break;
            }
        }

        return new MemoryRetrievalResult(MemoryError.None, hits, facts.Count);
    }

    private static string Normalize(string? value) =>
        value is null ? "" : value.Trim().ToLowerInvariant();

    private static IReadOnlyList<string> Tokenize(string query)
    {
        if (query.Length == 0)
        {
            return Array.Empty<string>();
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (char character in query)
        {
            if (char.IsLetterOrDigit(character) || character is '_' or '-')
            {
                current.Append(character);
            }
            else
            {
                AddToken(tokens, current);
            }
        }

        AddToken(tokens, current);
        return tokens
            .Distinct(StringComparer.Ordinal)
            .OrderBy(token => token, StringComparer.Ordinal)
            .Take(MaxTerms)
            .ToArray();
    }

    private static void AddToken(List<string> tokens, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        string token = current.ToString();
        current.Clear();
        if (token.Length >= 2 || ContainsCjk(token))
        {
            tokens.Add(token);
        }
    }

    private static bool ContainsCjk(string value)
    {
        foreach (char character in value)
        {
            if (character is >= '\u3040' and <= '\u30ff'
                or >= '\u3400' and <= '\u4dbf'
                or >= '\u4e00' and <= '\u9fff'
                or >= '\uac00' and <= '\ud7af')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
