using Sereinwhile.Scheduler;
using SW0012.SchedulerChecks;

string connectionString = Environment.GetEnvironmentVariable("SW0012_CONNECTION_STRING")
    ?? throw new InvalidOperationException("SW0012_CONNECTION_STRING is required.");
string mode = args.FirstOrDefault() ?? "seed";
var store = new PostgresSchedulerStore(connectionString);
if (string.Equals(mode, "seed", StringComparison.Ordinal))
{
    await SchedulerChecks.RunSeedAsync(store).ConfigureAwait(false);
    Console.WriteLine("PASS SW-0012 seed: duplicate wake, lease, pause, budget contention and checkpoint");
}
else if (string.Equals(mode, "restart", StringComparison.Ordinal))
{
    await SchedulerChecks.RunRestartAsync(store).ConfigureAwait(false);
    Console.WriteLine("PASS SW-0012 restart: checkpoint and expired lease takeover");
}
else
{
    throw new ArgumentException($"Unknown SW-0012 mode '{mode}'.");
}

Console.WriteLine("SW-0012 scheduler checks passed.");
