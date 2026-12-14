using System.Globalization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace SW0013.AgentControlChecks;

internal static class Fixtures
{
    public static readonly DateTimeOffset Start = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset GrantExpiry = Start.AddDays(300);

    public const string OwnerA = "owner-a";
    public const string OwnerB = "owner-b";
    public const string Capability = "model.completion";
    public const string Operation = "invoke";
    public const string Purpose = "user-interaction";
    public const string Provider = "openai";
    public const string ModelId = "gpt-4.1-mini";
    public const string AlternativeModelId = "gpt-4.1";
    public const string SecretKeyName = "SEREINWHILE_TEST_API_KEY";
    public const string CredentialSentinel = "sk-live-SENTINEL-4f2c9d";

    public static readonly Guid AgentAlpha = Guid.Parse("11111111-1111-4111-8111-111111111101");
    public static readonly Guid AgentBeta = Guid.Parse("11111111-1111-4111-8111-111111111102");
    public static readonly Guid AgentIdempotent = Guid.Parse("11111111-1111-4111-8111-111111111103");
    public static readonly Guid AgentConcurrent = Guid.Parse("11111111-1111-4111-8111-111111111104");
    public static readonly Guid AgentLifecycle = Guid.Parse("11111111-1111-4111-8111-111111111105");
    public static readonly Guid AgentPolicy = Guid.Parse("11111111-1111-4111-8111-111111111106");
    public static readonly Guid AgentSecret = Guid.Parse("11111111-1111-4111-8111-111111111107");
    public static readonly Guid AgentRejectedSecret = Guid.Parse("11111111-1111-4111-8111-111111111108");
    public static readonly Guid AgentRestart = Guid.Parse("11111111-1111-4111-8111-111111111109");
    public static readonly Guid AgentRestartRevoked = Guid.Parse("11111111-1111-4111-8111-11111111110a");
    public static readonly Guid AgentInvalid = Guid.Parse("11111111-1111-4111-8111-11111111110b");
    public static readonly Guid AgentCancelled = Guid.Parse("11111111-1111-4111-8111-11111111110c");
    public static readonly Guid AgentStoreFailure = Guid.Parse("11111111-1111-4111-8111-11111111110d");
    public static readonly Guid AgentRejectedModel = Guid.Parse("11111111-1111-4111-8111-11111111110e");
    public static readonly Guid AgentConfigureModel = Guid.Parse("11111111-1111-4111-8111-11111111110f");

    public static AgentModelConfiguration DefaultModel => new(Provider, ModelId, SecretKeyName);

    public static GrantDefinition Grant(
        string grantId,
        string capability = Capability,
        string operation = Operation,
        ApprovalMode approvalMode = ApprovalMode.PreApproved,
        DateTimeOffset? expiresAt = null) =>
        new(
            grantId,
            capability,
            operation,
            Purpose,
            ResourceScope.ForScope("local"),
            expiresAt ?? GrantExpiry,
            approvalMode);

    public static BudgetAllocationDefinition Budget(long limitUnits = 500) =>
        new(BudgetCategory.UserInteraction, limitUnits);

    public static CreateAgentCommand Create(
        string ownerUserId,
        Guid agentId,
        string commandId,
        string name,
        IReadOnlyList<GrantDefinition>? grants = null,
        IReadOnlyList<BudgetAllocationDefinition>? budgets = null,
        AgentModelConfiguration? model = null) =>
        new(
            ownerUserId,
            agentId,
            commandId,
            name,
            model ?? DefaultModel,
            grants ?? [Grant($"grant-{agentId:N}"[..20])],
            budgets ?? [Budget()]);

    public static AuthorizationRequest Request(
        string ownerUserId,
        Guid agentId,
        string requestId,
        string capability = Capability,
        BudgetCategory category = BudgetCategory.UserInteraction,
        int policyVersion = 1,
        ApprovalMode approvalMode = ApprovalMode.PreApproved) =>
        new(
            requestId,
            ownerUserId,
            agentId.ToString("D"),
            capability,
            Operation,
            Purpose,
            ResourceScope.ForScope("local"),
            approvalMode,
            policyVersion,
            category);
}

internal sealed class TestClock : IPolicyClock
{
    public DateTimeOffset UtcNow { get; set; } = Fixtures.Start;
}

internal sealed class TestIdGenerator : IPolicyIdGenerator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private readonly string _tag;

    public TestIdGenerator(string tag = "seed")
    {
        _tag = tag;
    }

    public string NextId(string prefix)
    {
        lock (_gate)
        {
            _counters.TryGetValue(prefix, out int value);
            value++;
            _counters[prefix] = value;
            return $"{prefix}-{_tag}-{value.ToString("D6", CultureInfo.InvariantCulture)}";
        }
    }

    public int Count(string prefix)
    {
        lock (_gate)
        {
            return _counters.TryGetValue(prefix, out int value) ? value : 0;
        }
    }
}

internal sealed class Harness
{
    private Harness(string connectionString, TestClock clock, TestIdGenerator ids)
    {
        ConnectionString = connectionString;
        Clock = clock;
        Ids = ids;
        Service = new AgentControlService(new AgentControlStore(connectionString), clock, ids);
    }

    public string ConnectionString { get; }

    public TestClock Clock { get; }

    public TestIdGenerator Ids { get; }

    public AgentControlService Service { get; }

    public static Harness Create(
        string connectionString,
        TestClock? clock = null,
        TestIdGenerator? ids = null) =>
        new(connectionString, clock ?? new TestClock(), ids ?? new TestIdGenerator());
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailedException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException($"{message} (expected {expected}, actual {actual})");
        }
    }
}

internal sealed class CheckFailedException(string message) : Exception(message);

internal static class DbScan
{
    private static readonly string[] Tables =
    [
        "agent_instance",
        "agent_grant",
        "agent_budget_allocation",
        "agent_command_receipt",
        "agent_audit_event",
    ];

    public static async Task<long> CountTextAsync(
        string connectionString,
        string table,
        string needle,
        CancellationToken cancellationToken = default)
    {
        if (!Tables.Contains(table, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown scan table.", nameof(table));
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT count(*) FROM sereinwhile.{table} AS t WHERE strpos(to_jsonb(t)::text, @needle) > 0",
            connection);
        command.Parameters.AddWithValue("needle", needle);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public static async Task<long> CountEverywhereAsync(
        string connectionString,
        string needle,
        CancellationToken cancellationToken = default)
    {
        long total = 0;
        foreach (string table in Tables)
        {
            total += await CountTextAsync(connectionString, table, needle, cancellationToken);
        }

        return total;
    }

    public static async Task<string?> ScalarAsync(
        string connectionString,
        string sql,
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public static string AuditText(AuditRecord audit) =>
        string.Join(
            "|",
            audit.AuditId,
            audit.OwnerUserId,
            audit.AgentId.ToString("D"),
            audit.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
            audit.Action,
            audit.Outcome,
            audit.PolicyError,
            audit.Version.ToString(CultureInfo.InvariantCulture),
            audit.Capability,
            audit.Operation,
            audit.GrantId,
            audit.RequestId,
            audit.AmountUnits.ToString(CultureInfo.InvariantCulture));
}
