using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Tasks.Postgres;

/// <summary>
/// PostgreSQL-backed task store over the SW-0019 schema. The caller applies the
/// schema; this adapter performs no migration. A transaction takes a per-task
/// advisory lock so load-modify-save is serialized across connections.
/// </summary>
public sealed class PostgresTaskStore : ITaskStore, IAsyncDisposable
{
    private const string TaskSelect = """
        SELECT owner_user_id, agent_id, title, deadline, max_checkpoints,
               state, next_step_index, updated_at, version
        FROM sereinwhile.task
        WHERE task_id = @task
        """;

    private readonly NpgsqlDataSource _dataSource;

    public PostgresTaskStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async Task<ITaskStoreTransaction> BeginAsync(
        Guid taskId,
        CancellationToken cancellationToken)
    {
        if (taskId == Guid.Empty)
        {
            throw new ArgumentException("A task id is required.", nameof(taskId));
        }

        NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);
            try
            {
                await using var command = new NpgsqlCommand(
                    "SELECT pg_advisory_xact_lock(hashtextextended(@task::text, 0))",
                    connection,
                    transaction);
                command.Parameters.AddWithValue("task", taskId);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return new Transaction(taskId, connection, transaction);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<Guid?> FindApprovalTaskIdAsync(
        Guid approvalId,
        CancellationToken cancellationToken)
    {
        if (approvalId == Guid.Empty)
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT task_id FROM sereinwhile.task_approval WHERE approval_id = @approval",
            connection);
        command.Parameters.AddWithValue("approval", approvalId);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is Guid taskId ? taskId : null;
    }

