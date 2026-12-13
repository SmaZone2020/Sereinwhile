using Npgsql;
using Sereinwhile.Evolution;
using Sereinwhile.Evolution.Postgres;

namespace SW0023.PostgresChecks;

internal static class EvolutionChecks
{
    private const string Owner = "owner-evolution-pg";
    private static readonly Guid AgentId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly Guid ProposalId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000024");
    private static readonly Guid ExperimentId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000025");
    private static readonly Guid SecondProposalId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000026");
    private static readonly Guid SecondExperimentId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000027");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static async Task ProposalReviewAndRestartAsync(string connectionString)
    {
        await using (var store = new PostgresEvolutionStore(connectionString))
        {
            Check.Equal(
                EvolutionError.None,
                (await store.CreateProposalAsync(
                    Scope(),
                    ProposalId,
                    ProposalKind.Prompt,
                    "A reviewed prompt",
                    "Evidence supports the change.",
                    new string('a', 64),
                    Now,
                    CancellationToken.None)).Error,
                "A durable proposal draft is created.");
            Check.Equal(
                EvolutionError.StateConflict,
                (await store.CreateProposalAsync(
                    Scope(),
                    ProposalId,
                    ProposalKind.Prompt,
                    "A reviewed prompt",
                    "Evidence supports the change.",
                    new string('a', 64),
                    Now,
                    CancellationToken.None)).Error,
                "A duplicate durable proposal is rejected.");

            EvolutionResult approved = await store.ReviewAsync(
                Scope(),
                ProposalId,
                "owner",
                approve: true,
                Now.AddMinutes(1),
                CancellationToken.None);
            Check.Equal(EvolutionError.None, approved.Error, "The durable draft is approved.");
            Check.Equal(ProposalState.Approved, approved.Proposal?.State, "The durable proposal is approved.");
            Check.Equal(2L, approved.Proposal?.Version, "The durable review increments the version.");
            Check.Equal("owner", approved.Proposal?.Reviewer, "The durable reviewer is recorded.");

            Check.Equal(
                EvolutionError.StateConflict,
                (await store.ReviewAsync(
                    Scope(),
                    ProposalId,
                    "owner",
                    approve: false,
                    Now.AddMinutes(2),
                    CancellationToken.None)).Error,
                "A decided durable proposal cannot be reviewed again.");
        }

        await using (var restarted = new PostgresEvolutionStore(connectionString))
        {
            EvolutionProposal? read = await restarted.GetProposalAsync(Scope(), ProposalId, CancellationToken.None);
            Check.Equal(ProposalState.Approved, read?.State, "The durable approval survives a store restart.");
            Check.Equal(2L, read?.Version, "The durable proposal version survives a restart.");
            Check.Equal("A reviewed prompt", read?.Title, "The durable proposal content survives a restart.");

            EvolutionResult revoked = await restarted.RevokeAsync(Scope(), ProposalId, Now.AddMinutes(3), CancellationToken.None);
            Check.Equal(EvolutionError.None, revoked.Error, "The durable proposal can be revoked.");
            Check.Equal(ProposalState.Revoked, revoked.Proposal?.State, "The durable proposal is revoked.");
            EvolutionResult again = await restarted.RevokeAsync(Scope(), ProposalId, Now.AddMinutes(4), CancellationToken.None);
            Check.Equal(EvolutionError.None, again.Error, "Durable revocation is idempotent.");
            Check.Equal(3L, again.Proposal?.Version, "Idempotent durable revocation does not bump twice.");
        }
    }

