namespace Sereinwhile.Evolution;

/// <summary>
/// In-memory evolution/lab workflow. A draft must be explicitly reviewed before
/// an isolated experiment can start; completing an experiment never installs a
/// skill, changes a prompt or applies a rule. State is not durable.
/// </summary>
public sealed class EvolutionRuntime
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, EvolutionProposal> _proposals = [];
    private readonly Dictionary<Guid, LabExperiment> _experiments = [];

    public EvolutionResult CreateProposal(
        EvolutionScope scope,
        Guid proposalId,
        ProposalKind kind,
        string title,
        string rationale,
        string sourceHash,
        DateTimeOffset now)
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

        lock (_gate)
        {
            if (_proposals.ContainsKey(proposalId))
            {
                return Error(EvolutionError.StateConflict, "proposal already exists");
            }

            var proposal = new EvolutionProposal(
                proposalId,
                scope,
                kind,
                title,
                rationale,
                sourceHash,
                ProposalState.Draft,
                Reviewer: null,
                now,
                Version: 1);
            _proposals.Add(proposalId, proposal);
            return new EvolutionResult(EvolutionError.None, Proposal: proposal, Detail: "draft created");
        }
    }

    public EvolutionResult Review(
        EvolutionScope scope,
        Guid proposalId,
        string reviewer,
        bool approve,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || proposalId == Guid.Empty
            || string.IsNullOrWhiteSpace(reviewer)
            || reviewer.Length > 128
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid review");
        }

        lock (_gate)
        {
            if (!_proposals.TryGetValue(proposalId, out EvolutionProposal? proposal) || proposal.Scope != scope)
            {
                return Error(EvolutionError.NotFound, "proposal not found");
            }

            if (proposal.State != ProposalState.Draft)
            {
                return Error(EvolutionError.StateConflict, "only a draft can be reviewed");
            }

            EvolutionProposal reviewed = proposal with
            {
                State = approve ? ProposalState.Approved : ProposalState.Rejected,
                Reviewer = reviewer,
                UpdatedAt = now,
                Version = proposal.Version + 1,
            };
            _proposals[proposalId] = reviewed;
            return new EvolutionResult(EvolutionError.None, Proposal: reviewed, Detail: approve ? "approved" : "rejected");
        }
    }

    public EvolutionResult Revoke(EvolutionScope scope, Guid proposalId, DateTimeOffset now)
    {
        if (!ValidateScope(scope) || proposalId == Guid.Empty || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid revocation");
        }

        lock (_gate)
        {
            if (!_proposals.TryGetValue(proposalId, out EvolutionProposal? proposal) || proposal.Scope != scope)
            {
                return Error(EvolutionError.NotFound, "proposal not found");
            }

            if (proposal.State == ProposalState.Revoked)
            {
                return new EvolutionResult(EvolutionError.None, Proposal: proposal, Detail: "already revoked");
            }

            EvolutionProposal revoked = proposal with
            {
                State = ProposalState.Revoked,
                UpdatedAt = now,
                Version = proposal.Version + 1,
            };
            _proposals[proposalId] = revoked;
            return new EvolutionResult(EvolutionError.None, Proposal: revoked, Detail: "revoked");
        }
    }

    public EvolutionResult StartExperiment(
        EvolutionScope scope,
        Guid experimentId,
        Guid proposalId,
        string hypothesis,
        DateTimeOffset now)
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

        lock (_gate)
        {
            if (!_proposals.TryGetValue(proposalId, out EvolutionProposal? proposal) || proposal.Scope != scope)
            {
                return Error(EvolutionError.NotFound, "proposal not found");
            }

            if (proposal.State != ProposalState.Approved)
            {
                return Error(EvolutionError.NotApproved, "proposal is not approved");
            }

            if (_experiments.ContainsKey(experimentId))
            {
                return Error(EvolutionError.StateConflict, "experiment already exists");
            }

            var experiment = new LabExperiment(
                experimentId,
                scope,
                proposalId,
                hypothesis,
                Metrics: string.Empty,
                ExperimentState.Running,
                now);
            _experiments.Add(experimentId, experiment);
            return new EvolutionResult(EvolutionError.None, Experiment: experiment, Detail: "experiment started");
        }
    }

    public EvolutionResult CompleteExperiment(
        EvolutionScope scope,
        Guid experimentId,
        string metrics,
        DateTimeOffset now)
    {
        if (!ValidateScope(scope)
            || experimentId == Guid.Empty
            || string.IsNullOrWhiteSpace(metrics)
            || metrics.Length > 4_096
            || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid experiment completion");
        }

        lock (_gate)
        {
            if (!_experiments.TryGetValue(experimentId, out LabExperiment? experiment) || experiment.Scope != scope)
            {
                return Error(EvolutionError.NotFound, "experiment not found");
            }

            if (experiment.State != ExperimentState.Running)
            {
                return Error(EvolutionError.StateConflict, "experiment is not running");
            }

            LabExperiment completed = experiment with
            {
                State = ExperimentState.Completed,
                Metrics = metrics,
                UpdatedAt = now,
            };
            _experiments[experimentId] = completed;
            return new EvolutionResult(EvolutionError.None, Experiment: completed, Detail: "experiment completed; no install/apply was performed");
        }
    }

    public EvolutionResult AbortExperiment(EvolutionScope scope, Guid experimentId, DateTimeOffset now)
    {
        if (!ValidateScope(scope) || experimentId == Guid.Empty || now == default)
        {
            return Error(EvolutionError.InvalidRequest, "invalid abort");
        }

        lock (_gate)
        {
            if (!_experiments.TryGetValue(experimentId, out LabExperiment? experiment) || experiment.Scope != scope)
            {
                return Error(EvolutionError.NotFound, "experiment not found");
            }

            if (experiment.State != ExperimentState.Running)
            {
                return Error(EvolutionError.StateConflict, "experiment is not running");
            }

            LabExperiment aborted = experiment with { State = ExperimentState.Aborted, UpdatedAt = now };
            _experiments[experimentId] = aborted;
            return new EvolutionResult(EvolutionError.None, Experiment: aborted, Detail: "aborted");
        }
    }

    public EvolutionProposal? GetProposal(EvolutionScope scope, Guid proposalId) =>
        _proposals.TryGetValue(proposalId, out EvolutionProposal? proposal) && proposal.Scope == scope
            ? proposal
            : null;

    public LabExperiment? GetExperiment(EvolutionScope scope, Guid experimentId) =>
        _experiments.TryGetValue(experimentId, out LabExperiment? experiment) && experiment.Scope == scope
            ? experiment
            : null;

    private static bool ValidateScope(EvolutionScope scope) =>
        scope is not null
        && !string.IsNullOrWhiteSpace(scope.OwnerUserId)
        && scope.OwnerUserId.Length <= 128
        && scope.AgentId != Guid.Empty;

    private static bool IsHash(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static EvolutionResult Error(EvolutionError error, string detail) =>
        new(error, Detail: detail);
}
