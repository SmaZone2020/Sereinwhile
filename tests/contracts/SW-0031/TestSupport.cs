using System.Globalization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.ModelProvider;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;

namespace SW0031.ModelProviderChecks;

internal static class Fixtures
{
    public static readonly DateTimeOffset Start = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset GrantExpiry = Start.AddDays(300);
    public static readonly Uri Endpoint = new("http://synthetic.local/v1/chat/completions");

    public const string Owner = "owner-sw0031";
    public const string Capability = "model.completion";
    public const string Operation = "invoke";
    public const string Purpose = "user-interaction";
    public const string Provider = "openai-compatible";
    public const string ModelId = "fixture-model";
    public const string SecretKeyName = "SEREINWHILE_SW0031_API_KEY";
    public const string CredentialSentinel = "sk-sw0031-SENTINEL-9d2f";
    public const long InputUnitsPerMillionTokens = 1_000_000;
    public const long OutputUnitsPerMillionTokens = 2_000_000;
    public const int MaxOutputTokens = 100;
    public const long DefaultReservationUnits = 217;

    public static readonly Guid AgentSettlement = Guid.Parse("22222222-2222-4222-8222-222222222201");
    public static readonly Guid AgentMissingUsage = Guid.Parse("22222222-2222-4222-8222-222222222202");
    public static readonly Guid AgentMalformedUsage = Guid.Parse("22222222-2222-4222-8222-222222222203");
    public static readonly Guid AgentProviderError = Guid.Parse("22222222-2222-4222-8222-222222222204");
    public static readonly Guid AgentTimeout = Guid.Parse("22222222-2222-4222-8222-222222222205");
    public static readonly Guid AgentCancellation = Guid.Parse("22222222-2222-4222-8222-222222222206");
    public static readonly Guid AgentConcurrency = Guid.Parse("22222222-2222-4222-8222-222222222207");
    public static readonly Guid AgentRouteMissing = Guid.Parse("22222222-2222-4222-8222-222222222208");
    public static readonly Guid AgentRestart = Guid.Parse("22222222-2222-4222-8222-222222222209");

    public static ModelProviderRoute Route => new(
        Provider,
        ModelId,
        Endpoint,
        SecretKeyName,
        new ModelPrice(InputUnitsPerMillionTokens, OutputUnitsPerMillionTokens));

    public static AgentModelConfiguration Model => new(Provider, ModelId, SecretKeyName);

    public static GrantDefinition Grant(string grantId) => new(
        grantId,
        Capability,
        Operation,
        Purpose,
        ResourceScope.ForScope("local"),
        GrantExpiry,
        ApprovalMode.PreApproved);

    public static BudgetAllocationDefinition Budget(long limitUnits = 1_000) =>
        new(BudgetCategory.UserInteraction, limitUnits);

    public static CreateAgentCommand Create(
        string ownerUserId,
        Guid agentId,
        string name,
        long budget,
        AgentModelConfiguration? model = null) => new(
            ownerUserId,
            agentId,
            $"cmd-{agentId:N}-create",
            name,
            model ?? Model,
            [Grant($"grant-{agentId:N}")],
            [Budget(budget)]);

    public static AuthorizationRequest Request(
        string ownerUserId,
        Guid agentId,
        string requestId,
        BudgetCategory category = BudgetCategory.UserInteraction,
        int policyVersion = 1,
        ApprovalMode approvalMode = ApprovalMode.PreApproved) => new(
            requestId,
            ownerUserId,
            agentId.ToString("D", CultureInfo.InvariantCulture),
            Capability,
            Operation,
            Purpose,
            ResourceScope.ForScope("local"),
            approvalMode,
            policyVersion,
            category);

    public static ModelChatRequest Chat(string text = "hello", int maxOutputTokens = MaxOutputTokens) =>
        new([new ModelMessage("user", text)], maxOutputTokens);

    public static ModelExecutionCommand Command(
        Guid agentId,
        string requestId,
        string idempotencyKey,
        ModelChatRequest? chat = null,
        TimeSpan? deadline = null) => new(
            Owner,
            agentId,
            Request(Owner, agentId, requestId),
            chat ?? Chat(),
            idempotencyKey,
            deadline ?? TimeSpan.FromSeconds(10));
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

