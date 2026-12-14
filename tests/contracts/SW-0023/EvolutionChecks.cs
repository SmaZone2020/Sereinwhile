using Sereinwhile.Evolution;

namespace SW0023.EvolutionChecks;

internal static class EvolutionChecks
{
    private const string Owner = "owner-evolution";
    private static readonly Guid AgentId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000023");
    private static readonly Guid ProposalId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000024");
    private static readonly Guid OtherProposalId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000025");
    private static readonly Guid ExperimentId = Guid.Parse("e5f1f3c0-0d1b-4a6e-9a51-000000000026");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void ProposalReviewLifecycle()
    {
        var runtime = new EvolutionRuntime();
        EvolutionResult created = runtime.CreateProposal(
            Scope(),
            ProposalId,
            ProposalKind.Skill,
            "Faster summarizer",
            "The current prompt is too long.",
            new string('a', 64),
            Now);
        Check.Equal(EvolutionError.None, created.Error, "A draft proposal is created.");
        Check.Equal(ProposalState.Draft, created.Proposal?.State, "The proposal starts as a draft.");
        Check.Equal(1L, created.Proposal?.Version, "The draft version is 1.");

        EvolutionResult approved = runtime.Review(Scope(), ProposalId, "reviewer", approve: true, Now.AddMinutes(1));
        Check.Equal(EvolutionError.None, approved.Error, "A draft can be approved.");
        Check.Equal(ProposalState.Approved, approved.Proposal?.State, "The proposal is approved.");
        Check.Equal("reviewer", approved.Proposal?.Reviewer, "The reviewer is recorded.");
        Check.Equal(2L, approved.Proposal?.Version, "Review advances the version.");

        EvolutionResult secondReview = runtime.Review(Scope(), ProposalId, "reviewer", approve: false, Now.AddMinutes(2));
        Check.Equal(EvolutionError.StateConflict, secondReview.Error, "A decided proposal cannot be re-reviewed.");

        EvolutionResult rejected = runtime.CreateProposal(
            Scope(),
            OtherProposalId,
            ProposalKind.Rule,
            "Unsafe rule",
            "Test rejection.",
            new string('b', 64),
            Now);
        Check.Equal(EvolutionError.None, rejected.Error, "A second draft is created.");
        Check.Equal(
            EvolutionError.None,
            runtime.Review(Scope(), OtherProposalId, "reviewer", approve: false, Now.AddMinutes(3)).Error,
            "A draft can be rejected.");
        Check.Equal(ProposalState.Rejected, runtime.GetProposal(Scope(), OtherProposalId)?.State, "The second proposal is rejected.");
    }

    public static void ExperimentRequiresApprovalAndDoesNotApply()
    {
        var runtime = new EvolutionRuntime();
        Check.Equal(
            EvolutionError.None,
            runtime.CreateProposal(Scope(), ProposalId, ProposalKind.Prompt, "Prompt tweak", "Evidence.", new string('c', 64), Now).Error,
            "The proposal is created.");

        Check.Equal(
            EvolutionError.NotApproved,
            runtime.StartExperiment(Scope(), ExperimentId, ProposalId, "The shorter prompt is better.", Now).Error,
            "An unreviewed proposal cannot start an experiment.");

        Check.Equal(
            EvolutionError.None,
            runtime.Review(Scope(), ProposalId, "reviewer", approve: true, Now.AddMinutes(1)).Error,
            "The proposal is approved.");
        EvolutionResult started = runtime.StartExperiment(
            Scope(),
            ExperimentId,
            ProposalId,
            "The shorter prompt is better.",
            Now.AddMinutes(2));
        Check.Equal(EvolutionError.None, started.Error, "An approved proposal starts an isolated experiment.");
        Check.Equal(ExperimentState.Running, started.Experiment?.State, "The experiment is running.");

        EvolutionResult completed = runtime.CompleteExperiment(
            Scope(),
            ExperimentId,
            "quality=0.9",
            Now.AddMinutes(3));
        Check.Equal(EvolutionError.None, completed.Error, "The experiment completes.");
        Check.Equal(ExperimentState.Completed, completed.Experiment?.State, "The experiment is completed.");
        Check.Equal("quality=0.9", completed.Experiment?.Metrics, "The metrics are recorded.");
        Check.Equal(
            ProposalState.Approved,
            runtime.GetProposal(Scope(), ProposalId)?.State,
            "Completing an experiment does not apply the proposal.");
        Check.Equal(
            EvolutionError.StateConflict,
            runtime.CompleteExperiment(Scope(), ExperimentId, "again", Now.AddMinutes(4)).Error,
            "A completed experiment cannot complete again.");
    }

