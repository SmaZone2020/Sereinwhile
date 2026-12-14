using Npgsql;

namespace Sereinwhile.Scheduler;

/// <summary>
/// PostgreSQL scheduler store. Leases, budget reservation and completion are
/// transactional; a model or tool call must never run inside one of these
/// transactions.
/// </summary>
public sealed class PostgresSchedulerStore : ISchedulerStore
{
    private const string TaskColumns =
        "owner_user_id, agent_id, task_id, task_key, due_at, reason, state, "
        + "lease_owner, lease_until, attempt, cost_units, reserved_units, version, "
        + "created_at, updated_at";

    private readonly string _connectionString;

    public PostgresSchedulerStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A scheduler connection string is required.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async ValueTask<EnqueueResult> EnqueueAsync(
        SchedulerTaskRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateRequest(request))
        {
            return new EnqueueResult(SchedulerErrorCode.InvalidRequest, null, false);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            await using (NpgsqlCommand budget = Command(
                connection,
                transaction,
                "SELECT 1 FROM sereinwhile.scheduler_agent WHERE owner_user_id = @owner AND agent_id = @agent",
                ("owner", request.OwnerUserId),
                ("agent", request.AgentId)))
            {
                if (await budget.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                {
                    return new EnqueueResult(SchedulerErrorCode.BudgetNotConfigured, null, false);
                }
            }

            SchedulerTask? existing;
            await using (NpgsqlCommand find = Command(
                connection,
                transaction,
                $"SELECT {TaskColumns} FROM sereinwhile.scheduler_wake "
                + "WHERE owner_user_id = @owner AND agent_id = @agent "
                + "AND (task_id = @task OR task_key = @key) FOR UPDATE",
                ("owner", request.OwnerUserId),
                ("agent", request.AgentId),
                ("task", request.TaskId),
                ("key", request.TaskKey)))
            {
                await using NpgsqlDataReader reader = await find.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                existing = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    ? ReadTask(reader)
                    : null;
            }

            if (existing is not null)
            {
                bool same = existing.TaskId == request.TaskId
                    && string.Equals(existing.TaskKey, request.TaskKey, StringComparison.Ordinal)
                    && existing.DueAt == request.DueAt
                    && string.Equals(existing.Reason, request.Reason, StringComparison.Ordinal)
                    && existing.CostUnits == request.CostUnits;
                return same
                    ? new EnqueueResult(SchedulerErrorCode.None, existing, true)
                    : new EnqueueResult(SchedulerErrorCode.DuplicateWakeConflict, null, false);
            }

            await using (NpgsqlCommand insert = Command(
                connection,
                transaction,
                "INSERT INTO sereinwhile.scheduler_wake "
                + "(owner_user_id, agent_id, task_id, task_key, due_at, reason, state, attempt, "
                + "cost_units, reserved_units, version, created_at, updated_at) "
                + "VALUES (@owner, @agent, @task, @key, @due, @reason, 'Pending', 0, @cost, 0, 1, @now, @now)",
                ("owner", request.OwnerUserId),
                ("agent", request.AgentId),
                ("task", request.TaskId),
                ("key", request.TaskKey),
                ("due", request.DueAt),
                ("reason", request.Reason),
                ("cost", request.CostUnits),
                ("now", now)))
            {
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new EnqueueResult(
                SchedulerErrorCode.None,
                new SchedulerTask(
                    request.OwnerUserId,
                    request.AgentId,
                    request.TaskId,
                    request.TaskKey,
                    request.DueAt,
                    request.Reason,
                    SchedulerTaskState.Pending,
                    null,
                    null,
                    Attempt: 0,
                    request.CostUnits,
                    ReservedUnits: 0,
                    Version: 1,
                    now,
                    now),
                Duplicate: false);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505")
        {
            return new EnqueueResult(SchedulerErrorCode.DuplicateWakeConflict, null, false);
        }
        catch (NpgsqlException)
        {
            return new EnqueueResult(SchedulerErrorCode.StoreFailure, null, false);
        }
    }

    public async ValueTask<LeaseResult> LeaseNextAsync(
        string ownerUserId,
        Guid agentId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId)
            || agentId == Guid.Empty
            || !IsIdentifier(leaseOwner)
            || leaseDuration <= TimeSpan.Zero
            || leaseDuration > TimeSpan.FromHours(24))
        {
            return new LeaseResult(SchedulerErrorCode.InvalidRequest, null);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            bool available;
            long limit;
            long reserved;
            long used;
            await using (NpgsqlCommand agent = Command(
                connection,
                transaction,
                "SELECT available, budget_limit, reserved_units, used_units "
                + "FROM sereinwhile.scheduler_agent WHERE owner_user_id = @owner AND agent_id = @agent FOR UPDATE",
                ("owner", ownerUserId),
                ("agent", agentId)))
            {
                await using NpgsqlDataReader reader = await agent.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return new LeaseResult(SchedulerErrorCode.BudgetNotConfigured, null);
                }

                available = reader.GetBoolean(0);
                limit = reader.GetInt64(1);
                reserved = reader.GetInt64(2);
                used = reader.GetInt64(3);
            }

            if (!available)
            {
                return new LeaseResult(SchedulerErrorCode.AgentPaused, null);
            }

            SchedulerTask? task;
            await using (NpgsqlCommand due = Command(
                connection,
                transaction,
                $"SELECT {TaskColumns} FROM sereinwhile.scheduler_wake "
                + "WHERE owner_user_id = @owner AND agent_id = @agent "
                + "AND ((state = 'Pending' AND due_at <= @now) "
                + "OR (state = 'Leased' AND lease_until <= @now)) "
                + "ORDER BY due_at, task_id FOR UPDATE SKIP LOCKED LIMIT 1",
                ("owner", ownerUserId),
                ("agent", agentId),
                ("now", now)))
            {
                await using NpgsqlDataReader reader = await due.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                task = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    ? ReadTask(reader)
                    : null;
            }

            if (task is null)
            {
                return new LeaseResult(SchedulerErrorCode.NoWork, null);
            }

            long needed = task.CostUnits - task.ReservedUnits;
            if (needed < 0)
            {
                return new LeaseResult(SchedulerErrorCode.StoreFailure, null);
            }

            if (needed > 0 && reserved + used + needed > limit)
            {
                return new LeaseResult(SchedulerErrorCode.BudgetExhausted, null);
            }

            if (needed > 0)
            {
                await using NpgsqlCommand budget = Command(
                    connection,
                    transaction,
                    "UPDATE sereinwhile.scheduler_agent SET reserved_units = reserved_units + @needed, "
                    + "version = version + 1, updated_at = @now "
                    + "WHERE owner_user_id = @owner AND agent_id = @agent",
                    ("needed", needed),
                    ("now", now),
                    ("owner", ownerUserId),
                    ("agent", agentId));
                await budget.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            DateTimeOffset leaseUntil = now.Add(leaseDuration);
            SchedulerTask leased = task with
            {
                State = SchedulerTaskState.Leased,
                LeaseOwner = leaseOwner,
                LeaseUntil = leaseUntil,
                Attempt = task.Attempt + 1,
                ReservedUnits = task.ReservedUnits + needed,
                Version = task.Version + 1,
                UpdatedAt = now,
            };
            await using (NpgsqlCommand update = Command(
                connection,
                transaction,
                "UPDATE sereinwhile.scheduler_wake SET state = 'Leased', lease_owner = @leaseOwner, "
                + "lease_until = @leaseUntil, attempt = attempt + 1, "
                + "reserved_units = reserved_units + @needed, version = version + 1, updated_at = @now "
                + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task",
                ("leaseOwner", leaseOwner),
                ("leaseUntil", leaseUntil),
                ("needed", needed),
                ("now", now),
                ("owner", ownerUserId),
                ("agent", agentId),
                ("task", task.TaskId)))
            {
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new LeaseResult(SchedulerErrorCode.None, new SchedulerLease(leased, leaseOwner, leaseUntil, leased.Version));
        }
        catch (NpgsqlException)
        {
            return new LeaseResult(SchedulerErrorCode.StoreFailure, null);
        }
    }

    public async ValueTask<CompletionResult> CompleteAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        string checkpointPayload,
        CancellationToken cancellationToken)
    {
        if (lease is null
            || !IsIdentifier(lease.OwnerUserId)
            || lease.AgentId == Guid.Empty
            || lease.TaskId == Guid.Empty
            || !IsIdentifier(lease.LeaseOwner)
            || string.IsNullOrWhiteSpace(checkpointPayload)
            || checkpointPayload.Length > 1_000_000)
        {
            return new CompletionResult(SchedulerErrorCode.InvalidRequest, null);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            SchedulerTask? task = await ReadTaskForUpdateAsync(
                connection,
                transaction,
                lease.OwnerUserId,
                lease.AgentId,
                lease.TaskId,
                cancellationToken).ConfigureAwait(false);
            if (task is null)
            {
                return new CompletionResult(SchedulerErrorCode.TaskNotFound, null);
            }

            if (task.State != SchedulerTaskState.Leased
                || !string.Equals(task.LeaseOwner, lease.LeaseOwner, StringComparison.Ordinal)
                || task.Version != lease.Version)
            {
                return new CompletionResult(SchedulerErrorCode.LeaseConflict, null);
            }

            if (task.LeaseUntil is null || task.LeaseUntil <= now)
            {
                return new CompletionResult(SchedulerErrorCode.LeaseExpired, null);
            }

            if (!await MoveReservationToUsedAsync(
                    connection,
                    transaction,
                    task,
                    now,
                    cancellationToken).ConfigureAwait(false))
            {
                return new CompletionResult(SchedulerErrorCode.StoreFailure, null);
            }

            await using (NpgsqlCommand update = Command(
                connection,
                transaction,
                "UPDATE sereinwhile.scheduler_wake SET state = 'Completed', lease_owner = NULL, "
                + "lease_until = NULL, reserved_units = 0, version = version + 1, updated_at = @now "
                + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task",
                ("now", now),
                ("owner", lease.OwnerUserId),
                ("agent", lease.AgentId),
                ("task", lease.TaskId)))
            {
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (NpgsqlCommand checkpoint = Command(
                connection,
                transaction,
                "INSERT INTO sereinwhile.scheduler_checkpoint "
                + "(owner_user_id, agent_id, task_id, payload, version, updated_at) "
                + "VALUES (@owner, @agent, @task, @payload, @version, @now) "
                + "ON CONFLICT (owner_user_id, agent_id, task_id) DO UPDATE "
                + "SET payload = EXCLUDED.payload, version = EXCLUDED.version, updated_at = EXCLUDED.updated_at",
                ("owner", lease.OwnerUserId),
                ("agent", lease.AgentId),
                ("task", lease.TaskId),
                ("payload", checkpointPayload),
                ("version", task.Version + 1),
                ("now", now)))
            {
                await checkpoint.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CompletionResult(
                SchedulerErrorCode.None,
                new SchedulerCheckpoint(
                    lease.OwnerUserId,
                    lease.AgentId,
                    lease.TaskId,
                    checkpointPayload,
                    task.Version + 1,
                    now));
        }
        catch (NpgsqlException)
        {
            return new CompletionResult(SchedulerErrorCode.StoreFailure, null);
        }
    }

    public async ValueTask<SchedulerActionResult> ReleaseAsync(
        SchedulerLease lease,
        DateTimeOffset now,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        if (lease is null
            || !IsIdentifier(lease.OwnerUserId)
            || lease.AgentId == Guid.Empty
            || lease.TaskId == Guid.Empty
            || !IsIdentifier(lease.LeaseOwner)
            || retryDelay < TimeSpan.Zero
            || retryDelay > TimeSpan.FromHours(24))
        {
            return new SchedulerActionResult(SchedulerErrorCode.InvalidRequest);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            SchedulerTask? task = await ReadTaskForUpdateAsync(
                connection,
                transaction,
                lease.OwnerUserId,
                lease.AgentId,
                lease.TaskId,
                cancellationToken).ConfigureAwait(false);
            if (task is null)
            {
                return new SchedulerActionResult(SchedulerErrorCode.TaskNotFound);
            }

            if (task.State != SchedulerTaskState.Leased
                || !string.Equals(task.LeaseOwner, lease.LeaseOwner, StringComparison.Ordinal)
                || task.Version != lease.Version)
            {
                return new SchedulerActionResult(SchedulerErrorCode.LeaseConflict);
            }

            if (!await ReleaseReservationAsync(
                    connection,
                    transaction,
                    task,
                    now,
                    cancellationToken).ConfigureAwait(false))
            {
                return new SchedulerActionResult(SchedulerErrorCode.StoreFailure);
            }

            await using (NpgsqlCommand update = Command(
                connection,
                transaction,
                "UPDATE sereinwhile.scheduler_wake SET state = 'Pending', lease_owner = NULL, "
                + "lease_until = NULL, due_at = @due, reserved_units = 0, version = version + 1, updated_at = @now "
                + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task",
                ("due", now.Add(retryDelay)),
                ("now", now),
                ("owner", lease.OwnerUserId),
                ("agent", lease.AgentId),
                ("task", lease.TaskId)))
            {
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SchedulerActionResult(SchedulerErrorCode.None);
        }
        catch (NpgsqlException)
        {
            return new SchedulerActionResult(SchedulerErrorCode.StoreFailure);
        }
    }

    public async ValueTask<TaskReadResult> ReadAsync(
        string ownerUserId,
        Guid agentId,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || taskId == Guid.Empty)
        {
            return new TaskReadResult(SchedulerErrorCode.InvalidRequest, null, null);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            SchedulerTask? task;
            await using (NpgsqlCommand command = Command(
                connection,
                null,
                $"SELECT {TaskColumns} FROM sereinwhile.scheduler_wake "
                + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task",
                ("owner", ownerUserId),
                ("agent", agentId),
                ("task", taskId)))
            {
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                task = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    ? ReadTask(reader)
                    : null;
            }

            if (task is null)
            {
                return new TaskReadResult(SchedulerErrorCode.TaskNotFound, null, null);
            }

            SchedulerCheckpoint? checkpoint = null;
            await using (NpgsqlCommand command = Command(
                connection,
                null,
                "SELECT payload, version, updated_at FROM sereinwhile.scheduler_checkpoint "
                + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task",
                ("owner", ownerUserId),
                ("agent", agentId),
                ("task", taskId)))
            {
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    checkpoint = new SchedulerCheckpoint(
                        ownerUserId,
                        agentId,
                        taskId,
                        reader.GetString(0),
                        reader.GetInt64(1),
                        reader.GetFieldValue<DateTimeOffset>(2));
                }
            }

            return new TaskReadResult(SchedulerErrorCode.None, task, checkpoint);
        }
        catch (NpgsqlException)
        {
            return new TaskReadResult(SchedulerErrorCode.StoreFailure, null, null);
        }
    }

    public async ValueTask<SchedulerActionResult> ConfigureAgentAsync(
        string ownerUserId,
        Guid agentId,
        long budgetLimit,
        bool available,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty || budgetLimit < 0)
        {
            return new SchedulerActionResult(SchedulerErrorCode.InvalidRequest);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            long? reserved = null;
            long? used = null;
            await using (NpgsqlCommand read = Command(
                connection,
                transaction,
                "SELECT reserved_units, used_units FROM sereinwhile.scheduler_agent "
                + "WHERE owner_user_id = @owner AND agent_id = @agent FOR UPDATE",
                ("owner", ownerUserId),
                ("agent", agentId)))
            {
                await using NpgsqlDataReader reader = await read.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    reserved = reader.GetInt64(0);
                    used = reader.GetInt64(1);
                }
            }

            if (reserved is not null && used is not null)
            {
                if (reserved.Value + used.Value > budgetLimit)
                {
                    return new SchedulerActionResult(SchedulerErrorCode.BudgetLimitBelowCommitted);
                }

                await using NpgsqlCommand update = Command(
                    connection,
                    transaction,
                    "UPDATE sereinwhile.scheduler_agent SET budget_limit = @limit, available = @available, "
                    + "version = version + 1, updated_at = now() WHERE owner_user_id = @owner AND agent_id = @agent",
                    ("limit", budgetLimit),
                    ("available", available),
                    ("owner", ownerUserId),
                    ("agent", agentId));
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using NpgsqlCommand insert = Command(
                    connection,
                    transaction,
                    "INSERT INTO sereinwhile.scheduler_agent "
                    + "(owner_user_id, agent_id, available, budget_limit, reserved_units, used_units, version, updated_at) "
                    + "VALUES (@owner, @agent, @available, @limit, 0, 0, 1, now())",
                    ("owner", ownerUserId),
                    ("agent", agentId),
                    ("available", available),
                    ("limit", budgetLimit));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SchedulerActionResult(SchedulerErrorCode.None);
        }
        catch (NpgsqlException)
        {
            return new SchedulerActionResult(SchedulerErrorCode.StoreFailure);
        }
    }