    public TestIdGenerator(string tag)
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
}

internal sealed class Harness
{
    private Harness(
        string connectionString,
        TestClock clock,
        TestIdGenerator ids,
        IModelProvider provider,
        ModelProviderRoute route,
        IExecutionLedgerStore? ledger)
    {
        ConnectionString = connectionString;
        Clock = clock;
        Ids = ids;
        Store = new AgentControlStore(connectionString);
        Control = new AgentControlService(Store, clock, ids);
        Ledger = ledger ?? new ExecutionLedgerStore(connectionString);
        Provider = provider;
        Execution = new ModelExecutionService(
            Store,
            Ledger,
            provider,
            new ConfiguredProviderRouteResolver([route]),
            new EnvironmentProviderSecretResolver(),
            clock,
            ids);
    }

    public string ConnectionString { get; }

    public TestClock Clock { get; }

    public TestIdGenerator Ids { get; }

    public AgentControlStore Store { get; }

    public AgentControlService Control { get; }

    public IExecutionLedgerStore Ledger { get; }

    public IModelProvider Provider { get; }

    public ModelExecutionService Execution { get; }

    public static Harness Create(
        string connectionString,
        IModelProvider provider,
        TestClock? clock = null,
        TestIdGenerator? ids = null,
        ModelProviderRoute? route = null,
        IExecutionLedgerStore? ledger = null) =>
        new(
            connectionString,
            clock ?? new TestClock(),
            ids ?? new TestIdGenerator("checks"),
            provider,
            route ?? Fixtures.Route,
            ledger);

    public async Task CreateAvailableAsync(Guid agentId, string name, long budget)
    {
        AgentCommandResult created = await Control.CreateAgentAsync(
            Fixtures.Create(Fixtures.Owner, agentId, name, budget));
        Check.True(created.Succeeded, $"{name}: the Agent is created ({created.Error}).");
        AgentCommandResult resumed = await Control.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                Fixtures.Owner,
                agentId,
                $"cmd-{agentId:N}-resume",
                1,
                AgentControlOperation.Resume));
        Check.True(resumed.Succeeded, $"{name}: the Agent is available ({resumed.Error}).");
    }
}

/// <summary>
/// Test-only ledger decorator that fails the first settlement write after the
/// provider-validated usage receipt has already committed. It simulates a process
/// or database interruption between receipt persistence and settlement so the
/// restart fixture can prove recovery settles only from the stored receipt.
/// </summary>
internal sealed class SettlementInterruptingLedgerStore : IExecutionLedgerStore
{
    private readonly ExecutionLedgerStore _inner;
    private int _remainingSettlementFailures;

    public SettlementInterruptingLedgerStore(string connectionString, int settlementFailures = 1)
    {
        _inner = new ExecutionLedgerStore(connectionString);
        _remainingSettlementFailures = settlementFailures;
    }

