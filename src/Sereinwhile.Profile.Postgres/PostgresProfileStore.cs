using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Profile.Postgres;

/// <summary>
/// PostgreSQL-backed profile, persona and plugin store over the SW-0021 schema.
/// The caller applies the schema; this adapter performs no migration. Plugin
/// transitions lock the installation row; facts use an atomic versioned upsert.
/// </summary>
public sealed class PostgresProfileStore : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresProfileStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<ProfileResult> ReplacePersonaAsync(
        ProfileScope scope,
        Persona persona,
        IReadOnlySet<string> ownerPermissions,
        string approvedBy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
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

        if (!persona.RequestedPermissions.All(capability => ownerPermissions.Contains(capability)))
        {
            return Error(ProfileError.Denied, "persona requests a permission the owner did not grant");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.profile_persona (
                owner_user_id, agent_id, persona_id, name, tone, instructions,
                requested_permissions, approved_by, activated_at, version)
            VALUES (
                @owner, @agent, @persona, @name, @tone, @instructions,
                @permissions, @approvedBy, @activatedAt, 1)
            ON CONFLICT (owner_user_id, agent_id) DO UPDATE SET
                persona_id = EXCLUDED.persona_id,
                name = EXCLUDED.name,
                tone = EXCLUDED.tone,
                instructions = EXCLUDED.instructions,
                requested_permissions = EXCLUDED.requested_permissions,
                approved_by = EXCLUDED.approved_by,
                activated_at = EXCLUDED.activated_at,
                version = 1
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("persona", persona.PersonaId);
        command.Parameters.AddWithValue("name", persona.Name);
        command.Parameters.AddWithValue("tone", persona.Tone);
        command.Parameters.Add(new NpgsqlParameter("instructions", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = persona.Instructions.ToArray(),
        });
        command.Parameters.Add(new NpgsqlParameter("permissions", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = persona.RequestedPermissions.ToArray(),
        });
        command.Parameters.AddWithValue("approvedBy", approvedBy);
        AddTimestamp(command, "activatedAt", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new ProfileResult(
            ProfileError.None,
            Persona: new PersonaState(persona, now, Version: 1),
            Detail: "persona activated without changing permissions");
    }

    public async ValueTask<PersonaState?> GetPersonaAsync(
        ProfileScope scope,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope))
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT persona_id, name, tone, instructions, requested_permissions, activated_at, version
            FROM sereinwhile.profile_persona
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection);
        AddScope(command, scope);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new PersonaState(
            new Persona(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetFieldValue<string[]>(3),
                new HashSet<string>(reader.GetFieldValue<string[]>(4), StringComparer.Ordinal)),
            ToOffset(reader.GetDateTime(5)),
            reader.GetInt64(6));
    }

    public async ValueTask<ProfileResult> SetFactAsync(
        ProfileScope scope,
        string key,
        string value,
        string source,
        DateTimeOffset now,
        CancellationToken cancellationToken)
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

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.profile_fact (
                owner_user_id, agent_id, fact_key, value, source, updated_at, version)
            VALUES (@owner, @agent, @key, @value, @source, @updatedAt, 1)
            ON CONFLICT (owner_user_id, agent_id, fact_key) DO UPDATE SET
                value = EXCLUDED.value,
                source = EXCLUDED.source,
                updated_at = EXCLUDED.updated_at,
                version = sereinwhile.profile_fact.version + 1
            RETURNING version
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("value", value);
        command.Parameters.AddWithValue("source", source);
        AddTimestamp(command, "updatedAt", now);
        object? version = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return new ProfileResult(
            ProfileError.None,
            Fact: new ProfileFact(key, value, source, now, Convert.ToInt64(version)),
            Detail: "fact stored");
    }

    public async ValueTask<ProfileFact?> GetFactAsync(
        ProfileScope scope,
        string key,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT value, source, updated_at, version
            FROM sereinwhile.profile_fact
            WHERE owner_user_id = @owner AND agent_id = @agent AND fact_key = @key
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("key", key);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ProfileFact(key, reader.GetString(0), reader.GetString(1), ToOffset(reader.GetDateTime(2)), reader.GetInt64(3))
            : null;
    }

    public async ValueTask<IReadOnlyList<ProfileFact>> ListFactsAsync(
        ProfileScope scope,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope))
        {
            return Array.Empty<ProfileFact>();
        }

        var facts = new List<ProfileFact>();
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT fact_key, value, source, updated_at, version
            FROM sereinwhile.profile_fact
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY fact_key
            LIMIT 64
            """,
            connection);
        AddScope(command, scope);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            facts.Add(new ProfileFact(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ToOffset(reader.GetDateTime(3)),
                reader.GetInt64(4)));
        }

        return facts;
    }

    public async ValueTask<ProfileResult> InstallPluginAsync(
        ProfileScope scope,
        PluginManifest manifest,
        IReadOnlySet<string> approvedCapabilities,
        IReadOnlySet<string> allowedProtocols,
        DateTimeOffset now,
        CancellationToken cancellationToken)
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

        if (!manifest.Capabilities.All(capability => approvedCapabilities.Contains(capability)))
        {
            return Error(ProfileError.Denied, "plugin requests an unapproved capability");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.profile_plugin (
                owner_user_id, agent_id, plugin_id, plugin_version, content_hash,
                protocol_version, capabilities, state, updated_at, revision)
            VALUES (
                @owner, @agent, @plugin, @version, @contentHash,
                @protocolVersion, @capabilities, 'Installed', @updatedAt, 1)
            ON CONFLICT (owner_user_id, agent_id, plugin_id) DO NOTHING
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("plugin", manifest.PluginId);
        command.Parameters.AddWithValue("version", manifest.Version);
        command.Parameters.AddWithValue("contentHash", manifest.ContentHash);
        command.Parameters.AddWithValue("protocolVersion", manifest.ProtocolVersion);
        command.Parameters.Add(new NpgsqlParameter("capabilities", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = manifest.Capabilities.ToArray(),
        });
        AddTimestamp(command, "updatedAt", now);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
        {
            return Error(ProfileError.Duplicate, "plugin is already installed");
        }

        return new ProfileResult(
            ProfileError.None,
            Plugin: new PluginInstallation(
                manifest.PluginId,
                PluginState.Installed,
                manifest.Version,
                new HashSet<string>(manifest.Capabilities, StringComparer.Ordinal),
                now,
                Revision: 1),
            Detail: "plugin installed");
    }

    public async ValueTask<ProfileResult> SetPluginStateAsync(
        ProfileScope scope,
        Guid pluginId,
        PluginState state,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || pluginId == Guid.Empty || now == default || !Enum.IsDefined(state))
        {
            return Error(ProfileError.InvalidRequest, "invalid plugin state request");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        PluginInstallation? plugin = await ReadPluginForUpdateAsync(connection, transaction, scope, pluginId, cancellationToken)
            .ConfigureAwait(false);
        if (plugin is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(ProfileError.NotFound, "plugin not found");
        }

        if (plugin.State == PluginState.Revoked && state != PluginState.Revoked)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(ProfileError.Denied, "revoked plugin cannot be re-enabled");
        }

        if (plugin.State == state)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ProfileResult(ProfileError.None, Plugin: plugin, Detail: "state unchanged");
        }

        if (state == PluginState.Installed)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(ProfileError.InvalidRequest, "installed state cannot be re-entered");
        }

        await using (var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.profile_plugin
            SET state = @state, updated_at = @updatedAt, revision = revision + 1
            WHERE owner_user_id = @owner AND agent_id = @agent AND plugin_id = @plugin
            """,
            connection,
            transaction))
        {
            AddScope(command, scope);
            command.Parameters.AddWithValue("plugin", pluginId);
            command.Parameters.AddWithValue("state", state.ToString());
            AddTimestamp(command, "updatedAt", now);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        PluginInstallation updated = plugin with
        {
            State = state,
            UpdatedAt = now,
            Revision = plugin.Revision + 1,
        };
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ProfileResult(ProfileError.None, Plugin: updated, Detail: "plugin state changed");
    }

    public async ValueTask<bool> AuthorizePluginAsync(
        ProfileScope scope,
        Guid pluginId,
        string capability,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || pluginId == Guid.Empty || string.IsNullOrWhiteSpace(capability))
        {
            return false;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT state, capabilities
            FROM sereinwhile.profile_plugin
            WHERE owner_user_id = @owner AND agent_id = @agent AND plugin_id = @plugin
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("plugin", pluginId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        return string.Equals(reader.GetString(0), nameof(PluginState.Enabled), StringComparison.Ordinal)
            && reader.GetFieldValue<string[]>(1).Contains(capability, StringComparer.Ordinal);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task<PluginInstallation?> ReadPluginForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProfileScope scope,
        Guid pluginId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT plugin_version, state, capabilities, updated_at, revision
            FROM sereinwhile.profile_plugin
            WHERE owner_user_id = @owner AND agent_id = @agent AND plugin_id = @plugin
            FOR UPDATE
            """,
            connection,
            transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("plugin", pluginId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new PluginInstallation(
            pluginId,
            Enum.Parse<PluginState>(reader.GetString(1)),
            reader.GetString(0),
            new HashSet<string>(reader.GetFieldValue<string[]>(2), StringComparer.Ordinal),
            ToOffset(reader.GetDateTime(3)),
            reader.GetInt64(4));
    }

    private static void AddScope(NpgsqlCommand command, ProfileScope scope)
    {
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
    }

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static ProfileResult Error(ProfileError error, string detail) =>
        new(error, Detail: detail);

    private static bool ValidateScope(ProfileScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty;
}
