namespace Sereinwhile.Profile;

public sealed record ProfileScope(string OwnerUserId, Guid AgentId);

public sealed record Persona(
    Guid PersonaId,
    string Name,
    string Tone,
    IReadOnlyList<string> Instructions,
    IReadOnlySet<string> RequestedPermissions);

public sealed record PersonaState(Persona Persona, DateTimeOffset ActivatedAt, long Version);

public sealed record ProfileFact(
    string Key,
    string Value,
    string Source,
    DateTimeOffset UpdatedAt,
    long Version);

public sealed record PluginManifest(
    Guid PluginId,
    string Name,
    string Version,
    string ProtocolVersion,
    string ContentHash,
    IReadOnlySet<string> Capabilities,
    bool Reviewed);

public enum PluginState
{
    Installed = 0,
    Enabled,
    Disabled,
    Revoked,
}

public sealed record PluginInstallation(
    Guid PluginId,
    PluginState State,
    string Version,
    IReadOnlySet<string> Capabilities,
    DateTimeOffset UpdatedAt,
    long Revision);

public enum ProfileError
{
    None = 0,
    InvalidRequest,
    NotFound,
    Denied,
    PluginDenied,
    Duplicate,
}

public sealed record ProfileResult(
    ProfileError Error,
    PersonaState? Persona = null,
    ProfileFact? Fact = null,
    PluginInstallation? Plugin = null,
    string? Detail = null);

public sealed record PluginAuthorization(ProfileError Error, string Detail);
