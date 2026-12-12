using Sereinwhile.Persistence;

namespace SW0013.AgentControlChecks;

internal static class Program
{
    private const string ConnectionVariable = "SW0013_CONNECTION_STRING";

    public static async Task<int> Main(string[] args)
    {
        string? connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine($"SW-0013: {ConnectionVariable} must point at the disposable test database.");
            return 2;
        }

        if (args.Length != 1 || args[0] is not ("seed" or "verify"))
        {
            Console.Error.WriteLine("SW-0013: expected exactly one mode argument: seed or verify.");
            return 2;
        }

        try
        {
            if (args[0] == "seed")
            {
                await AgentControlStore.MigrateAsync(connectionString);
                Console.WriteLine("PASS  migration applied to a disposable database");

                var clock = new TestClock();
                var ids = new TestIdGenerator("seed");
                await IsolationChecks.RunIsolationAsync(connectionString, clock, ids);
                await IsolationChecks.RunIdempotencyAsync(connectionString, clock, ids);
                await ConcurrencyChecks.RunAsync(connectionString, clock, ids);
                await LifecycleChecks.RunLifecycleAsync(connectionString, clock, ids);
                await LifecycleChecks.RunPolicyAsync(connectionString, clock, ids);
                await SafetyChecks.RunSecretSafetyAsync(connectionString, clock, ids);
                await SafetyChecks.RunInvalidAndCancellationAsync(connectionString, clock, ids);
                await SafetyChecks.RunAuditAndExportAsync(connectionString, clock, ids);
                await RestartChecks.SeedAsync(connectionString, clock, ids);
                Console.WriteLine("SW-0013 seed phase complete.");
                return 0;
            }

            await AgentControlStore.MigrateAsync(connectionString);
            await RestartChecks.VerifyAsync(connectionString, new TestClock(), new TestIdGenerator("verify"));
            Console.WriteLine("SW-0013 restart verification complete.");
            return 0;
        }
        catch (CheckFailedException exception)
        {
            Console.Error.WriteLine($"SW-0013 FAIL: {exception.Message}");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"SW-0013 ERROR: {exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }
}
