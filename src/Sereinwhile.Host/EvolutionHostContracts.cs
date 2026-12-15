using System.Text.Json.Serialization;
using Sereinwhile.Evolution;

namespace Sereinwhile.Host;

public sealed record EvolutionProposalDto(
    Guid ProposalId,
    string Kind,
    string Title,
    string Rationale,
    string SourceHash,
    string State,
    string? Reviewer,
    DateTimeOffset UpdatedAt,
    long Version);

public sealed record LabExperimentDto(
    Guid ExperimentId,
    Guid ProposalId,
    string Hypothesis,
    string Metrics,
    string State,
    DateTimeOffset UpdatedAt);

public sealed record EvolutionProposalListDto(IReadOnlyList<EvolutionProposalDto> Proposals);

public sealed record LabExperimentListDto(IReadOnlyList<LabExperimentDto> Experiments);

public sealed record EvolutionResponseDto(EvolutionProposalDto? Proposal, LabExperimentDto? Experiment);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateEvolutionProposalRequest(
    Guid? ProposalId,
    string Kind,
    string Title,
    string Rationale,
    string SourceHash);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewEvolutionProposalRequest(bool Approve);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartLabExperimentRequest(Guid? ExperimentId, string Hypothesis);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CompleteLabExperimentRequest(string Metrics);

internal static class EvolutionDtoMapper
{
    public static EvolutionResponseDto FromResult(EvolutionResult result) =>
        new(
            result.Proposal is null ? null : FromProposal(result.Proposal),
            result.Experiment is null ? null : FromExperiment(result.Experiment));

    public static EvolutionProposalDto FromProposal(EvolutionProposal proposal) =>
        new(
            proposal.ProposalId,
            proposal.Kind.ToString(),
            proposal.Title,
            proposal.Rationale,
            proposal.SourceHash,
            proposal.State.ToString(),
            proposal.Reviewer,
            proposal.UpdatedAt,
            proposal.Version);

    public static LabExperimentDto FromExperiment(LabExperiment experiment) =>
        new(
            experiment.ExperimentId,
            experiment.ProposalId,
            experiment.Hypothesis,
            experiment.Metrics,
            experiment.State.ToString(),
            experiment.UpdatedAt);
}
