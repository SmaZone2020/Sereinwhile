using System.Text.Json.Serialization;
using Sereinwhile.Profile;

namespace Sereinwhile.Host;

public sealed record PersonaDto(
    Guid PersonaId,
    string Name,
    string Tone,
    IReadOnlyList<string> Instructions,
    IReadOnlyList<string> RequestedPermissions,
    DateTimeOffset ActivatedAt,
    long Version);

public sealed record PersonaResponseDto(PersonaDto? Persona);

public sealed record ProfileFactDto(
    string Key,
    string Value,
    string Source,
    DateTimeOffset UpdatedAt,
    long Version);

public sealed record ProfileFactResponseDto(ProfileFactDto? Fact);

public sealed record ProfileFactListDto(IReadOnlyList<ProfileFactDto> Facts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetPersonaRequest(
    Guid? PersonaId,
    string Name,
    string Tone,
    IReadOnlyList<string> Instructions,
    IReadOnlyList<string>? RequestedPermissions);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetProfileFactRequest(string Value, string Source);

internal static class ProfileDtoMapper
{
    public static PersonaDto FromPersona(PersonaState state) =>
        new(
            state.Persona.PersonaId,
            state.Persona.Name,
            state.Persona.Tone,
            state.Persona.Instructions.ToArray(),
            state.Persona.RequestedPermissions.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            state.ActivatedAt,
            state.Version);

    public static ProfileFactDto FromFact(ProfileFact fact) =>
        new(fact.Key, fact.Value, fact.Source, fact.UpdatedAt, fact.Version);
}