    public async ValueTask<SchedulerActionResult> SetPausedAsync(
        string ownerUserId,
        Guid agentId,
        bool paused,
        CancellationToken cancellationToken)
    {
        if (!IsIdentifier(ownerUserId) || agentId == Guid.Empty)
        {
            return new SchedulerActionResult(SchedulerErrorCode.InvalidRequest);
        }

        try
        {
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlCommand command = Command(
                connection,
                null,
                "UPDATE sereinwhile.scheduler_agent SET available = @available, version = version + 1, "
                + "updated_at = now() WHERE owner_user_id = @owner AND agent_id = @agent",
                ("available", !paused),
                ("owner", ownerUserId),
                ("agent", agentId));
            int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return affected == 0
                ? new SchedulerActionResult(SchedulerErrorCode.TaskNotFound)
                : new SchedulerActionResult(SchedulerErrorCode.None);
        }
        catch (NpgsqlException)
        {
            return new SchedulerActionResult(SchedulerErrorCode.StoreFailure);
        }
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask<SchedulerTask?> ReadTaskForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            $"SELECT {TaskColumns} FROM sereinwhile.scheduler_wake "
            + "WHERE owner_user_id = @owner AND agent_id = @agent AND task_id = @task FOR UPDATE",
            ("owner", ownerUserId),
            ("agent", agentId),
            ("task", taskId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadTask(reader)
            : null;
    }

    private async ValueTask<bool> MoveReservationToUsedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SchedulerTask task,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            "UPDATE sereinwhile.scheduler_agent SET reserved_units = reserved_units - @reserved, "
            + "used_units = used_units + @used, version = version + 1, updated_at = @now "
            + "WHERE owner_user_id = @owner AND agent_id = @agent AND reserved_units >= @reserved",
            ("reserved", task.ReservedUnits),
            ("used", task.CostUnits),
            ("now", now),
            ("owner", task.OwnerUserId),
            ("agent", task.AgentId));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private async ValueTask<bool> ReleaseReservationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SchedulerTask task,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            "UPDATE sereinwhile.scheduler_agent SET reserved_units = reserved_units - @reserved, "
            + "version = version + 1, updated_at = @now "
            + "WHERE owner_user_id = @owner AND agent_id = @agent AND reserved_units >= @reserved",
            ("reserved", task.ReservedUnits),
            ("now", now),
            ("owner", task.OwnerUserId),
            ("agent", task.AgentId));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static SchedulerTask ReadTask(NpgsqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetString(5),
            Enum.Parse<SchedulerTaskState>(reader.GetString(6), ignoreCase: true),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetInt32(9),
            reader.GetInt64(10),
            reader.GetInt64(11),
            reader.GetInt64(12),
            reader.GetFieldValue<DateTimeOffset>(13),
            reader.GetFieldValue<DateTimeOffset>(14));

    private static bool ValidateRequest(SchedulerTaskRequest request) =>
        request is not null
        && IsIdentifier(request.OwnerUserId)
        && request.AgentId != Guid.Empty
        && request.TaskId != Guid.Empty
        && IsIdentifier(request.TaskKey)
        && IsIdentifier(request.Reason)
        && request.DueAt != default
        && request.CostUnits >= 0;

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