    public static async Task ExperimentGatingAndLifecycleAsync(string connectionString)
    {
        await using (var store = new PostgresEvolutionStore(connectionString))
        {
            Check.Equal(
                EvolutionError.None,
                (await store.CreateProposalAsync(
                    Scope(),
                    SecondProposalId,
                    ProposalKind.Rule,
                    "A bounded rule",
                    "Hypothesis to test.",
                    new string('b', 64),
                    Now,
                    CancellationToken.None)).Error,
                "The durable experiment proposal is created.");
            Check.Equal(
                EvolutionError.NotApproved,
                (await store.StartExperimentAsync(
                    Scope(),
                    ExperimentId,
                    SecondProposalId,
                    "The rule reduces rework.",
                    Now.AddMinutes(1),
                    CancellationToken.None)).Error,
                "A durable experiment cannot start before approval.");

            await store.ReviewAsync(Scope(), SecondProposalId, "owner", approve: true, Now.AddMinutes(2), CancellationToken.None);
            EvolutionResult started = await store.StartExperimentAsync(
                Scope(),
                ExperimentId,
                SecondProposalId,
                "The rule reduces rework.",
                Now.AddMinutes(3),
                CancellationToken.None);
            Check.Equal(EvolutionError.None, started.Error, "The durable experiment starts.");
            Check.Equal(ExperimentState.Running, started.Experiment?.State, "The durable experiment is running.");
            Check.Equal(
                EvolutionError.StateConflict,
                (await store.StartExperimentAsync(
                    Scope(),
                    ExperimentId,
                    SecondProposalId,
                    "A duplicate.",
                    Now.AddMinutes(4),
                    CancellationToken.None)).Error,
                "A duplicate durable experiment is rejected.");

            EvolutionResult completed = await store.CompleteExperimentAsync(
                Scope(),
                ExperimentId,
                "metric: 0.9",
                Now.AddMinutes(5),
                CancellationToken.None);
            Check.Equal(EvolutionError.None, completed.Error, "The durable experiment completes.");
            Check.Equal(ExperimentState.Completed, completed.Experiment?.State, "The durable experiment is completed.");
            Check.Equal("metric: 0.9", completed.Experiment?.Metrics, "The durable metrics are retained.");
            Check.Equal(
                EvolutionError.StateConflict,
                (await store.AbortExperimentAsync(Scope(), ExperimentId, Now.AddMinutes(6), CancellationToken.None)).Error,
                "A completed durable experiment cannot be aborted.");

            EvolutionResult aborted = await store.StartExperimentAsync(
                Scope(),
                SecondExperimentId,
                SecondProposalId,
                "A second hypothesis.",
                Now.AddMinutes(7),
                CancellationToken.None);
            Check.Equal(EvolutionError.None, aborted.Error, "A second durable experiment starts.");
            Check.Equal(
                EvolutionError.None,
                (await store.AbortExperimentAsync(Scope(), SecondExperimentId, Now.AddMinutes(8), CancellationToken.None)).Error,
                "The second durable experiment aborts.");
        }

        await using (var restarted = new PostgresEvolutionStore(connectionString))
        {
            Check.Equal(
                ExperimentState.Completed,
                (await restarted.GetExperimentAsync(Scope(), ExperimentId, CancellationToken.None))?.State,
                "The durable experiment result survives a restart.");
            Check.Equal(
                ExperimentState.Aborted,
                (await restarted.GetExperimentAsync(Scope(), SecondExperimentId, CancellationToken.None))?.State,
                "The durable abort survives a restart.");
        }
    }

