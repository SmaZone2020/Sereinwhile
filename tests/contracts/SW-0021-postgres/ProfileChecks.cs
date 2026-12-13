using Sereinwhile.Profile;
using Sereinwhile.Profile.Postgres;

namespace SW0021.PostgresChecks;

internal static class ProfileChecks
{
    private const string Owner = "owner-profile-pg";
    private static readonly Guid AgentId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000021");
    private static readonly Guid PersonaId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000022");
    private static readonly Guid PluginId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task PersonaAndPermissionGateAsync(string connectionString)
    {
        var ownerPermissions = new HashSet<string> { "read", "write" };
        Persona persona = PersonaWith(["read"]);

        await using (var store = new PostgresProfileStore(connectionString))
        {
            ProfileResult activated = await store.ReplacePersonaAsync(
                Scope(),
                persona,
                ownerPermissions,
                "owner",
                Now,
                CancellationToken.None);
            Check.Equal(ProfileError.None, activated.Error, "A durable style-only persona is activated.");
            Check.Equal(persona.PersonaId, activated.Persona?.Persona.PersonaId, "The durable persona is returned.");

            ProfileResult escalated = await store.ReplacePersonaAsync(
                Scope(),
                PersonaWith(["read", "admin"]),
                ownerPermissions,
                "owner",
                Now.AddMinutes(1),
                CancellationToken.None);
            Check.Equal(ProfileError.Denied, escalated.Error, "A durable persona cannot request an ungranted permission.");

            ProfileResult unapproved = await store.ReplacePersonaAsync(
                Scope(),
                PersonaWith(["read"]),
                ownerPermissions,
                "",
                Now.AddMinutes(2),
                CancellationToken.None);
            Check.Equal(ProfileError.InvalidRequest, unapproved.Error, "A durable owner approval is required.");
        }

        await using (var restarted = new PostgresProfileStore(connectionString))
        {
            PersonaState? read = await restarted.GetPersonaAsync(Scope(), CancellationToken.None);
            Check.Equal("Calm", read?.Persona.Name, "The durable persona survives a store restart.");
            Check.Equal("warm and concise", read?.Persona.Tone, "The durable tone is readable.");
            Check.Equal(1, read?.Persona.Instructions.Count, "The durable instructions are readable.");
            Check.True(read!.Persona.RequestedPermissions.Contains("read"), "The durable permissions are readable.");
            Check.True(!read.Persona.RequestedPermissions.Contains("admin"), "The denied permission is absent after restart.");
            Check.Equal(1L, read.Version, "The durable persona version starts at 1.");
            Check.Equal(Now, read.ActivatedAt, "The durable activation time is retained.");
        }
    }

    public static async Task FactsAreVersionedAndScopedAsync(string connectionString)
    {
        await using (var store = new PostgresProfileStore(connectionString))
        {
            ProfileResult first = await store.SetFactAsync(Scope(), "timezone", "UTC", "user", Now, CancellationToken.None);
            Check.Equal(ProfileError.None, first.Error, "A durable profile fact is stored.");
            Check.Equal(1L, first.Fact?.Version, "A new durable fact starts at version 1.");

            ProfileResult second = await store.SetFactAsync(Scope(), "timezone", "Asia/Shanghai", "user", Now.AddMinutes(1), CancellationToken.None);
            Check.Equal(2L, second.Fact?.Version, "A durable fact update increments the version.");
            Check.Equal("Asia/Shanghai", (await store.GetFactAsync(Scope(), "timezone", CancellationToken.None))?.Value, "The updated durable value is read.");
            Check.True(await store.GetFactAsync(new ProfileScope("other-owner", AgentId), "timezone", CancellationToken.None) is null, "Durable facts are owner-scoped.");
            Check.True(await store.GetFactAsync(new ProfileScope(Owner, Guid.NewGuid()), "timezone", CancellationToken.None) is null, "Durable facts are Agent-scoped.");

            Check.Equal(ProfileError.InvalidRequest, (await store.SetFactAsync(Scope(), " ", "x", "user", Now, CancellationToken.None)).Error, "An empty durable key is invalid.");
            Check.Equal(ProfileError.InvalidRequest, (await store.SetFactAsync(Scope(), "k", "x", "user", default, CancellationToken.None)).Error, "A default durable clock is invalid.");
        }

        await using (var restarted = new PostgresProfileStore(connectionString))
        {
            ProfileFact? fact = await restarted.GetFactAsync(Scope(), "timezone", CancellationToken.None);
            Check.Equal("Asia/Shanghai", fact?.Value, "The durable fact survives a store restart.");
            Check.Equal(2L, fact?.Version, "The durable fact version survives a restart.");
        }
    }

