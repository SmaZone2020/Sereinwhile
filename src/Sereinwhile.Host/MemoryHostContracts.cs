using System.Text.Json.Serialization;
using Sereinwhile.Memory;

namespace Sereinwhile.Host;

public sealed record MemorySourceDto(
    string SourceId,
    string Kind,
    string Reference,
    DateTimeOffset ObservedAt,
    double Confidence);

public sealed record MemoryFactDto(
    Guid MemoryId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidUntil,
    MemorySourceDto Source,
    string Status,
    DateTimeOffset? ExcludedUntil,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<Guid> DerivedFrom);

public sealed record MemoryHitDto(
    MemoryFactDto Fact,
    double Score,
    IReadOnlyList<string> MatchedTerms);

public sealed record MemoryRecallDto(
    IReadOnlyList<MemoryHitDto> Hits,
    int Considered);

public sealed record MemoryWriteDto(
    MemoryFactDto? Fact,
    MemoryFactDto? Conflict);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RememberMemoryRequest(
    Guid? MemoryId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidUntil,
    string SourceId,
    string SourceKind,
    string SourceReference,
    double Confidence,
    IReadOnlyList<Guid>? DerivedFrom);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExcludeMemoryRequest(DateTimeOffset Until);

internal static class MemoryDtoMapper
{
    public static MemoryFactDto FromFact(MemoryFact fact) =>
        new(
            fact.MemoryId,
            fact.Subject,
            fact.Predicate,
            fact.Value,
            fact.ValidFrom,
            fact.ValidUntil,
            new MemorySourceDto(
                fact.Source.SourceId,
                fact.Source.Kind,
                fact.Source.Reference,
                fact.Source.ObservedAt,
                fact.Source.Confidence),
            fact.Status.ToString(),
            fact.ExcludedUntil,
            fact.Version,
            fact.CreatedAt,
            fact.UpdatedAt,
            fact.DerivedFrom);

    public static MemoryHitDto FromHit(MemoryRetrievalHit hit) =>
        new(FromFact(hit.Fact), hit.Score, hit.MatchedTerms);
}
