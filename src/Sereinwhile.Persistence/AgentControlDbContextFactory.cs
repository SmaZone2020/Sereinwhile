using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sereinwhile.Persistence;

/// <summary>
/// Design-time factory used only to scaffold migrations. It never contacts a
/// database during migration authoring and contains no real credential.
/// </summary>
public sealed class AgentControlDbContextFactory : IDesignTimeDbContextFactory<AgentControlDbContext>
{
    public AgentControlDbContext CreateDbContext(string[] args)
    {
        string connectionString = Environment.GetEnvironmentVariable("SW0013_DESIGN_CONNECTION")
            ?? "Host=127.0.0.1;Port=5432;Database=sereinwhile_design;Username=design";
        var options = new DbContextOptionsBuilder<AgentControlDbContext>()
            .UseNpgsql(
                connectionString,
                migrations => migrations.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
            .Options;
        return new AgentControlDbContext(options);
    }
}
