using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Cognition.Postgres;

/// <summary>
/// PostgreSQL-backed optimistic cognitive store over the SW-0045 schema. The
/// caller applies the schema; this adapter performs no migration. Event ids are
/// deduplicated per owner and Agent, and commits are guarded by the blackboard
/// version.
/// </summary>
public sealed class PostgresCognitiveStore : ICognitiveStore, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresCognitiveStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<EventRecordResult> RecordEventAsync(
        CognitiveEvent cognitiveEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cognitiveEvent);
        ValidateKey(cognitiveEvent.OwnerUserId, cognitiveEvent.AgentId);
        if (!IsIdentifier(cognitiveEvent.EventId))
        {
            throw new ArgumentException("The event id is required.", nameof(cognitiveEvent));
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        await EnsureStateAsync(
            connection,
            transaction,
            cognitiveEvent.OwnerUserId,
            cognitiveEvent.AgentId,
            cognitiveEvent.OccurredAt,
            cancellationToken).ConfigureAwait(false);

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.cognitive_event (
                owner_user_id, agent_id, event_id, kind, summary, occurred_at, recorded_at)
            VALUES (@owner, @agent, @event, @kind, @summary, @occurredAt, @recordedAt)
            ON CONFLICT DO NOTHING
            """,
            connection,
            transaction))
        {
            insert.Parameters.AddWithValue("owner", cognitiveEvent.OwnerUserId);
            insert.Parameters.AddWithValue("agent", cognitiveEvent.AgentId);
            insert.Parameters.AddWithValue("event", cognitiveEvent.EventId);
            insert.Parameters.AddWithValue("kind", cognitiveEvent.Kind.ToString());
            insert.Parameters.AddWithValue("summary", cognitiveEvent.Summary);
            AddTimestamp(insert, "occurredAt", cognitiveEvent.OccurredAt);
            AddTimestamp(insert, "recordedAt", DateTimeOffset.UtcNow);
            int inserted = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            BlackboardState state = await ReadStateAsync(
                connection,
                transaction,
                cognitiveEvent.OwnerUserId,
                cognitiveEvent.AgentId,
                cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The cognitive state was not found.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new EventRecordResult(inserted == 0, state);
        }
    }

    public async ValueTask<BlackboardState> ReadAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        await EnsureStateAsync(connection, transaction, ownerUserId, agentId, DateTimeOffset.UtcNow, cancellationToken)
            .ConfigureAwait(false);
        BlackboardState state = await ReadStateAsync(connection, transaction, ownerUserId, agentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The cognitive state was not found.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return state;
    }

    public async ValueTask<CommitResult> CommitAsync(
        string ownerUserId,
        Guid agentId,
        long expectedVersion,
        CognitiveProposal proposal,
        DateTimeOffset committedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);
        await EnsureStateAsync(connection, transaction, ownerUserId, agentId, committedAt, cancellationToken)
            .ConfigureAwait(false);
        BlackboardState state = await ReadStateAsync(
            connection,
            transaction,
            ownerUserId,
            agentId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The cognitive state was not found.");

        if (expectedVersion < 0
            || state.Version != expectedVersion
            || proposal.ExpectedVersion != expectedVersion)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CommitResult(CognitiveErrorCode.VersionConflict, null, state);
        }

        if (proposal.Action == CognitiveAction.Rest)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CommitResult(CognitiveErrorCode.ProposalRejected, null, state);
        }

        long nextVersion;
        try
        {
            nextVersion = checked(state.Version + 1);
        }
        catch (OverflowException)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CommitResult(CognitiveErrorCode.VersionConflict, null, state);
        }

        string? focus = proposal.Action is CognitiveAction.Observe
            or CognitiveAction.Explore
            or CognitiveAction.Learn
            or CognitiveAction.Continue
            or CognitiveAction.Propose
            ? proposal.Scope
            : state.Focus;
        BlackboardState next = state with
        {
            Version = nextVersion,
            Focus = focus,
            UpdatedAt = committedAt,
        };
        var commit = new ProposalCommit(
            proposal.ProposalId,
            proposal.Action,
            proposal.Scope,
            proposal.ExpectedOutcome,
            nextVersion,
            committedAt);

        await using (var update = new NpgsqlCommand(
            """
            UPDATE sereinwhile.cognitive_state
            SET version = @version, focus = @focus, updated_at = @updatedAt
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection,
            transaction))
        {
            update.Parameters.AddWithValue("version", nextVersion);
            update.Parameters.Add(new NpgsqlParameter("focus", NpgsqlDbType.Text) { Value = (object?)focus ?? DBNull.Value });
            update.Parameters.AddWithValue("owner", ownerUserId);
            update.Parameters.AddWithValue("agent", agentId);
            AddTimestamp(update, "updatedAt", committedAt);
            int affected = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new CommitResult(CognitiveErrorCode.VersionConflict, null, state);
            }
        }

        await using (var upsertCommit = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.cognitive_commit (
                owner_user_id, agent_id, proposal_id, action, scope,
                expected_outcome, version, committed_at)
            VALUES (@owner, @agent, @proposal, @action, @scope, @outcome, @version, @committedAt)
            ON CONFLICT (owner_user_id, agent_id) DO UPDATE SET
                proposal_id = EXCLUDED.proposal_id,
                action = EXCLUDED.action,
                scope = EXCLUDED.scope,
                expected_outcome = EXCLUDED.expected_outcome,
                version = EXCLUDED.version,
                committed_at = EXCLUDED.committed_at
            """,
            connection,
            transaction))
        {
            upsertCommit.Parameters.AddWithValue("owner", ownerUserId);
            upsertCommit.Parameters.AddWithValue("agent", agentId);
            upsertCommit.Parameters.AddWithValue("proposal", proposal.ProposalId);
            upsertCommit.Parameters.AddWithValue("action", proposal.Action.ToString());
            upsertCommit.Parameters.AddWithValue("scope", proposal.Scope);
            upsertCommit.Parameters.AddWithValue("outcome", proposal.ExpectedOutcome);
            upsertCommit.Parameters.AddWithValue("version", nextVersion);
            AddTimestamp(upsertCommit, "committedAt", committedAt);
            await upsertCommit.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CommitResult(CognitiveErrorCode.None, commit, next);
    }

    public async ValueTask<ProposalCommit?> ReadCommittedAsync(
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        ValidateKey(ownerUserId, agentId);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT proposal_id, action, scope, expected_outcome, version, committed_at
            FROM sereinwhile.cognitive_commit
            WHERE owner_user_id = @owner AND agent_id = @agent
            """,
            connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("agent", agentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (!Enum.TryParse(reader.GetString(1), ignoreCase: false, out CognitiveAction action)
            || !Enum.IsDefined(action))
        {
            throw new InvalidOperationException("The stored cognitive action is invalid.");
        }

        return new ProposalCommit(
            reader.GetString(0),
            action,
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt64(4),
            ToOffset(reader.GetDateTime(5)));
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private static async Task EnsureStateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.cognitive_state (
                owner_user_id, agent_id, version, focus, pending_reflections, updated_at)
            VALUES (@owner, @agent, 0, NULL, 0, @updatedAt)
            ON CONFLICT DO NOTHING
            """,
            connection,
            transaction);
        insert.Parameters.AddWithValue("owner", ownerUserId);
        insert.Parameters.AddWithValue("agent", agentId);
        AddTimestamp(insert, "updatedAt", createdAt == default ? DateTimeOffset.UtcNow : createdAt);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<BlackboardState?> ReadStateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string ownerUserId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            """
            SELECT version, focus, pending_reflections, updated_at
            FROM sereinwhile.cognitive_state
            WHERE owner_user_id = @owner AND agent_id = @agent
            FOR UPDATE
            """,
            connection,
            transaction);
        select.Parameters.AddWithValue("owner", ownerUserId);
        select.Parameters.AddWithValue("agent", agentId);
        await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new BlackboardState(
            ownerUserId,
            agentId,
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetInt32(2),
            ToOffset(reader.GetDateTime(3)));
    }

    private static void ValidateKey(string ownerUserId, Guid agentId)
    {
        if (!IsIdentifier(ownerUserId))
        {
            throw new ArgumentException("A bounded owner id is required.", nameof(ownerUserId));
        }

        if (agentId == Guid.Empty)
        {
            throw new ArgumentException("An Agent id is required.", nameof(agentId));
        }
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
