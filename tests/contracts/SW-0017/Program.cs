using Sereinwhile.Persistence;
using SW0017.ChatChecks;

string connectionString = Environment.GetEnvironmentVariable("SW0017_CONNECTION_STRING")
    ?? throw new CheckFailedException("SW0017_CONNECTION_STRING is required.");
string mode = args.FirstOrDefault() ?? "seed";
try
{
    if (mode == "migration")
    {
        await MigrationChecks.RunAsync(connectionString);
        Console.WriteLine("SW-0017 migration checks passed.");
        return 0;
    }

    await AgentControlStore.MigrateAsync(connectionString);
    switch (mode)
    {
        case "seed":
            await SeedChecks.RunAsync(connectionString);
            break;
        case "verify":
            await RestartChecks.RunAsync(connectionString);
            break;
        default:
            throw new CheckFailedException($"Unknown mode '{mode}'.");
    }

    Console.WriteLine("SW-0017 chat checks passed.");
    return 0;
}
catch (CheckFailedException exception)
{
    Console.Error.WriteLine($"FAIL  {exception.Message}");
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FAIL  unexpected {exception.GetType().Name}: {exception.Message}");
    return 1;
}
