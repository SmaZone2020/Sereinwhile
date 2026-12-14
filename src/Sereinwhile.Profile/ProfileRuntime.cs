namespace Sereinwhile.Profile;

/// <summary>
/// In-memory persona, profile-fact and plugin lifecycle boundary. Replacing a
/// persona can change tone/instructions but never grants permissions; plugin
/// installation requires a reviewed manifest, an allowed protocol, a matching
/// content hash and capabilities already approved by the owner.
/// </summary>
public sealed class ProfileRuntime
{
    private readonly object _gate = new();
    private readonly Dictionary<ProfileScope, PersonaState> _personas = [];
    private readonly Dictionary<ProfileScope, Dictionary<string, ProfileFact>> _facts = [];
    private readonly Dictionary<(ProfileScope Scope, Guid PluginId), PluginInstallation> _plugins = [];

    public ProfileResult ReplacePersona(
        ProfileScope scope,
        Persona persona,
        IReadOnlySet<string> ownerPermissions,
        string approvedBy,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || persona is null
            || persona.PersonaId == Guid.Empty
            || string.IsNullOrWhiteSpace(persona.Name)
            || persona.Name.Length > 128
            || string.IsNullOrWhiteSpace(persona.Tone)
            || persona.Tone.Length > 256
            || persona.Instructions is null
            || persona.Instructions.Count > 32
            || persona.RequestedPermissions is null
            || ownerPermissions is null
            || string.IsNullOrWhiteSpace(approvedBy)
            || approvedBy.Length > 128
            || now == default)
        {
            return Error(ProfileError.InvalidRequest, "invalid persona replacement");
        }

        if (!persona.RequestedPermissions.All(ownerPermissions.Contains))
        {
            return Error(ProfileError.Denied, "persona requests a permission the owner did not grant");
        }

        lock (_gate)
        {
            var state = new PersonaState(persona, now, Version: 1);
            _personas[scope] = state;
            return new ProfileResult(ProfileError.None, Persona: state, Detail: "persona activated without changing permissions");
        }
    }

    public PersonaState? GetPersona(ProfileScope scope)
    {
        lock (_gate)
        {
            return _personas.TryGetValue(scope, out PersonaState? state) ? state : null;
        }
    }

    public ProfileResult SetFact(ProfileScope scope, string key, string value, string source, DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || string.IsNullOrWhiteSpace(key)
            || key.Length > 128
            || string.IsNullOrWhiteSpace(value)
            || value.Length > 2_000
            || string.IsNullOrWhiteSpace(source)
            || source.Length > 128
            || now == default)
        {
            return Error(ProfileError.InvalidRequest, "invalid profile fact");
        }

        lock (_gate)
        {
            if (!_facts.TryGetValue(scope, out Dictionary<string, ProfileFact>? facts))
            {
                facts = new Dictionary<string, ProfileFact>(StringComparer.Ordinal);
                _facts.Add(scope, facts);
            }

            long version = facts.TryGetValue(key, out ProfileFact? existing) ? existing.Version + 1 : 1;
            var fact = new ProfileFact(key, value, source, now, version);
            facts[key] = fact;
            return new ProfileResult(ProfileError.None, Fact: fact, Detail: "fact stored");
        }
    }

    public ProfileFact? GetFact(ProfileScope scope, string key) =>
        _facts.TryGetValue(scope, out Dictionary<string, ProfileFact>? facts)
        && facts.TryGetValue(key, out ProfileFact? fact)
            ? fact
            : null;

    public ProfileResult InstallPlugin(
        ProfileScope scope,
        PluginManifest manifest,
        IReadOnlySet<string> approvedCapabilities,
        IReadOnlySet<string> allowedProtocols,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || manifest is null
            || manifest.PluginId == Guid.Empty
            || string.IsNullOrWhiteSpace(manifest.Name)
            || manifest.Name.Length > 128
            || string.IsNullOrWhiteSpace(manifest.Version)
            || manifest.Version.Length > 64
            || manifest.ContentHash is not { Length: 64 }
            || !manifest.ContentHash.All(char.IsAsciiHexDigit)
            || manifest.Capabilities is null
            || approvedCapabilities is null
            || allowedProtocols is null
            || now == default)
        {
            return Error(ProfileError.InvalidRequest, "invalid plugin manifest");
        }

        if (!manifest.Reviewed)
        {
            return Error(ProfileError.Denied, "plugin is not reviewed");
        }

        if (!allowedProtocols.Contains(manifest.ProtocolVersion))
        {
            return Error(ProfileError.Denied, "plugin protocol is not allowed");
        }

        if (!manifest.Capabilities.All(approvedCapabilities.Contains))
        {
            return Error(ProfileError.Denied, "plugin requests an unapproved capability");
        }

        lock (_gate)
        {
            var key = (scope, manifest.PluginId);
            if (_plugins.ContainsKey(key))
            {
                return Error(ProfileError.Duplicate, "plugin is already installed");
            }

            var installation = new PluginInstallation(manifest.PluginId, PluginState.Installed, manifest.Version, new HashSet<string>(manifest.Capabilities), now, Revision: 1);
            _plugins.Add(key, installation);
            return new ProfileResult(ProfileError.None, Plugin: installation, Detail: "plugin installed");
        }
    }

    public ProfileResult SetPluginState(
        ProfileScope scope,
        Guid pluginId,
        PluginState state,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope) || pluginId == Guid.Empty || now == default || !Enum.IsDefined(state))
        {
            return Error(ProfileError.InvalidRequest, "invalid plugin state request");
        }

        lock (_gate)
        {
            if (!_plugins.TryGetValue((scope, pluginId), out PluginInstallation? plugin))
            {
                return Error(ProfileError.NotFound, "plugin not found");
            }

            if (plugin.State == PluginState.Revoked && state != PluginState.Revoked)
            {
                return Error(ProfileError.Denied, "revoked plugin cannot be re-enabled");
            }

            if (plugin.State == state)
            {
                return new ProfileResult(ProfileError.None, Plugin: plugin, Detail: "state unchanged");
            }

            if (state == PluginState.Installed)
            {
                return Error(ProfileError.InvalidRequest, "installed state cannot be re-entered");
            }

            PluginInstallation updated = plugin with
            {
                State = state,
                UpdatedAt = now,
                Revision = plugin.Revision + 1,
            };
            _plugins[(scope, pluginId)] = updated;
            return new ProfileResult(ProfileError.None, Plugin: updated, Detail: "plugin state changed");
        }
    }

    public bool AuthorizePlugin(ProfileScope scope, Guid pluginId, string capability)
    {
        if (!ValidateScope(scope) || pluginId == Guid.Empty || string.IsNullOrWhiteSpace(capability))
        {
            return false;
        }

        lock (_gate)
        {
            return _plugins.TryGetValue((scope, pluginId), out PluginInstallation? plugin)
                && plugin.State == PluginState.Enabled
                && plugin.Capabilities.Contains(capability);
        }
    }

    private static bool ValidateScope(ProfileScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty;

    private static ProfileResult Error(ProfileError error, string detail) =>
        new(error, Detail: detail);
}
