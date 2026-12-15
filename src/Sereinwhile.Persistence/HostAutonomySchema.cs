namespace Sereinwhile.Persistence;

/// <summary>
/// Embedded SQL resource markers for the SW-0070 autonomy settings and durable
/// cognitive motivation migrations. The ordered Host migration catalog owns
/// applying these forward-only scripts.
/// </summary>
public static class HostAutonomySchema
{
    public const string ResourceName = "Sereinwhile.Persistence.Sql.0005-autonomy-settings.sql";
}

public static class CognitiveMotivationSchema
{
    public const string ResourceName = "Sereinwhile.Persistence.Sql.0006-cognitive-motivation.sql";
}

public static class HostToolMemorySchema
{
    public const string ResourceName = "Sereinwhile.Persistence.Sql.0007-tool-memory.sql";
}

public static class HostStudioSchema
{
    public const string ResourceName = "Sereinwhile.Persistence.Sql.0008-studios-plugins.sql";
}

public static class HostCommunicationWorkspaceSchema
{
    public const string ResourceName = "Sereinwhile.Persistence.Sql.0009-communication-workspace-radar.sql";
}
