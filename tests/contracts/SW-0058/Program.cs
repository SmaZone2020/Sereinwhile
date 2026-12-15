namespace Sereinwhile.Contracts.SW0058;

internal static class Program
{
    private static int _failures;

    private static async Task<int> Main()
    {
        await RunAsync("Radar HTTP source parsing, allowlist and failures", RadarHttpChecks.RunAsync)
            .ConfigureAwait(false);
        await RunAsync("model image input and reasoning effort contract", ModelInputChecks.RunAsync)
            .ConfigureAwait(false);
        await RunAsync("Host configuration and MCP registry validation", ConfigurationChecks.RunAsync)
            .ConfigureAwait(false);
        await RunAsync("model cognition strict proposal parsing", ModelCognitionChecks.RunAsync)
            .ConfigureAwait(false);

        Console.WriteLine(
            _failures == 0
                ? "SW-0058 offline contract checks passed."
                : $"SW-0058 offline contract checks failed: {_failures}.");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunAsync(string name, Func<Task> check)
    {
        try
        {
            await check().ConfigureAwait(false);
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception exception)
        {
            _failures++;
            Console.WriteLine($"FAIL  {name}: {exception.Message}");
        }
    }
}
