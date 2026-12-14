using Sereinwhile.Persistence;

namespace SW0031.ModelProviderChecks;

internal static class Program
{
    private const string ConnectionVariable = "SW0031_CONNECTION_STRING";

    public static async Task<int> Main(string[] args)
    {
        string? connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine($"SW-0031: {ConnectionVariable} must point at the disposable test database.");
            return 2;
        }

        if (args.Length != 1 || args[0] is not ("seed" or "verify"))
        {
            Console.Error.WriteLine("SW-0031: expected exactly one mode argument: seed or verify.");
            return 2;
        }

        Environment.SetEnvironmentVariable(Fixtures.SecretKeyName, Fixtures.CredentialSentinel);

        try
        {
            var clock = new TestClock();
            var ids = new TestIdGenerator(args[0]);
            await AgentControlStore.MigrateAsync(connectionString).ConfigureAwait(false);
            Console.WriteLine("PASS  migration applied to a disposable database");

            if (args[0] == "seed")
            {
                PolicyRestoreChecks.Run();
                await HttpAdapterChecks.RunAsync().ConfigureAwait(false);
                await ExecutionChecks.RunAsync(connectionString, clock, ids).ConfigureAwait(false);
                await RestartChecks.SeedAsync(connectionString, clock, ids).ConfigureAwait(false);
                Console.WriteLine("SW-0031 seed phase complete.");
                return 0;
            }

            await RestartChecks.VerifyAsync(connectionString, clock, ids).ConfigureAwait(false);
            Console.WriteLine("SW-0031 restart verification complete.");
            return 0;
        }
        catch (CheckFailedException exception)
        {
            Console.Error.WriteLine($"SW-0031 FAIL: {exception.Message}");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"SW-0031 ERROR: {exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }
}
