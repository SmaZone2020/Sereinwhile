using System.Security.Cryptography;
using System.Text;

namespace Sereinwhile.Memory;

public sealed record DreamingOptions(
    int MinFacts = 2,
    int MaxGroups = 16,
    int MaxSummaryLength = 4_000);

public sealed record DreamingRun(
    int Considered,
    int Created,
    int Skipped,
    IReadOnlyList<MemoryFact> CreatedFacts);

/// <summary>
/// Deterministic memory consolidation. It groups active, recallable facts by
/// subject/predicate and writes one derived summary fact per group, linking the
/// source ids in DerivedFrom. It never invents a source, never overwrites a
/// conflicting fact, and is idempotent for the same input set. No model call.
/// </summary>
public sealed class DreamingEngine
{
    public async ValueTask<DreamingRun> ConsolidateAsync(
        IMemoryStore store,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        DreamingOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        DreamingOptions effective = options ?? new DreamingOptions();
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || now == default
            || effective.MinFacts < 2
            || effective.MaxGroups is < 1 or > 64
            || effective.MaxSummaryLength is < 64 or > 16_000)
        {
            return new DreamingRun(0, 0, 0, Array.Empty<MemoryFact>());
        }

        IReadOnlyList<MemoryFact> facts = await store.ListAllAsync(ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false);
        var created = new List<MemoryFact>();
        int considered = 0;
        int skipped = 0;

        foreach (IGrouping<(string Subject, string Predicate), MemoryFact> group in facts
                     .Where(fact => fact.Status != MemoryStatus.Deleted)
                     .Where(fact => fact.ValidFrom <= now)
                     .Where(fact => fact.ExcludedUntil is null || fact.ExcludedUntil <= now)
                     .GroupBy(fact => (fact.Subject, fact.Predicate))
                     .OrderBy(group => group.Key.Subject, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.Predicate, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (created.Count >= effective.MaxGroups)
            {
                break;
            }

            MemoryFact[] inputs = group.OrderBy(fact => fact.ValidFrom).ThenBy(fact => fact.MemoryId).ToArray();
            considered += inputs.Length;
            if (inputs.Length < effective.MinFacts)
            {
                continue;
            }

            Guid summaryId = DeterministicId(group.Key.Subject, group.Key.Predicate, inputs);
            string summary = BuildSummary(inputs, effective.MaxSummaryLength);
            var candidate = new MemoryCandidate(
                summaryId,
                ownerUserId,
                agentId,
                group.Key.Subject,
                $"{group.Key.Predicate}.summary",
                summary,
                inputs.Min(fact => fact.ValidFrom),
                ValidUntil: null,
                new MemorySource(
                    "dreaming",
                    $"dreaming:{summaryId:N}",
                    HashContent(string.Join(":", inputs.Select(fact => fact.MemoryId))),
                    now,
                    inputs.Min(fact => fact.Source.Confidence)),
                inputs.Select(fact => fact.MemoryId).ToArray());

            MemoryWriteResult result = await store.RememberAsync(candidate, now, cancellationToken)
                .ConfigureAwait(false);
            if (result.Error == MemoryError.None && result.Fact is not null)
            {
                created.Add(result.Fact);
            }
            else
            {
                skipped++;
            }
        }

        return new DreamingRun(considered, created.Count, skipped, created);
    }

    public static string BuildSummary(IReadOnlyList<MemoryFact> facts, int maxLength)
    {
        string joined = string.Join(
            " | ",
            facts
                .OrderBy(fact => fact.ValidFrom)
                .ThenBy(fact => fact.MemoryId)
                .Select(fact => $"{fact.ValidFrom:O}={fact.Value}"));
        return joined.Length <= maxLength ? joined : joined[..maxLength];
    }

    private static Guid DeterministicId(string subject, string predicate, IReadOnlyList<MemoryFact> inputs)
    {
        string material = string.Join(
            "\n",
            new[] { subject, predicate }.Concat(
                inputs.Select(fact => fact.MemoryId.ToString("N")).OrderBy(value => value, StringComparer.Ordinal)));
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return new Guid(digest.AsSpan(0, 16));
    }

    private static string HashContent(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
