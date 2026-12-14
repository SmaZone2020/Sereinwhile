using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Sereinwhile.ControlPlane;
using Sereinwhile.Memory;
using Sereinwhile.Memory.Postgres;
using Sereinwhile.Memory.Worker;
using Sereinwhile.Persistence;
using Sereinwhile.Policy;
using Sereinwhile.Scheduler;
using Sereinwhile.Schema;

namespace Sereinwhile.Admin;

internal sealed class AdminUsageException(string message) : Exception(message);

internal sealed class AdminStoreUnavailableException(string message) : Exception(message);

internal sealed record AdminConfig(string OwnerUserId, string ConnectionString)
{
    public static AdminConfig Load()
    {
        string owner = RequireEnvironment("SEREINWHILE_OWNER_USER_ID");
        string connection = RequireEnvironment("SEREINWHILE_DATABASE");
        return new AdminConfig(owner, connection);
    }

    private static string RequireEnvironment(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AdminUsageException($"{name} is required.");
        }

        return value.Trim();
    }
}

internal static class AdminCli
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] CreateOptions =
    [
        "agent-id",
        "command-id",
        "name",
        "provider",
        "model",
        "secret-key-name",
        "capability",
        "operation",
        "purpose",
        "scope",
        "expires-at",
        "approval-mode",
        "budget-category",
        "budget-limit",
        "grant-id",
    ];

    private static readonly string[] AgentOptions = ["agent"];
    private static readonly string[] VersionedAgentOptions = ["agent", "expected-version", "command-id"];

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintHelp();
            return 0;
        }

        string command = args[0].Trim().ToLowerInvariant();
        Dictionary<string, string?> options = ParseOptions(args.AsSpan(1));
        if (command == "help")
        {
            PrintHelp();
            return 0;
        }

        AdminConfig config = AdminConfig.Load();
        if (command == "recovery")
        {
            // The diagnostic must run before migrations: an old schema or a
            // migration-stopping duplicate is exactly what it may need to show.
            return await RecoveryAsync(config, options).ConfigureAwait(false);
        }

        if (command == "retention")
        {
            return await RetentionCommand.RunAsync(config, options).ConfigureAwait(false);
        }

        if (command == "reconcile")
        {
            return await ReconcileCommand.RunAsync(config, options).ConfigureAwait(false);
        }

        await HostSchemaMigrations.ApplyAsync(config.ConnectionString).ConfigureAwait(false);

        var store = new AgentControlStore(config.ConnectionString);
        var service = new AgentControlService(
            store,
            new SystemPolicyClock(),
            new GuidPolicyIdGenerator());

        return command switch
        {
            "list" => await ListAsync(service, config, options).ConfigureAwait(false),
            "show" => await ShowAsync(service, config, options).ConfigureAwait(false),
            "export" => await ExportAsync(service, config, options).ConfigureAwait(false),
            "audit" => await AuditAsync(service, config, options).ConfigureAwait(false),
            "create" => await CreateAsync(service, config, options).ConfigureAwait(false),
            "configure" => await ConfigureAsync(service, config, options).ConfigureAwait(false),
            "pause" => await ChangeStatusAsync(
                service,
                config,
                options,
                AgentControlOperation.Pause).ConfigureAwait(false),
            "resume" => await ChangeStatusAsync(
                service,
                config,
                options,
                AgentControlOperation.Resume).ConfigureAwait(false),
            "revoke" => await ChangeStatusAsync(
                service,
                config,
                options,
                AgentControlOperation.Revoke).ConfigureAwait(false),
            "dreaming" => await DreamingAsync(service, config, options).ConfigureAwait(false),
            "init" => await InitAsync(service, config, options).ConfigureAwait(false),
            _ => throw new AdminUsageException($"Unknown command '{command}'. Run 'help'."),
        };
    }

    private static async Task<int> ListAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options);
        AgentListResult result = await service.ListAgentsAsync(config.OwnerUserId).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return PrintFailure(result.Error, PolicyErrorCode.None);
        }

        if (result.Agents.Count == 0)
        {
            Console.WriteLine("No Agents.");
            return 0;
        }

        Console.WriteLine("AGENT_ID                              NAME                           STATUS      VERSION  MODEL");
        foreach (AgentSnapshot agent in result.Agents)
        {
            Console.WriteLine(
                $"{agent.AgentId,-36} {Truncate(agent.Name, 30),-30} {agent.Status,-11} {agent.Version,7}  "
                + $"{agent.Model.Provider}/{agent.Model.Model}");
        }

        return 0;
    }

    private static async Task<int> RecoveryAsync(
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options);
        var held = new List<HeldReservation>();
        var unfinalized = new List<UnfinalizedTurn>();
        var settledWithoutChat = new List<SettledWithoutChat>();
        var drafts = new List<CompletionDraft>();

        await using var connection = new NpgsqlConnection(config.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.RepeatableRead)
            .ConfigureAwait(false);

        await using (var command = new NpgsqlCommand(
            """
            SELECT owner_user_id, agent_id, reservation_id, category,
                   reserved_units, execution_started, created_at
            FROM sereinwhile.budget_reservation
            WHERE state = 'Active'
              AND owner_user_id = @owner
            ORDER BY created_at, reservation_id
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                held.Add(new HeldReservation(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt64(4),
                    reader.GetBoolean(5),
                    reader.GetFieldValue<DateTimeOffset>(6)));
            }
        }

        await using (var command = new NpgsqlCommand(
            """
            SELECT owner_user_id, agent_id, conversation_id, turn_id, status,
                   error, reservation_id, reservation_retained, created_at
            FROM sereinwhile.chat_turn
            WHERE reservation_id IS NOT NULL
              AND status <> 'Completed'
              AND owner_user_id = @owner
            ORDER BY created_at, turn_id
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                unfinalized.Add(new UnfinalizedTurn(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetFieldValue<Guid>(2),
                    reader.GetFieldValue<Guid>(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetBoolean(7),
                    reader.GetFieldValue<DateTimeOffset>(8)));
            }
        }

        await using (var command = new NpgsqlCommand(
            """
            SELECT r.owner_user_id, r.agent_id, r.reservation_id,
                   r.actual_units, r.settled_at
            FROM sereinwhile.budget_reservation AS r
            WHERE r.state = 'Settled'
              AND r.owner_user_id = @owner
              AND NOT EXISTS (
                  SELECT 1
                  FROM sereinwhile.chat_turn AS t
                  JOIN sereinwhile.chat_message AS m
                    ON m.owner_user_id = t.owner_user_id
                   AND m.agent_id = t.agent_id
                   AND m.conversation_id = t.conversation_id
                   AND m.message_id = t.assistant_message_id
                  WHERE t.reservation_id = r.reservation_id
                    AND t.status = 'Completed')
            ORDER BY r.settled_at, r.reservation_id
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                settledWithoutChat.Add(new SettledWithoutChat(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    reader.GetFieldValue<DateTimeOffset>(4)));
            }
        }

        bool hasDraftTable;
        await using (var check = new NpgsqlCommand(
            "SELECT to_regclass('sereinwhile.chat_completion_draft') IS NOT NULL",
            connection,
            transaction))
        {
            hasDraftTable = (bool)(await check.ExecuteScalarAsync().ConfigureAwait(false) ?? false);
        }

        if (hasDraftTable)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT owner_user_id, agent_id, conversation_id, turn_id,
                       assistant_message_id, created_at, recovered_at
                FROM sereinwhile.chat_completion_draft
                WHERE owner_user_id = @owner
                ORDER BY created_at, turn_id
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("owner", config.OwnerUserId);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                drafts.Add(new CompletionDraft(
                    reader.GetString(0),
                    reader.GetFieldValue<Guid>(1),
                    reader.GetFieldValue<Guid>(2),
                    reader.GetFieldValue<Guid>(3),
                    reader.GetFieldValue<Guid>(4),
                    reader.GetFieldValue<DateTimeOffset>(5),
                    reader.IsDBNull(6)
                        ? null
                        : reader.GetFieldValue<DateTimeOffset>(6)));
            }
        }

        await transaction.CommitAsync().ConfigureAwait(false);
        Console.WriteLine(
            JsonSerializer.Serialize(
                new RecoveryReport(held, unfinalized, settledWithoutChat, drafts),
                JsonOptions));
        return 0;
    }

    private static async Task<int> ShowAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, AgentOptions);
        Guid agentId = RequireGuid(options, "agent");
        AgentReadResult result = await service.GetAgentAsync(config.OwnerUserId, agentId).ConfigureAwait(false);
        if (!result.Found || result.Agent is null)
        {
            return PrintFailure(result.Error, PolicyErrorCode.None);
        }

        Console.WriteLine(JsonSerializer.Serialize(result.Agent, JsonOptions));
        return 0;
    }

    private static async Task<int> ExportAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, AgentOptions);
        Guid agentId = RequireGuid(options, "agent");
        AgentExportResult result = await service.ExportAgentAsync(config.OwnerUserId, agentId).ConfigureAwait(false);
        if (!result.Found || result.Export is null)
        {
            return PrintFailure(result.Error, PolicyErrorCode.None);
        }

        Console.WriteLine(JsonSerializer.Serialize(result.Export, JsonOptions));
        return 0;
    }

    private static async Task<int> AuditAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, AgentOptions);
        Guid agentId = RequireGuid(options, "agent");
        AgentAuditResult result = await service.GetAuditAsync(config.OwnerUserId, agentId).ConfigureAwait(false);
        if (!result.Found)
        {
            return PrintFailure(result.Error, PolicyErrorCode.None);
        }

        Console.WriteLine(JsonSerializer.Serialize(result.Events, JsonOptions));
        return 0;
    }

    private static async Task<int> CreateAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, CreateOptions);
        Guid agentId = options.ContainsKey("agent-id")
            ? RequireGuid(options, "agent-id")
            : Guid.NewGuid();
        string commandId = Option(options, "command-id") ?? $"admin-{Guid.NewGuid():N}";
        string name = Require(options, "name");
        string provider = Require(options, "provider");
        string model = Require(options, "model");
        string secretKeyName = Require(options, "secret-key-name");
        string capability = Option(options, "capability") ?? "model.completion";
        string operation = Option(options, "operation") ?? "invoke";
        string purpose = Option(options, "purpose") ?? "user-interaction";
        string scope = Option(options, "scope") ?? "local";
        DateTimeOffset expiresAt = ParseDateTime(
            Option(options, "expires-at") ?? "2030-12-31T23:59:59Z");
        ApprovalMode approvalMode = ParseEnum<ApprovalMode>(
            Option(options, "approval-mode") ?? "PreApproved",
            "approval-mode");
        if (approvalMode == ApprovalMode.PerOperation)
        {
            throw new AdminUsageException(
                "PerOperation approval requires a configured approval verifier; use PreApproved for the local MVP.");
        }

        BudgetCategory budgetCategory = ParseEnum<BudgetCategory>(
            Option(options, "budget-category") ?? "UserInteraction",
            "budget-category");
        long budgetLimit = RequireLong(options, "budget-limit");
        string grantId = Option(options, "grant-id") ?? $"grant-{agentId:N}-admin";
        ResourceScope resourceScope = string.Equals(scope, "global", StringComparison.Ordinal)
            ? ResourceScope.Global
            : ResourceScope.ForScope(scope);

        var modelConfiguration = new AgentModelConfiguration(provider, model, secretKeyName);
        var grant = new GrantDefinition(
            grantId,
            capability,
            operation,
            purpose,
            resourceScope,
            expiresAt,
            approvalMode);
        var budget = new BudgetAllocationDefinition(budgetCategory, budgetLimit);
        var command = new CreateAgentCommand(
            config.OwnerUserId,
            agentId,
            commandId,
            name,
            modelConfiguration,
            [grant],
            [budget]);

        AgentCommandResult result = await service.CreateAgentAsync(command).ConfigureAwait(false);
        return PrintCommandResult(result);
    }

    private static async Task<int> ConfigureAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(
            options,
            "agent",
            "expected-version",
            "command-id",
            "provider",
            "model",
            "secret-key-name");
        Guid agentId = RequireGuid(options, "agent");
        long expectedVersion = RequireLong(options, "expected-version");
        string commandId = Option(options, "command-id") ?? $"admin-{Guid.NewGuid():N}";
        var model = new AgentModelConfiguration(
            Require(options, "provider"),
            Require(options, "model"),
            Require(options, "secret-key-name"));
        AgentCommandResult result = await service.ConfigureModelAsync(
            new ConfigureAgentModelCommand(
                config.OwnerUserId,
                agentId,
                commandId,
                expectedVersion,
                model)).ConfigureAwait(false);
        return PrintCommandResult(result);
    }

    private static async Task<int> DreamingAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, "agent");
        Guid agentId = RequireGuid(options, "agent");
        AgentReadResult agent = await service.GetAgentAsync(config.OwnerUserId, agentId)
            .ConfigureAwait(false);
        if (!agent.Found || agent.Agent is null)
        {
            Console.Error.WriteLine("error: Agent not found.");
            return 1;
        }

        if (agent.Agent.Status != AgentStatus.Available)
        {
            Console.Error.WriteLine("error: Agent is not available.");
            return 1;
        }

        var scheduler = new PostgresSchedulerStore(config.ConnectionString);
        SchedulerActionResult configured = await scheduler.ConfigureAgentAsync(
            config.OwnerUserId,
            agentId,
            10_000,
            true,
            CancellationToken.None).ConfigureAwait(false);
        if (configured.Error != SchedulerErrorCode.None)
        {
            Console.Error.WriteLine($"error: scheduler configuration failed ({configured.Error}).");
            return 1;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var request = new SchedulerTaskRequest(
            config.OwnerUserId,
            agentId,
            Guid.NewGuid(),
            $"dreaming:{Guid.NewGuid():N}",
            now,
            "admin dreaming",
            0);
        EnqueueResult enqueued = await scheduler.EnqueueAsync(request, now, CancellationToken.None)
            .ConfigureAwait(false);
        if (enqueued.Error != SchedulerErrorCode.None || enqueued.Task is null)
        {
            Console.Error.WriteLine($"error: scheduler enqueue failed ({enqueued.Error}).");
            return 1;
        }

        await using var memory = new PostgresMemoryStore(config.ConnectionString);
        DreamingWorkerResult result = await new DreamingWorker().RunOnceAsync(
            scheduler,
            memory,
            new DreamingWorkerOptions(
                config.OwnerUserId,
                agentId,
                "admin-dreaming",
                TimeSpan.FromMinutes(2),
                TimeSpan.FromSeconds(30)),
            now,
            CancellationToken.None).ConfigureAwait(false);
        if (result.Error != DreamingWorkerError.None || result.Run is null)
        {
            Console.Error.WriteLine($"error: Dreaming failed ({result.Error}).");
            return 1;
        }

        Console.WriteLine(JsonSerializer.Serialize(
            new
            {
                taskId = result.Task?.TaskId,
                considered = result.Run.Considered,
                created = result.Run.Created,
                skipped = result.Run.Skipped,
                checkpoint = result.Checkpoint?.Payload,
            },
            JsonOptions));
        return 0;
    }

    private static async Task<int> InitAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options)
    {
        CheckOptions(options, "check");
        if (options.TryGetValue("check", out string? checkValue) && checkValue is not null)
        {
            throw new AdminUsageException("--check does not take a value.");
        }

        bool checkOnly = options.ContainsKey("check");
        var authStore = new OwnerAuthStore(config.ConnectionString);
        bool configured = await authStore
            .HasCredentialAsync(config.OwnerUserId)
            .ConfigureAwait(false);
        bool created = false;
        if (!checkOnly && !configured)
        {
            string? credential = Environment.GetEnvironmentVariable("SEREINWHILE_OWNER_CREDENTIAL");
            if (string.IsNullOrEmpty(credential))
            {
                credential = await Console.In.ReadLineAsync().ConfigureAwait(false);
            }

            if (!OwnerCredentialRules.IsValid(credential))
            {
                throw new AdminUsageException(
                    "A valid owner credential (12-256 characters) is required via "
                    + "SEREINWHILE_OWNER_CREDENTIAL or stdin.");
            }

            string hash = OwnerCredentialHasher.Hash(credential!);
            created = await authStore
                .TryCreateCredentialAsync(config.OwnerUserId, hash, DateTimeOffset.UtcNow)
                .ConfigureAwait(false);
            configured = await authStore
                .HasCredentialAsync(config.OwnerUserId)
                .ConfigureAwait(false);
        }

        AgentListResult agents = await service
            .ListAgentsAsync(config.OwnerUserId)
            .ConfigureAwait(false);
        if (!agents.Succeeded)
        {
            return PrintFailure(agents.Error, PolicyErrorCode.None);
        }

        bool existing = agents.Agents.Count > 0;
        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    ownerConfigured = configured,
                    setupRequired = !configured,
                    existingWorkspace = existing,
                    existingAgents = existing,
                    created,
                },
                JsonOptions));
        return 0;
    }

    private static async Task<int> ChangeStatusAsync(
        AgentControlService service,
        AdminConfig config,
        IReadOnlyDictionary<string, string?> options,
        AgentControlOperation operation)
    {
        CheckOptions(options, VersionedAgentOptions);
        Guid agentId = RequireGuid(options, "agent");
        long expectedVersion = RequireLong(options, "expected-version");
        string commandId = Option(options, "command-id") ?? $"admin-{Guid.NewGuid():N}";
        AgentCommandResult result = await service.ChangeStatusAsync(
            new ChangeAgentStatusCommand(
                config.OwnerUserId,
                agentId,
                commandId,
                expectedVersion,
                operation)).ConfigureAwait(false);
        return PrintCommandResult(result);
    }

    private static int PrintCommandResult(AgentCommandResult result)
    {
        if (!result.Succeeded)
        {
            return PrintFailure(result.Error, result.PolicyError);
        }

        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    result.Agent?.AgentId,
                    result.Agent?.Name,
                    result.Agent?.Status,
                    result.Agent?.Version,
                    result.WasIdempotent,
                },
                JsonOptions));
        return 0;
    }

    private static int PrintFailure(AgentControlError error, PolicyErrorCode policyError)
    {
        Console.Error.WriteLine(
            JsonSerializer.Serialize(
                new { error = error.ToString(), policyError = policyError.ToString() },
                JsonOptions));
        return 1;
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private static bool IsHelp(string value) =>
        string.Equals(value, "help", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "--help", StringComparison.Ordinal)
        || string.Equals(value, "-h", StringComparison.Ordinal);

    private static Dictionary<string, string?> ParseOptions(ReadOnlySpan<string> args)
    {
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index++)
        {
            string token = args[index];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length <= 2)
            {
                throw new AdminUsageException($"Unexpected argument '{token}'.");
            }

            string name;
            string? value;
            int separator = token.IndexOf('=', StringComparison.Ordinal);
            if (separator >= 0)
            {
                name = token[2..separator];
                value = token[(separator + 1)..];
            }
            else
            {
                name = token[2..];
                value = null;
                if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    value = args[++index];
                }
            }

            if (name.Length == 0 || !options.TryAdd(name, value))
            {
                throw new AdminUsageException($"Invalid or duplicate option '--{name}'.");
            }
        }

        return options;
    }

    private static void CheckOptions(
        IReadOnlyDictionary<string, string?> options,
        params string[] allowed)
    {
        foreach (string key in options.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw new AdminUsageException($"Unknown option '--{key}'.");
            }
        }
    }

    private static string Require(IReadOnlyDictionary<string, string?> options, string name) =>
        Option(options, name) ?? throw new AdminUsageException($"--{name} is required.");

    private static string? Option(IReadOnlyDictionary<string, string?> options, string name) =>
        options.TryGetValue(name, out string? value) ? value : null;

    private static Guid RequireGuid(IReadOnlyDictionary<string, string?> options, string name) =>
        Guid.TryParse(Require(options, name), out Guid value) && value != Guid.Empty
            ? value
            : throw new AdminUsageException($"--{name} must be a non-empty GUID.");

    private static long RequireLong(IReadOnlyDictionary<string, string?> options, string name) =>
        long.TryParse(Require(options, name), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            ? value
            : throw new AdminUsageException($"--{name} must be a non-negative integer.");

    private static T ParseEnum<T>(string value, string name)
        where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out T parsed)
            ? parsed
            : throw new AdminUsageException(
                $"--{name} must be one of: {string.Join(", ", Enum.GetNames<T>())}.");

    private static DateTimeOffset ParseDateTime(string value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset parsed)
            ? parsed
            : throw new AdminUsageException("--expires-at must be an ISO 8601 date-time.");

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            Sereinwhile host-side Agent administration.

            Environment:
              SEREINWHILE_DATABASE        PostgreSQL connection string (required)
              SEREINWHILE_OWNER_USER_ID   trusted owner identifier (required)

            Commands:
              list
              init    [--check]
              recovery
              reconcile [--apply] [--stale-minutes <1-10080>]
              retention [--apply] [--days <1-3650>] [--batch-size <1-10000>]
                        [--max-batches <1-1000>]
              show    --agent <guid>
              export  --agent <guid>
              audit   --agent <guid>
              create  --name <name> --provider <id> --model <id> --secret-key-name <ENV_NAME>
                      --budget-limit <units> [--agent-id <guid>] [--command-id <id>]
                      [--capability model.completion] [--operation invoke]
                      [--purpose user-interaction] [--scope local|global]
                      [--expires-at 2030-12-31T23:59:59Z]
                      [--approval-mode PreApproved|None]
                      [--budget-category UserInteraction|Background|Maintenance|AuthorizedTask]
              configure --agent <guid> --expected-version <n> --provider <id> --model <id>
                        --secret-key-name <ENV_NAME> [--command-id <id>]
              pause   --agent <guid> --expected-version <n> [--command-id <id>]
              resume  --agent <guid> --expected-version <n> [--command-id <id>]
              revoke  --agent <guid> --expected-version <n> [--command-id <id>]
              dreaming --agent <guid>

            The secret-key-name is a host environment variable name, never a credential value.
            The CLI never prints the credential and does not call a model provider.

            init checks or creates the single-owner credential. --check reports state
            without reading a credential. Otherwise, when no owner credential exists,
            the credential is read from SEREINWHILE_OWNER_CREDENTIAL or one line of
            stdin, hashed with PBKDF2-SHA256 and never echoed or printed. Use init
            before create for a headless bootstrap; first-Agent setup can also be
            completed through the authenticated Host setup API.

            recovery lists active budget reservations, non-completed chat turns with
            a reservation id, settled reservations without a completed chat turn,
            and completion drafts (including conflict-marked rows).

            reconcile is an Option A residual report (dry-run by default). --apply
            only removes redundant completion drafts for matching Completed turns
            and marks stale Pending turns with Settled reservations and no draft as
            Failed/Interrupted. It never mutates the budget ledger.

            retention deletes old event/projection rows in bounded batches (dry-run
            by default): processed outbox rows plus their receipts/effects, old
            cognitive events, old Read inbox items, and stale Radar discoveries or
            expired opted-out topics. Unprocessed outbox and domain records remain.
            Environment defaults: SEREINWHILE_RETENTION_DAYS (1-3650, default 30)
            and SEREINWHILE_RETENTION_BATCH_SIZE (1-10000, default 500). Back up the
            database before running with --apply.
            """);
    }

    private sealed record RecoveryReport(
        IReadOnlyList<HeldReservation> HeldReservations,
        IReadOnlyList<UnfinalizedTurn> UnfinalizedTurns,
        IReadOnlyList<SettledWithoutChat> SettledWithoutCompletedChatTurn,
        IReadOnlyList<CompletionDraft> CompletionDrafts);

    private sealed record CompletionDraft(
        string OwnerUserId,
        Guid AgentId,
        Guid ConversationId,
        Guid TurnId,
        Guid AssistantMessageId,
        DateTimeOffset CreatedAt,
        DateTimeOffset? RecoveredAt);

    private sealed record HeldReservation(
        string OwnerUserId,
        Guid AgentId,
        string ReservationId,
        string Category,
        long ReservedUnits,
        bool ExecutionStarted,
        DateTimeOffset CreatedAt);

    private sealed record UnfinalizedTurn(
        string OwnerUserId,
        Guid AgentId,
        Guid ConversationId,
        Guid TurnId,
        string Status,
        string Error,
        string ReservationId,
        bool ReservationRetained,
        DateTimeOffset CreatedAt);

    private sealed record SettledWithoutChat(
        string OwnerUserId,
        Guid AgentId,
        string ReservationId,
        long ActualUnits,
        DateTimeOffset SettledAt);
}