    public static async Task PluginReviewAndCapabilityGatesAsync(string connectionString)
    {
        await using var store = new PostgresProfileStore(connectionString);
        PluginManifest manifest = Manifest(capabilities: ["workspace.read"]);
        var approvedCapabilities = new HashSet<string> { "workspace.read" };
        var allowedProtocols = new HashSet<string> { "1.0" };

        Check.Equal(
            ProfileError.Denied,
            (await store.InstallPluginAsync(Scope(), manifest with { Reviewed = false }, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "An unreviewed durable plugin is denied.");
        Check.Equal(
            ProfileError.Denied,
            (await store.InstallPluginAsync(Scope(), manifest with { ProtocolVersion = "2.0" }, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "A disallowed durable protocol is denied.");
        Check.Equal(
            ProfileError.Denied,
            (await store.InstallPluginAsync(Scope(), manifest with { Capabilities = new HashSet<string> { "shell" } }, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "An unapproved durable capability is denied.");
        Check.Equal(
            ProfileError.InvalidRequest,
            (await store.InstallPluginAsync(Scope(), manifest with { ContentHash = "bad" }, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "An invalid durable content hash is rejected.");
        Check.Equal(
            ProfileError.None,
            (await store.InstallPluginAsync(Scope(), manifest, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "A reviewed durable plugin is installed.");
        Check.Equal(
            ProfileError.Duplicate,
            (await store.InstallPluginAsync(Scope(), manifest, approvedCapabilities, allowedProtocols, Now, CancellationToken.None)).Error,
            "A duplicate durable plugin id is rejected.");
    }

    public static async Task PluginLifecycleAndIsolationAsync(string connectionString)
    {
        PluginManifest manifest = Manifest(capabilities: ["workspace.read"]);
        await using (var store = new PostgresProfileStore(connectionString))
        {
            Check.Equal(
                ProfileError.None,
                (await store.InstallPluginAsync(
                    Scope(),
                    manifest,
                    new HashSet<string> { "workspace.read" },
                    new HashSet<string> { "1.0" },
                    Now,
                    CancellationToken.None)).Error,
                "The durable plugin is installed.");
            Check.True(!await store.AuthorizePluginAsync(Scope(), PluginId, "workspace.read", CancellationToken.None), "An installed-but-disabled durable plugin has no capability.");
            Check.Equal(
                ProfileError.None,
                (await store.SetPluginStateAsync(Scope(), PluginId, PluginState.Enabled, Now.AddMinutes(1), CancellationToken.None)).Error,
                "The durable plugin is enabled.");
            Check.True(await store.AuthorizePluginAsync(Scope(), PluginId, "workspace.read", CancellationToken.None), "An enabled durable capability is authorized.");
            Check.True(!await store.AuthorizePluginAsync(Scope(), PluginId, "shell", CancellationToken.None), "An undeclared durable capability is denied.");
            Check.True(!await store.AuthorizePluginAsync(new ProfileScope("other-owner", AgentId), PluginId, "workspace.read", CancellationToken.None), "Another durable owner cannot use the plugin.");
            Check.True(!await store.AuthorizePluginAsync(new ProfileScope(Owner, Guid.NewGuid()), PluginId, "workspace.read", CancellationToken.None), "Another durable Agent cannot use the plugin.");

            Check.Equal(
                ProfileError.None,
                (await store.SetPluginStateAsync(Scope(), PluginId, PluginState.Disabled, Now.AddMinutes(2), CancellationToken.None)).Error,
                "The durable plugin is disabled.");
            Check.True(!await store.AuthorizePluginAsync(Scope(), PluginId, "workspace.read", CancellationToken.None), "A disabled durable plugin has no capability.");
            Check.Equal(
                ProfileError.None,
                (await store.SetPluginStateAsync(Scope(), PluginId, PluginState.Revoked, Now.AddMinutes(3), CancellationToken.None)).Error,
                "The durable plugin is revoked.");
            Check.Equal(
                ProfileError.Denied,
                (await store.SetPluginStateAsync(Scope(), PluginId, PluginState.Enabled, Now.AddMinutes(4), CancellationToken.None)).Error,
                "A revoked durable plugin cannot be re-enabled.");
            Check.Equal(
                ProfileError.None,
                (await store.SetPluginStateAsync(Scope(), PluginId, PluginState.Revoked, Now.AddMinutes(5), CancellationToken.None)).Error,
                "Durable revocation is idempotent.");
            Check.Equal(
                ProfileError.NotFound,
                (await store.SetPluginStateAsync(Scope(), Guid.NewGuid(), PluginState.Enabled, Now, CancellationToken.None)).Error,
                "An unknown durable plugin is not found.");
        }

        await using (var restarted = new PostgresProfileStore(connectionString))
        {
            Check.True(!await restarted.AuthorizePluginAsync(Scope(), PluginId, "workspace.read", CancellationToken.None), "The durable revocation survives a store restart.");
            Check.Equal(
                ProfileError.Denied,
                (await restarted.SetPluginStateAsync(Scope(), PluginId, PluginState.Enabled, Now.AddMinutes(6), CancellationToken.None)).Error,
                "The durable revoked state cannot be reopened after a restart.");
        }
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