    public async Task<IExecutionLedgerTransaction> BeginAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default)
    {
        IExecutionLedgerTransaction inner = await _inner
            .BeginAsync(ownerUserId, agentId, category, cancellationToken)
            .ConfigureAwait(false);
        return new Transaction(inner, this);
    }

    public Task<BudgetLedgerState?> ReadAsync(
        string ownerUserId,
        Guid agentId,
        BudgetCategory category,
        CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(ownerUserId, agentId, category, cancellationToken);

    private bool ConsumeSettlementFailure() =>
        Interlocked.Decrement(ref _remainingSettlementFailures) >= 0;

    private sealed class Transaction : IExecutionLedgerTransaction
    {
        private readonly IExecutionLedgerTransaction _inner;
        private readonly SettlementInterruptingLedgerStore _store;

        public Transaction(IExecutionLedgerTransaction inner, SettlementInterruptingLedgerStore store)
        {
            _inner = inner;
            _store = store;
        }

        public Task<LedgerAgentGate> LockAgentAsync(CancellationToken cancellationToken = default) =>
            _inner.LockAgentAsync(cancellationToken);

        public Task<BudgetLedgerState> LoadOrCreatePartitionAsync(
            long allocationLimitUnits,
            CancellationToken cancellationToken = default) =>
            _inner.LoadOrCreatePartitionAsync(allocationLimitUnits, cancellationToken);

        public Task<LedgerReservationOutcome> SaveReservationAsync(
            BudgetLedgerState state,
            BudgetLedgerReservation reservation,
            CancellationToken cancellationToken = default) =>
            _inner.SaveReservationAsync(state, reservation, cancellationToken);

        public Task<BudgetLedgerState?> LockReservationAsync(
            string reservationId,
            CancellationToken cancellationToken = default) =>
            _inner.LockReservationAsync(reservationId, cancellationToken);

        public Task<LedgerUsageReceipt?> ReadUsageReceiptAsync(
            string reservationId,
            CancellationToken cancellationToken = default) =>
            _inner.ReadUsageReceiptAsync(reservationId, cancellationToken);

        public Task<LedgerUsageReceiptOutcome> SaveUsageReceiptAsync(
            LedgerUsageReceipt receipt,
            CancellationToken cancellationToken = default) =>
            _inner.SaveUsageReceiptAsync(receipt, cancellationToken);

        public Task<LedgerSettlementOutcome> SettleAsync(
            string reservationId,
            long actualUnits,
            CancellationToken cancellationToken = default)
        {
            if (_store.ConsumeSettlementFailure())
            {
                throw new ExecutionLedgerStoreException(
                    "Synthetic interruption after the usage receipt was committed.");
            }

            return _inner.SettleAsync(reservationId, actualUnits, cancellationToken);
        }

        public Task CommitAsync(CancellationToken cancellationToken = default) =>
            _inner.CommitAsync(cancellationToken);

        public Task RollbackAsync(CancellationToken cancellationToken = default) =>
            _inner.RollbackAsync(cancellationToken);

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}

internal sealed record ExecutionOutcome(
    ModelExecutionStarted? Started,
    ModelExecutionCompleted? Completed,
    ModelExecutionFailure? Failure,
    IReadOnlyList<string> Deltas);

internal static class Execution
{
    public static async Task<ExecutionOutcome> RunAsync(
        IAsyncEnumerable<ModelExecutionEvent> events,
        CancellationToken cancellationToken = default)
    {
        ModelExecutionStarted? started = null;
        ModelExecutionCompleted? completed = null;
        ModelExecutionFailure? failure = null;
        var deltas = new List<string>();
        await foreach (ModelExecutionEvent item in events.WithCancellation(cancellationToken))
        {
            switch (item)
            {
                case ModelExecutionStarted value:
                    started = value;
                    break;
                case ModelExecutionDelta value:
                    deltas.Add(value.Text);
                    break;
                case ModelExecutionCompleted value:
                    completed = value;
                    break;
                case ModelExecutionFailed value:
                    failure = value.Failure;
                    break;
            }
        }

        return new ExecutionOutcome(started, completed, failure, deltas);
    }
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

    public static void Sequence(
        IReadOnlyList<PolicyAction> expected,
        IReadOnlyList<PolicyAuditEvent> audit,
        string message)
    {
        var actual = audit.Select(item => item.Action).ToArray();
        if (!expected.SequenceEqual(actual))
        {
            throw new CheckFailedException(
                $"{message} (expected {string.Join(",", expected)}, actual {string.Join(",", actual)})");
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
        "budget_partition",
        "budget_reservation",
        "budget_usage_receipt",
    ];

    public static async Task<long> CountEverywhereAsync(
        string connectionString,
        string needle,
        CancellationToken cancellationToken = default)
    {
        long total = 0;
        foreach (string table in Tables)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM sereinwhile.{table} AS t WHERE strpos(to_jsonb(t)::text, @needle) > 0",
                connection);
            command.Parameters.AddWithValue("needle", needle);
            object? value = await command.ExecuteScalarAsync(cancellationToken);
            total += Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        return total;
    }

    public static async Task<long> CountRowsAsync(
        string connectionString,
        string table,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT count(*) FROM sereinwhile.{table}",
            connection);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
