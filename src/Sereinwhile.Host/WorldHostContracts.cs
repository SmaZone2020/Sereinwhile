using System.Text.Json.Serialization;
using Sereinwhile.WorldModel;

namespace Sereinwhile.Host;

public sealed record WorldSourceDto(
    string Kind,
    string Reference,
    string ContentHash,
    DateTimeOffset ObservedAt);

public sealed record WorldClaimDto(
    Guid ClaimId,
    string ProjectId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidUntil,
    WorldSourceDto Source,
    string Status,
    IReadOnlyList<Guid> DerivedFrom,
    long Version,
    DateTimeOffset CreatedAt);

public sealed record WorldRecallDto(IReadOnlyList<WorldClaimDto> Claims);

public sealed record WorldProjectListDto(IReadOnlyList<string> Projects);

public sealed record WorldClaimWriteDto(WorldClaimDto? Claim, WorldClaimDto? Conflict);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RememberWorldClaimRequest(
    Guid? ClaimId,
    string ProjectId,
    string Subject,
    string Predicate,
    string Value,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidUntil,
    string SourceKind,
    string SourceReference,
    string SourceHash,
    DateTimeOffset? SourceObservedAt,
    IReadOnlyList<Guid>? DerivedFrom);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldProjectRequest(string ProjectId);

internal static class WorldDtoMapper
{
    public static WorldClaimDto FromClaim(WorldClaim claim) =>
        new(
            claim.ClaimId,
            claim.Scope.ProjectId,
            claim.Subject,
            claim.Predicate,
            claim.Value,
            claim.ValidFrom,
            claim.ValidUntil,
            new WorldSourceDto(
                claim.Source.Kind,
                claim.Source.Reference,
                claim.Source.ContentHash,
                claim.Source.ObservedAt),
            claim.Status.ToString(),
            claim.DerivedFrom.ToArray(),
            claim.Version,
            claim.CreatedAt);

    public static WorldClaimWriteDto FromResult(WorldResult result) =>
        new(
            result.Claim is null ? null : FromClaim(result.Claim),
            result.Conflict is null ? null : FromClaim(result.Conflict));
}
