using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Sereinwhile.Evolution.Postgres;

/// <summary>
/// PostgreSQL-backed evolution/lab store over the SW-0023 schema. The caller
/// applies the schema; this adapter performs no migration. Proposal decisions and
/// experiment transitions lock their row, so a review cannot race an experiment
/// start and a completed experiment cannot be reopened.
/// </summary>
public sealed class PostgresEvolutionStore : IAsyncDisposable
{
    private const string ProposalSelectColumns = """
        SELECT proposal_id, kind, title, rationale, source_hash, state,
               reviewer, updated_at, version
        """;

    private const string ExperimentSelectColumns = """
        SELECT experiment_id, proposal_id, hypothesis, metrics, state, updated_at
        """;

    private const string ProposalSelect = $"""
        {ProposalSelectColumns}
        FROM sereinwhile.evolution_proposal
        WHERE owner_user_id = @owner AND agent_id = @agent AND proposal_id = @proposal
        """;

    private const string ExperimentSelect = $"""
        {ExperimentSelectColumns}
        FROM sereinwhile.evolution_experiment
        WHERE owner_user_id = @owner AND agent_id = @agent AND experiment_id = @experiment
        """;

    private readonly NpgsqlDataSource _dataSource;

    public PostgresEvolutionStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public async ValueTask<EvolutionResult> CreateProposalAsync(
        EvolutionScope scope,
        Guid proposalId,
        ProposalKind kind,
        string title,
        string rationale,
        string sourceHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope)
            || proposalId == Guid.Empty
            || !Enum.IsDefined(kind)
            || string.IsNullOrWhiteSpace(title)
            || title.Length > 256
            || string.IsNullOrWhiteSpace(rationale)
            || rationale.Length > 4_096
            || !IsHash(sourceHash)
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid proposal");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.evolution_proposal (
                owner_user_id, agent_id, proposal_id, kind, title, rationale,
                source_hash, state, reviewer, updated_at, version)
            VALUES (@owner, @agent, @proposal, @kind, @title, @rationale,
                    @sourceHash, 'Draft', NULL, @updatedAt, 1)
            ON CONFLICT DO NOTHING
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("proposal", proposalId);
        command.Parameters.AddWithValue("kind", kind.ToString());
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("rationale", rationale);
        command.Parameters.AddWithValue("sourceHash", sourceHash);
        AddTimestamp(command, "updatedAt", now);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
        {
            return Error(EvolutionError.StateConflict, "proposal already exists");
        }

        return new EvolutionResult(
            EvolutionError.None,
            Proposal: new EvolutionProposal(
                proposalId,
                scope,
                kind,
                title,
                rationale,
                sourceHash,
                ProposalState.Draft,
                Reviewer: null,
                now,
                Version: 1),
            Detail: "draft created");
    }

    public async ValueTask<EvolutionResult> ReviewAsync(
        EvolutionScope scope,
        Guid proposalId,
        string reviewer,
        bool approve,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope)
            || proposalId == Guid.Empty
            || string.IsNullOrWhiteSpace(reviewer)
            || reviewer.Length > 128
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid review");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        EvolutionProposal? proposal = await ReadProposalForUpdateAsync(connection, transaction, scope, proposalId, cancellationToken)
            .ConfigureAwait(false);
        if (proposal is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.NotFound, "proposal not found");
        }

        if (proposal.State != ProposalState.Draft)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.StateConflict, "only a draft can be reviewed");
        }

        ProposalState state = approve ? ProposalState.Approved : ProposalState.Rejected;
        await UpdateProposalAsync(connection, transaction, scope, proposalId, state, reviewer, now, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new EvolutionResult(
            EvolutionError.None,
            Proposal: proposal with
            {
                State = state,
                Reviewer = reviewer,
                UpdatedAt = now,
                Version = proposal.Version + 1,
            },
            Detail: approve ? "approved" : "rejected");
    }

    public async ValueTask<EvolutionResult> RevokeAsync(
        EvolutionScope scope,
        Guid proposalId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || proposalId == Guid.Empty || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid revocation");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        EvolutionProposal? proposal = await ReadProposalForUpdateAsync(connection, transaction, scope, proposalId, cancellationToken)
            .ConfigureAwait(false);
        if (proposal is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.NotFound, "proposal not found");
        }

        if (proposal.State == ProposalState.Revoked)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new EvolutionResult(EvolutionError.None, Proposal: proposal, Detail: "already revoked");
        }

        await UpdateProposalAsync(connection, transaction, scope, proposalId, ProposalState.Revoked, proposal.Reviewer, now, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new EvolutionResult(
            EvolutionError.None,
            Proposal: proposal with
            {
                State = ProposalState.Revoked,
                UpdatedAt = now,
                Version = proposal.Version + 1,
            },
            Detail: "revoked");
    }

    public async ValueTask<EvolutionResult> StartExperimentAsync(
        EvolutionScope scope,
        Guid experimentId,
        Guid proposalId,
        string hypothesis,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope)
            || experimentId == Guid.Empty
            || proposalId == Guid.Empty
            || string.IsNullOrWhiteSpace(hypothesis)
            || hypothesis.Length > 1_024
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid experiment");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        EvolutionProposal? proposal = await ReadProposalForUpdateAsync(connection, transaction, scope, proposalId, cancellationToken)
            .ConfigureAwait(false);
        if (proposal is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.NotFound, "proposal not found");
        }

        if (proposal.State != ProposalState.Approved)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.NotApproved, "proposal is not approved");
        }

        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO sereinwhile.evolution_experiment (
                owner_user_id, agent_id, experiment_id, proposal_id,
                hypothesis, metrics, state, updated_at)
            VALUES (@owner, @agent, @experiment, @proposal,
                    @hypothesis, '', 'Running', @updatedAt)
            ON CONFLICT DO NOTHING
            """,
            connection,
            transaction))
        {
            AddScope(command, scope);
            command.Parameters.AddWithValue("experiment", experimentId);
            command.Parameters.AddWithValue("proposal", proposalId);
            command.Parameters.AddWithValue("hypothesis", hypothesis);
            AddTimestamp(command, "updatedAt", now);
            int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return Error(EvolutionError.StateConflict, "experiment already exists");
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new EvolutionResult(
            EvolutionError.None,
            Experiment: new LabExperiment(
                experimentId,
                scope,
                proposalId,
                hypothesis,
                Metrics: string.Empty,
                ExperimentState.Running,
                now),
            Detail: "experiment started");
    }

    public async ValueTask<EvolutionResult> CompleteExperimentAsync(
        EvolutionScope scope,
        Guid experimentId,
        string metrics,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope)
            || experimentId == Guid.Empty
            || string.IsNullOrWhiteSpace(metrics)
            || metrics.Length > 4_096
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid experiment completion");
        }

        return await FinishExperimentAsync(
                scope,
                experimentId,
                ExperimentState.Completed,
                metrics,
                now,
                "experiment completed; no install/apply was performed",
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<EvolutionResult> AbortExperimentAsync(
        EvolutionScope scope,
        Guid experimentId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || experimentId == Guid.Empty || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid abort");
        }

        return await FinishExperimentAsync(
                scope,
                experimentId,
                ExperimentState.Aborted,
                metrics: null,
                now,
                "aborted",
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<EvolutionProposal?> GetProposalAsync(
        EvolutionScope scope,
        Guid proposalId,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || proposalId == Guid.Empty)
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await ReadProposalAsync(connection, null, scope, proposalId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<LabExperiment?> GetExperimentAsync(
        EvolutionScope scope,
        Guid experimentId,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || experimentId == Guid.Empty)
        {
            return null;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await ReadExperimentAsync(connection, null, scope, experimentId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<EvolutionProposal>> ListProposalsAsync(
        EvolutionScope scope,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || limit is < 1 or > 100)
        {
            return Array.Empty<EvolutionProposal>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            {ProposalSelectColumns}
            FROM sereinwhile.evolution_proposal
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY updated_at DESC, proposal_id DESC
            LIMIT @limit
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("limit", limit);
        var proposals = new List<EvolutionProposal>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            proposals.Add(MapProposal(reader, scope));
        }

        return proposals;
    }

    public async ValueTask<IReadOnlyList<LabExperiment>> ListExperimentsAsync(
        EvolutionScope scope,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!ValidateScope(scope) || limit is < 1 or > 100)
        {
            return Array.Empty<LabExperiment>();
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            {ExperimentSelectColumns}
            FROM sereinwhile.evolution_experiment
            WHERE owner_user_id = @owner AND agent_id = @agent
            ORDER BY updated_at DESC, experiment_id DESC
            LIMIT @limit
            """,
            connection);
        AddScope(command, scope);
        command.Parameters.AddWithValue("limit", limit);
        var experiments = new List<LabExperiment>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            experiments.Add(MapExperiment(reader, scope));
        }

        return experiments;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private async ValueTask<EvolutionResult> FinishExperimentAsync(
        EvolutionScope scope,
        Guid experimentId,
        ExperimentState state,
        string? metrics,
        DateTimeOffset now,
        string detail,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken).ConfigureAwait(false);

        LabExperiment? experiment = await ReadExperimentForUpdateAsync(connection, transaction, scope, experimentId, cancellationToken)
            .ConfigureAwait(false);
        if (experiment is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.NotFound, "experiment not found");
        }

        if (experiment.State != ExperimentState.Running)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error(EvolutionError.StateConflict, "experiment is not running");
        }

        string storedMetrics = metrics ?? experiment.Metrics;
        await using (var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.evolution_experiment
            SET state = @state, metrics = @metrics, updated_at = @updatedAt
            WHERE owner_user_id = @owner AND agent_id = @agent AND experiment_id = @experiment
            """,
            connection,
            transaction))
        {
            AddScope(command, scope);
            command.Parameters.AddWithValue("experiment", experimentId);
            command.Parameters.AddWithValue("state", state.ToString());
            command.Parameters.AddWithValue("metrics", storedMetrics);
            AddTimestamp(command, "updatedAt", now);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new EvolutionResult(
            EvolutionError.None,
            Experiment: experiment with
            {
                State = state,
                Metrics = storedMetrics,
                UpdatedAt = now,
            },
            Detail: detail);
    }

    private static async Task<EvolutionProposal?> ReadProposalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        EvolutionScope scope,
        Guid proposalId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(ProposalSelect, connection, transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("proposal", proposalId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapProposal(reader, scope) : null;
    }

    private static async Task<EvolutionProposal?> ReadProposalForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        EvolutionScope scope,
        Guid proposalId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"{ProposalSelect} FOR UPDATE", connection, transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("proposal", proposalId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapProposal(reader, scope) : null;
    }

    private static async Task<LabExperiment?> ReadExperimentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        EvolutionScope scope,
        Guid experimentId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(ExperimentSelect, connection, transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("experiment", experimentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapExperiment(reader, scope) : null;
    }

    private static async Task<LabExperiment?> ReadExperimentForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        EvolutionScope scope,
        Guid experimentId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"{ExperimentSelect} FOR UPDATE", connection, transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("experiment", experimentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapExperiment(reader, scope) : null;
    }

    private static async Task UpdateProposalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        EvolutionScope scope,
        Guid proposalId,
        ProposalState state,
        string? reviewer,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE sereinwhile.evolution_proposal
            SET state = @state, reviewer = @reviewer, updated_at = @updatedAt, version = version + 1
            WHERE owner_user_id = @owner AND agent_id = @agent AND proposal_id = @proposal
            """,
            connection,
            transaction);
        AddScope(command, scope);
        command.Parameters.AddWithValue("proposal", proposalId);
        command.Parameters.AddWithValue("state", state.ToString());
        command.Parameters.Add(new NpgsqlParameter("reviewer", NpgsqlDbType.Text)
        {
            Value = (object?)reviewer ?? DBNull.Value,
        });
        AddTimestamp(command, "updatedAt", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static EvolutionProposal MapProposal(NpgsqlDataReader reader, EvolutionScope scope) =>
        new(
            reader.GetGuid(0),
            scope,
            Enum.Parse<ProposalKind>(reader.GetString(1)),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            Enum.Parse<ProposalState>(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            ToOffset(reader.GetDateTime(7)),
            reader.GetInt64(8));

    private static LabExperiment MapExperiment(NpgsqlDataReader reader, EvolutionScope scope) =>
        new(
            reader.GetGuid(0),
            scope,
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            Enum.Parse<ExperimentState>(reader.GetString(4)),
            ToOffset(reader.GetDateTime(5)));

    private static void AddScope(NpgsqlCommand command, EvolutionScope scope)
    {
        command.Parameters.AddWithValue("owner", scope.OwnerUserId);
        command.Parameters.AddWithValue("agent", scope.AgentId);
    }

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.UtcDateTime,
        });

    private static EvolutionResult Error(EvolutionError error, string detail) =>
        new(error, Detail: detail);

    private static bool ValidateScope(EvolutionScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty;

    private static bool IsHash(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
