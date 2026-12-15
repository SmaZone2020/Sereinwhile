using System.Text;
using Sereinwhile.Cognition.Postgres;
using Sereinwhile.Communication.Postgres;
using Sereinwhile.Evolution.Postgres;
using Sereinwhile.Exploration.Postgres;
using Sereinwhile.Memory.Postgres;
using Sereinwhile.Outbox;
using Sereinwhile.Persistence;
using Sereinwhile.Profile.Postgres;
using Sereinwhile.Scheduler;
using Sereinwhile.Tasks.Postgres;
using Sereinwhile.WorldModel.Postgres;

namespace Sereinwhile.Schema;

/// <summary>
/// The single ordered migration catalog for Host startup and Admin migration.
/// EF Core control-plane/chat migrations run first through their existing history
/// table; SQL-managed schemas are tracked here. Individual schema classes keep
/// their idempotent ApplyAsync methods for existing fixtures and tests.
/// </summary>
public static class HostSchemaMigrations
{
    public static IReadOnlyList<SchemaMigrationDefinition> All { get; } =
    [
        Resource(1, "owner-auth", typeof(OwnerAuthSchema), "Sereinwhile.Persistence.Sql.0002-owner-auth.sql"),
        Resource(2, "memory", typeof(MemorySchema), "Sereinwhile.Memory.Postgres.Sql.0001-memory.sql"),
        Resource(3, "profile", typeof(ProfileSchema), "Sereinwhile.Profile.Postgres.Sql.0001-profile.sql"),
        Resource(4, "world", typeof(WorldSchema), "Sereinwhile.WorldModel.Postgres.Sql.0001-world.sql"),
        Resource(5, "tasks", typeof(TaskSchema), "Sereinwhile.Tasks.Postgres.Sql.0001-tasks.sql"),
        Resource(6, "evolution", typeof(EvolutionSchema), "Sereinwhile.Evolution.Postgres.Sql.0001-evolution.sql"),
        Resource(7, "radar", typeof(RadarSchema), "Sereinwhile.Exploration.Postgres.Sql.0001-radar.sql"),
        Resource(8, "cognition", typeof(CognitiveSchema), "Sereinwhile.Cognition.Postgres.Sql.0001-cognition.sql"),
        Resource(9, "outbox", typeof(OutboxSchema), "Sereinwhile.Outbox.Sql.0001-outbox.sql"),
        Resource(10, "inbox", typeof(InboxSchema), "Sereinwhile.Communication.Postgres.Sql.0001-inbox.sql"),
        Resource(11, "scheduler", typeof(SchedulerSchema), "Sereinwhile.Scheduler.Sql.0001-scheduler.sql"),
        Resource(12, "host-audit", typeof(HostAuditSchema), "Sereinwhile.Persistence.Sql.0003-host-audit.sql"),
        Resource(13, "chat-images", typeof(ChatImageSchema), "Sereinwhile.Persistence.Sql.0004-chat-images.sql"),
        Resource(14, "autonomy-settings", typeof(HostAutonomySchema), HostAutonomySchema.ResourceName),
        Resource(15, "cognitive-motivation", typeof(CognitiveMotivationSchema), CognitiveMotivationSchema.ResourceName),
        Resource(16, "tool-memory-autonomy", typeof(HostToolMemorySchema), HostToolMemorySchema.ResourceName),
        Resource(17, "plugins-studios", typeof(HostStudioSchema), HostStudioSchema.ResourceName),
        Resource(18, "communication-workspace-radar", typeof(HostCommunicationWorkspaceSchema), HostCommunicationWorkspaceSchema.ResourceName),
    ];

    public static async Task<SchemaMigrationResult> ApplyAsync(
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        await AgentControlStore.MigrateAsync(connectionString, cancellationToken).ConfigureAwait(false);
        return await SchemaMigrationRunner.ApplyAsync(connectionString, All, cancellationToken).ConfigureAwait(false);
    }

    private static SchemaMigrationDefinition Resource(
        int version,
        string name,
        Type owner,
        string resourceName) =>
        new(
            version,
            name,
            async cancellationToken =>
            {
                await using Stream stream = owner.Assembly.GetManifestResourceStream(resourceName)
                    ?? throw new SchemaMigrationException(
                        $"The embedded schema resource '{resourceName}' for migration {version} '{name}' is missing.");
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            });
}
