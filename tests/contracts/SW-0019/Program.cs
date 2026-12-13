using SW0019.TaskChecks;

if (args.Contains("--mock-mcp-server", StringComparer.Ordinal))
{
    await MockMcpServer.RunAsync(args).ConfigureAwait(false);
    return;
}

var checks = new (string Name, Func<Task> Check)[]
{
    ("Bounded checkpoints and task lifecycle", () =>
    {
        TaskChecks.CheckpointsAndLifecycle();
        return Task.CompletedTask;
    }),
    ("Explicit tool grants", () =>
    {
        TaskChecks.ToolGrants();
        return Task.CompletedTask;
    }),
    ("External approval cards and decisions", () =>
    {
        TaskChecks.ExternalApprovalFlow();
        return Task.CompletedTask;
    }),
    ("Revocation, expiration and validation", () =>
    {
        TaskChecks.RevocationAndValidation();
        return Task.CompletedTask;
    }),
};

var asyncChecks = new (string Name, Func<Task> Check)[]
{
    ("MCP stdio handshake, paginated tools and calls", McpSkillChecks.McpHandshakeAndCallsAsync),
    ("MCP bounds, timeout and environment isolation", McpSkillChecks.McpBoundsAndIsolationAsync),
    ("Reviewed skill hash pinning and bounds", () =>
    {
        McpSkillChecks.ReviewedSkillCatalog();
        return Task.CompletedTask;
    }),
    ("Durable task service round trip", PersistenceChecks.DurableServiceRoundTripAsync),
};

foreach ((string name, Func<Task> check) in checks.Concat(asyncChecks))
{
    await check().ConfigureAwait(false);
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0019 task checks passed ({checks.Length + asyncChecks.Length} groups).");
