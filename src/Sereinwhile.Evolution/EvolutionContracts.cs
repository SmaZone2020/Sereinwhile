namespace Sereinwhile.Evolution;

public sealed record EvolutionScope(string OwnerUserId, Guid AgentId);

public enum ProposalKind
{
    Skill = 0,
    Prompt,
    Rule,
    Plugin,
}

public enum ProposalState
{
    Draft = 0,
    Approved,
    Rejected,
    Applied,
    Revoked,
}

public sealed record EvolutionProposal(
    Guid ProposalId,
    EvolutionScope Scope,
    ProposalKind Kind,
    string Title,
    string Rationale,
    string SourceHash,
    ProposalState State,
    string? Reviewer,
    DateTimeOffset UpdatedAt,
    long Version);

public enum ExperimentState
{
    Planned = 0,
    Running,
    Completed,
    Aborted,
}

public sealed record LabExperiment(
    Guid ExperimentId,
    EvolutionScope Scope,
    Guid ProposalId,
    string Hypothesis,
    string Metrics,
    ExperimentState State,
    DateTimeOffset UpdatedAt);

public enum EvolutionError
{
    None = 0,
    InvalidRequest,
    NotFound,
    StateConflict,
    NotApproved,
    Denied,
}

public sealed record EvolutionResult(
    EvolutionError Error,
    EvolutionProposal? Proposal = null,
    LabExperiment? Experiment = null,
    string? Detail = null);
