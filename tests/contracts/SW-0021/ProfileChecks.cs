using Sereinwhile.Profile;

namespace SW0021.ProfileChecks;

internal static class ProfileChecks
{
    private const string Owner = "owner-profile";
    private static readonly Guid AgentId = Guid.Parse("c3f1f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid PersonaId = Guid.Parse("c3f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid PluginId = Guid.Parse("c3f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void PersonaHasNoPermissions()
    {
        var runtime = new ProfileRuntime();
        var ownerPermissions = new HashSet<string> { "read", "write" };
        Persona persona = PersonaWith(["read"]);

        ProfileResult activated = runtime.ReplacePersona(Scope(), persona, ownerPermissions, "owner", Now);
        Check.Equal(ProfileError.None, activated.Error, "A style-only persona is activated.");
        Check.Equal(persona.PersonaId, activated.Persona?.Persona.PersonaId, "The active persona is returned.");
        Check.Equal("Calm", runtime.GetPersona(Scope())?.Persona.Name, "The persona is readable.");

        ProfileResult escalated = runtime.ReplacePersona(
            Scope(),
            PersonaWith(["read", "admin"]),
            ownerPermissions,
            "owner",
            Now.AddMinutes(1));
        Check.Equal(ProfileError.Denied, escalated.Error, "A persona cannot request an ungranted permission.");
        Check.Equal("Calm", runtime.GetPersona(Scope())?.Persona.Name, "A denied persona does not replace the active one.");

        ProfileResult unapproved = runtime.ReplacePersona(
            Scope(),
            PersonaWith(["read"]),
            ownerPermissions,
            "",
            Now.AddMinutes(2));
        Check.Equal(ProfileError.InvalidRequest, unapproved.Error, "An owner approval is required.");
    }

    public static void FactsAreVersionedAndScoped()
    {
        var runtime = new ProfileRuntime();
        ProfileResult first = runtime.SetFact(Scope(), "timezone", "UTC", "user", Now);
        Check.Equal(ProfileError.None, first.Error, "A profile fact is stored.");
        Check.Equal(1L, first.Fact?.Version, "A new fact starts at version 1.");

        ProfileResult second = runtime.SetFact(Scope(), "timezone", "Asia/Shanghai", "user", Now.AddMinutes(1));
        Check.Equal(2L, second.Fact?.Version, "An update increments the fact version.");
        Check.Equal("Asia/Shanghai", runtime.GetFact(Scope(), "timezone")?.Value, "The updated value is read.");
        Check.True(runtime.GetFact(new ProfileScope("other-owner", AgentId), "timezone") is null, "Facts are owner-scoped.");
        Check.True(runtime.GetFact(new ProfileScope(Owner, Guid.NewGuid()), "timezone") is null, "Facts are Agent-scoped.");

        Check.Equal(ProfileError.InvalidRequest, runtime.SetFact(Scope(), " ", "x", "user", Now).Error, "An empty key is invalid.");
        Check.Equal(ProfileError.InvalidRequest, runtime.SetFact(Scope(), "k", "x", "user", default).Error, "A default clock is invalid.");
    }

    public static void PluginReviewProtocolAndCapabilityGates()
    {
        var runtime = new ProfileRuntime();
        PluginManifest manifest = Manifest(capabilities: ["workspace.read"]);
        var approvedCapabilities = new HashSet<string> { "workspace.read" };
        var allowedProtocols = new HashSet<string> { "1.0" };

        Check.Equal(
            ProfileError.Denied,
            runtime.InstallPlugin(Scope(), manifest with { Reviewed = false }, approvedCapabilities, allowedProtocols, Now).Error,
            "An unreviewed plugin is denied.");
        Check.Equal(
            ProfileError.Denied,
            runtime.InstallPlugin(Scope(), manifest with { ProtocolVersion = "2.0" }, approvedCapabilities, allowedProtocols, Now).Error,
            "A disallowed protocol is denied.");
        Check.Equal(
            ProfileError.Denied,
            runtime.InstallPlugin(Scope(), manifest with { Capabilities = new HashSet<string> { "shell" } }, approvedCapabilities, allowedProtocols, Now).Error,
            "An unapproved capability is denied.");
        Check.Equal(
            ProfileError.InvalidRequest,
            runtime.InstallPlugin(Scope(), manifest with { ContentHash = "bad" }, approvedCapabilities, allowedProtocols, Now).Error,
            "An invalid content hash is rejected.");
        Check.Equal(
            ProfileError.None,
            runtime.InstallPlugin(Scope(), manifest, approvedCapabilities, allowedProtocols, Now).Error,
            "A reviewed, allowed plugin is installed.");
        Check.Equal(
            ProfileError.Duplicate,
            runtime.InstallPlugin(Scope(), manifest, approvedCapabilities, allowedProtocols, Now).Error,
            "A duplicate plugin id is rejected.");
    }

    public static void PluginLifecycleAndIsolation()
    {
        var runtime = new ProfileRuntime();
        PluginManifest manifest = Manifest(capabilities: ["workspace.read"]);
        Check.Equal(
            ProfileError.None,
            runtime.InstallPlugin(
                Scope(),
                manifest,
                new HashSet<string> { "workspace.read" },
                new HashSet<string> { "1.0" },
                Now).Error,
            "The plugin is installed.");
        Check.True(!runtime.AuthorizePlugin(Scope(), PluginId, "workspace.read"), "An installed-but-disabled plugin has no capability.");

        Check.Equal(ProfileError.None, runtime.SetPluginState(Scope(), PluginId, PluginState.Enabled, Now.AddMinutes(1)).Error, "The plugin is enabled.");
        Check.True(runtime.AuthorizePlugin(Scope(), PluginId, "workspace.read"), "An enabled capability is authorized.");
        Check.True(!runtime.AuthorizePlugin(Scope(), PluginId, "shell"), "An undeclared capability is denied.");
        Check.True(!runtime.AuthorizePlugin(new ProfileScope("other-owner", AgentId), PluginId, "workspace.read"), "Another owner cannot use the plugin.");

        Check.Equal(ProfileError.None, runtime.SetPluginState(Scope(), PluginId, PluginState.Disabled, Now.AddMinutes(2)).Error, "The plugin is disabled.");
        Check.True(!runtime.AuthorizePlugin(Scope(), PluginId, "workspace.read"), "A disabled plugin has no capability.");

        Check.Equal(ProfileError.None, runtime.SetPluginState(Scope(), PluginId, PluginState.Revoked, Now.AddMinutes(3)).Error, "The plugin is revoked.");
        Check.Equal(
            ProfileError.Denied,
            runtime.SetPluginState(Scope(), PluginId, PluginState.Enabled, Now.AddMinutes(4)).Error,
            "A revoked plugin cannot be re-enabled.");
        Check.Equal(
            ProfileError.None,
            runtime.SetPluginState(Scope(), PluginId, PluginState.Revoked, Now.AddMinutes(5)).Error,
            "Revocation is idempotent.");

        Check.Equal(
            ProfileError.NotFound,
            runtime.SetPluginState(Scope(), Guid.NewGuid(), PluginState.Enabled, Now).Error,
            "An unknown plugin is not found.");
    }

    private static ProfileScope Scope() => new(Owner, AgentId);

    private static Persona PersonaWith(IReadOnlyList<string> permissions) =>
        new(
            PersonaId,
            "Calm",
            "warm and concise",
            ["Answer clearly."],
            new HashSet<string>(permissions, StringComparer.Ordinal));

    private static PluginManifest Manifest(IReadOnlyList<string> capabilities) =>
        new(
            PluginId,
            "Reviewed plugin",
            "1.0.0",
            "1.0",
            new string('a', 64),
            new HashSet<string>(capabilities, StringComparer.Ordinal),
            Reviewed: true);
}
