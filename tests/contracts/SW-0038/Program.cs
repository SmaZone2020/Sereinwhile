using SW0038.OutboxChecks;

string connectionString = Environment.GetEnvironmentVariable("SW0038_CONNECTION_STRING")
    ?? throw new InvalidOperationException("SW0038_CONNECTION_STRING is required.");
await OutboxChecks.RunAsync(connectionString).ConfigureAwait(false);
Console.WriteLine("PASS SW-0038 outbox consumer: claim, receipt, effect, redelivery, failure, retry and concurrency");
Console.WriteLine("PASS SW-0038 outbox producer: write, duplicate and validation");
Console.WriteLine("SW-0038 outbox checks passed (2 groups).");