    public async Task<IReadOnlyList<TaskStateRecord>> ListAsync(
        string ownerUserId,
        Guid agentId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerUserId)
            || ownerUserId.Length > 128
            || agentId == Guid.Empty
            || limit is < 1 or > 100)
        {
            return Array.Empty<TaskStateRecord>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        var taskIds = new List<Guid>(limit);
        await using (var command = new NpgsqlCommand(
            """
            SELECT task_id
            FROM sereinwhile.task
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY updated_at DESC, task_id
            LIMIT @limit
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", ownerUserId);
            command.Parameters.AddWithValue("agent", agentId);
            command.Parameters.AddWithValue("limit", limit);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                taskIds.Add(reader.GetGuid(0));
            }
        }

        var records = new List<TaskStateRecord>(taskIds.Count);
        foreach (Guid taskId in taskIds)
        {
            TaskStateRecord? record = await ReadAsync(connection, transaction, taskId, cancellationToken)
                .ConfigureAwait(false);
            if (record is not null)
            {
                records.Add(record);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return records;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task<TaskStateRecord?> ReadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        string owner;
        Guid agentId;
        string title;
        DateTime deadline;
        int maxCheckpoints;
        string state;
        int nextStepIndex;
        DateTime updatedAt;
        long version;

        await using (var command = new NpgsqlCommand(TaskSelect, connection, transaction))
        {
            command.Parameters.AddWithValue("task", taskId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            owner = reader.GetString(0);
            agentId = reader.GetGuid(1);
            title = reader.GetString(2);
            deadline = reader.GetDateTime(3);
            maxCheckpoints = reader.GetInt32(4);
            state = reader.GetString(5);
            nextStepIndex = reader.GetInt32(6);
            updatedAt = reader.GetDateTime(7);
            version = reader.GetInt64(8);
        }

        var steps = new List<TaskStep>();
        await using (var command = new NpgsqlCommand(
            "SELECT step_id, description FROM sereinwhile.task_step WHERE task_id = @task ORDER BY ordinal",
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("task", taskId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                steps.Add(new TaskStep(reader.GetString(0), reader.GetString(1)));
            }
        }

        var checkpoints = new List<TaskCheckpoint>();
        await using (var command = new NpgsqlCommand(
            "SELECT step_id, output, at FROM sereinwhile.task_checkpoint WHERE task_id = @task ORDER BY ordinal",
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("task", taskId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                checkpoints.Add(new TaskCheckpoint(reader.GetString(0), reader.GetString(1), ToOffset(reader.GetDateTime(2))));
            }
        }

        var approvals = new List<ToolApproval>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT approval_id, tool_name, resource, tool_class, reason,
                   created_at, expires_at, state, decided_by, decided_at
            FROM sereinwhile.task_approval
            WHERE task_id = @task
            ORDER BY approval_id
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("task", taskId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                approvals.Add(new ToolApproval(
                    reader.GetGuid(0),
                    taskId,
                    new ToolScope(
                        reader.GetString(1),
                        reader.GetString(2),
                        Enum.Parse<ToolClass>(reader.GetString(3))),
                    reader.GetString(4),
                    ToOffset(reader.GetDateTime(5)),
                    ToOffset(reader.GetDateTime(6)),
                    Enum.Parse<ApprovalState>(reader.GetString(7)),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : ToOffset(reader.GetDateTime(9))));
            }
        }

        return new TaskStateRecord(
            new TaskPlan(
                taskId,
                owner,
                agentId,
                title,
                steps,
                ToOffset(deadline),
                maxCheckpoints),
            Enum.Parse<TaskState>(state),
            nextStepIndex,
            checkpoints,
            ToOffset(updatedAt),
            approvals,
            version);
    }

    private static async Task WriteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        TaskStateRecord record,
        CancellationToken cancellationToken)
    {
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.task (
                task_id, owner_user_id, agent_id, title, deadline, max_checkpoints,
                state, next_step_index, updated_at, version)
            VALUES (
                @task, @owner, @agent, @title, @deadline, @maxCheckpoints,
                @state, @nextStep, @updatedAt, @version)
            ON CONFLICT (task_id) DO UPDATE SET
                state = EXCLUDED.state,
                next_step_index = EXCLUDED.next_step_index,
                updated_at = EXCLUDED.updated_at,
                version = EXCLUDED.version
            WHERE sereinwhile.task.version = EXCLUDED.version - 1
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("task", record.Plan.TaskId);
            command.Parameters.AddWithValue("owner", record.Plan.OwnerUserId);
            command.Parameters.AddWithValue("agent", record.Plan.AgentId);
            command.Parameters.AddWithValue("title", record.Plan.Title);
            AddTimestamp(command, "deadline", record.Plan.Deadline);
            command.Parameters.AddWithValue("maxCheckpoints", record.Plan.MaxCheckpoints);
            command.Parameters.AddWithValue("state", record.State.ToString());
            command.Parameters.AddWithValue("nextStep", record.NextStepIndex);
            AddTimestamp(command, "updatedAt", record.UpdatedAt);
            command.Parameters.AddWithValue("version", record.Version);
            int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected != 1)
            {
                throw new InvalidOperationException("The task record version changed while it was being written.");
            }
        }

        await DeleteChildrenAsync(connection, transaction, record.Plan.TaskId, cancellationToken)
            .ConfigureAwait(false);

        for (int index = 0; index < record.Plan.Steps.Count; index++)
        {
            TaskStep step = record.Plan.Steps[index];
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.task_step (task_id, ordinal, step_id, description)
                VALUES (@task, @ordinal, @stepId, @description)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("task", record.Plan.TaskId);
            command.Parameters.AddWithValue("ordinal", index);
            command.Parameters.AddWithValue("stepId", step.StepId);
            command.Parameters.AddWithValue("description", step.Description);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        for (int index = 0; index < record.Checkpoints.Count; index++)
        {
            TaskCheckpoint checkpoint = record.Checkpoints[index];
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.task_checkpoint (task_id, ordinal, step_id, output, at)
                VALUES (@task, @ordinal, @stepId, @output, @at)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("task", record.Plan.TaskId);
            command.Parameters.AddWithValue("ordinal", index);
            command.Parameters.AddWithValue("stepId", checkpoint.StepId);
            command.Parameters.AddWithValue("output", checkpoint.Output);
            AddTimestamp(command, "at", checkpoint.At);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (ToolApproval approval in record.Approvals)
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO sereinwhile.task_approval (
                    approval_id, task_id, tool_name, resource, tool_class, reason,
                    created_at, expires_at, state, decided_by, decided_at)
                VALUES (
                    @approval, @task, @toolName, @resource, @toolClass, @reason,
                    @createdAt, @expiresAt, @state, @decidedBy, @decidedAt)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("approval", approval.ApprovalId);
            command.Parameters.AddWithValue("task", record.Plan.TaskId);
            command.Parameters.AddWithValue("toolName", approval.Scope.ToolName);
            command.Parameters.AddWithValue("resource", approval.Scope.Resource);
            command.Parameters.AddWithValue("toolClass", approval.Scope.Class.ToString());
            command.Parameters.AddWithValue("reason", approval.Reason);
            AddTimestamp(command, "createdAt", approval.CreatedAt);
            AddTimestamp(command, "expiresAt", approval.ExpiresAt);
            command.Parameters.AddWithValue("state", approval.State.ToString());
            command.Parameters.Add(new NpgsqlParameter("decidedBy", NpgsqlDbType.Text)
            {
                Value = (object?)approval.DecidedBy ?? DBNull.Value,
            });
            AddTimestamp(command, "decidedAt", approval.DecidedAt);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task DeleteChildrenAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        string[] statements =
        [
            "DELETE FROM sereinwhile.task_approval WHERE task_id = @task",
            "DELETE FROM sereinwhile.task_checkpoint WHERE task_id = @task",
            "DELETE FROM sereinwhile.task_step WHERE task_id = @task",
        ];
        foreach (string statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            command.Parameters.AddWithValue("task", taskId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });

    private sealed class Transaction(Guid taskId, NpgsqlConnection connection, NpgsqlTransaction transaction)
        : ITaskStoreTransaction
    {
        private bool _committed;
        private bool _disposed;

        public Task<TaskStateRecord?> LoadAsync(CancellationToken cancellationToken) =>
            ReadAsync(connection, transaction, taskId, cancellationToken);

        public Task SaveAsync(TaskStateRecord record, CancellationToken cancellationToken)
        {
            if (record.Plan.TaskId != taskId)
            {
                throw new InvalidOperationException("A transaction can only save its own task aggregate.");
            }

            return WriteAsync(connection, transaction, record, cancellationToken);
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (!_committed)
                {
                    try
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Preserve the original save/commit failure; rollback failure is secondary.
                    }
                }
            }
            finally
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