    public static async Task ConcurrencyAsync(string connectionString)
    {
        Guid proposalId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000028");
        Guid experimentId = Guid.Parse("a7b1f3c0-0d1b-4a6e-9a51-000000000029");
        await using var store = new PostgresEvolutionStore(connectionString);
        Check.Equal(
            EvolutionError.None,
            (await store.CreateProposalAsync(
                Scope(),
                proposalId,
                ProposalKind.Rule,
                "A concurrency proposal",
                "Lock test.",
                new string('d', 64),
                Now,
                CancellationToken.None)).Error,
            "The concurrency proposal is created.");
        Check.Equal(
            EvolutionError.None,
            (await store.ReviewAsync(Scope(), proposalId, "owner", approve: true, Now.AddMinutes(1), CancellationToken.None)).Error,
            "The concurrency proposal is approved.");

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(CancellationToken.None);
        await using (var command = new NpgsqlCommand(
            """
            SELECT proposal_id
            FROM sereinwhile.evolution_proposal
            WHERE owner_user_id = @owner AND agent_id = @agent AND proposal_id = @proposal
            FOR UPDATE
            """,
            connection,
            transaction))
        {
            command.Parameters.AddWithValue("owner", Owner);
            command.Parameters.AddWithValue("agent", AgentId);
            command.Parameters.AddWithValue("proposal", proposalId);
            Check.True(await command.ExecuteScalarAsync(CancellationToken.None) is Guid, "The test holds the proposal row lock.");
        }

        Task<EvolutionResult> pending = store.StartExperimentAsync(
            Scope(),
            experimentId,
            proposalId,
            "The lock serializes the start.",
            Now.AddMinutes(2),
            CancellationToken.None).AsTask();
        await Task.Delay(300);
        Check.True(!pending.IsCompleted, "A durable experiment start waits for the proposal lock.");

        await transaction.CommitAsync(CancellationToken.None);
        EvolutionResult started = await pending;
        Check.Equal(EvolutionError.None, started.Error, "The durable experiment starts after the lock is released.");
        Check.Equal(ExperimentState.Running, started.Experiment?.State, "The durable experiment is running.");
    }

    public static async Task ScopeAndValidationAsync(string connectionString)
    {
        await using var store = new PostgresEvolutionStore(connectionString);
        EvolutionScope other = new("other-owner", AgentId);
        Check.True(await store.GetProposalAsync(Scope(), SecondProposalId, CancellationToken.None) is not null, "The same-scope durable proposal is readable.");
        Check.True(await store.GetExperimentAsync(Scope(), ExperimentId, CancellationToken.None) is not null, "The same-scope durable experiment is readable.");
        Check.True(await store.GetProposalAsync(other, SecondProposalId, CancellationToken.None) is null, "Durable proposals are owner-scoped.");
        Check.True(await store.GetProposalAsync(new EvolutionScope(Owner, Guid.NewGuid()), SecondProposalId, CancellationToken.None) is null, "Durable proposals are Agent-scoped.");
        Check.Equal(
            EvolutionError.NotFound,
            (await store.ReviewAsync(other, SecondProposalId, "owner", approve: true, Now, CancellationToken.None)).Error,
            "Another durable owner cannot review a proposal.");
        Check.True(await store.GetExperimentAsync(other, ExperimentId, CancellationToken.None) is null, "Durable experiments are owner-scoped.");

        Check.Equal(
            EvolutionError.InvalidRequest,
            (await store.CreateProposalAsync(
                Scope(),
                Guid.NewGuid(),
                ProposalKind.Skill,
                "A proposal",
                "Rationale.",
                "not-a-hash",
                Now,
                CancellationToken.None)).Error,
            "An invalid durable source hash is rejected.");
        Check.Equal(
            EvolutionError.InvalidRequest,
            (await store.CreateProposalAsync(
                Scope(),
                Guid.NewGuid(),
                ProposalKind.Skill,
                " ",
                "Rationale.",
                new string('c', 64),
                Now,
                CancellationToken.None)).Error,
            "An empty durable title is rejected.");
        Check.Equal(
            EvolutionError.NotFound,
            (await store.RevokeAsync(Scope(), Guid.NewGuid(), Now, CancellationToken.None)).Error,
            "An unknown durable proposal is not found.");
        Check.Equal(
            EvolutionError.NotFound,
            (await store.CompleteExperimentAsync(Scope(), Guid.NewGuid(), "metrics", Now, CancellationToken.None)).Error,
            "An unknown durable experiment is not found.");
    }

    private static EvolutionScope Scope() => new(Owner, AgentId);
}