    public static void RevocationAndAbort()
    {
        var runtime = new EvolutionRuntime();
        Check.Equal(
            EvolutionError.None,
            runtime.CreateProposal(Scope(), ProposalId, ProposalKind.Plugin, "Plugin upgrade", "Evidence.", new string('d', 64), Now).Error,
            "The proposal is created.");
        Check.Equal(
            EvolutionError.None,
            runtime.Review(Scope(), ProposalId, "reviewer", approve: true, Now.AddMinutes(1)).Error,
            "The proposal is approved.");
        Check.Equal(
            EvolutionError.None,
            runtime.StartExperiment(Scope(), ExperimentId, ProposalId, "Hypothesis", Now.AddMinutes(2)).Error,
            "The experiment starts.");

        EvolutionResult revoked = runtime.Revoke(Scope(), ProposalId, Now.AddMinutes(3));
        Check.Equal(EvolutionError.None, revoked.Error, "The proposal can be revoked.");
        Check.Equal(ProposalState.Revoked, revoked.Proposal?.State, "The proposal is revoked.");
        Check.Equal(revoked.Proposal, runtime.Revoke(Scope(), ProposalId, Now.AddMinutes(4)).Proposal, "Revocation is idempotent.");

        Check.Equal(
            EvolutionError.NotApproved,
            runtime.StartExperiment(Scope(), Guid.NewGuid(), ProposalId, "Another", Now.AddMinutes(5)).Error,
            "A revoked proposal cannot start a new experiment.");

        Check.Equal(
            EvolutionError.None,
            runtime.AbortExperiment(Scope(), ExperimentId, Now.AddMinutes(6)).Error,
            "A running experiment can be aborted.");
        Check.Equal(ExperimentState.Aborted, runtime.GetExperiment(Scope(), ExperimentId)?.State, "The experiment is aborted.");
    }

    public static void ValidationAndScope()
    {
        var runtime = new EvolutionRuntime();
        Check.Equal(
            EvolutionError.InvalidRequest,
            runtime.CreateProposal(Scope(), Guid.Empty, ProposalKind.Skill, "x", "y", new string('a', 64), Now).Error,
            "An empty proposal id is invalid.");
        Check.Equal(
            EvolutionError.InvalidRequest,
            runtime.CreateProposal(Scope(), ProposalId, ProposalKind.Skill, "x", "y", "bad", Now).Error,
            "A malformed source hash is invalid.");
        Check.Equal(
            EvolutionError.NotFound,
            runtime.Review(Scope(), Guid.NewGuid(), "reviewer", approve: true, Now).Error,
            "An unknown proposal is not found.");
        Check.Equal(
            EvolutionError.NotFound,
            runtime.CompleteExperiment(Scope(), Guid.NewGuid(), "metrics", Now).Error,
            "An unknown experiment is not found.");
        Check.Equal(
            EvolutionError.NotFound,
            runtime.StartExperiment(new EvolutionScope("other-owner", AgentId), ExperimentId, ProposalId, "x", Now).Error,
            "An unknown proposal in another scope is not found.");
    }

    private static EvolutionScope Scope() => new(Owner, AgentId);
}
