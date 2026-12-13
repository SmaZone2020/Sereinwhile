using Sereinwhile.Cognition;

namespace Sereinwhile.Motivation;

/// <summary>
/// The seven bounded motivation channels from the cognitive-engine baseline.
/// The values are not calibrated product parameters in this slice.
/// </summary>
public enum MotivationDrive
{
    Curiosity = 0,
    Learning = 1,
    Relevance = 2,
    GoalProgress = 3,
    Novelty = 4,
    Uncertainty = 5,
    Maintenance = 6,
}

/// <summary>
/// One drive's bounded state and parameters. Growth and decay are expressed per
/// hour; the satisfaction factor is the k term in the normative formula.
/// </summary>
public sealed record MotivationDriveState(
    MotivationDrive Drive,
    double Weight,
    double Baseline,
    double Level,
    double GrowthPerHour,
    double DecayPerHour,
    double Saturation,
    double SatisfactionFactor);

/// <summary>
/// Immutable per-Agent motivation snapshot. Version is the optimistic guard used
/// by a future durable adapter; this slice only evolves it in memory.
/// </summary>
public sealed record MotivationSnapshot(
    string OwnerUserId,
    Guid AgentId,
    long Version,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MotivationDriveState> Drives);

/// <summary>
/// Deterministic scoring parameters. Defaults are illustrative, not calibrated;
/// the motivation values themselves are supplied by the caller or later Lab.
/// </summary>
public sealed record MotivationParameters(
    double Epsilon,
    double Alpha,
    double Beta,
    double Gamma,
    double MinimumUtility,
    double MaxElapsedHours)
{
    public static MotivationParameters Default { get; } = new(
        Epsilon: 0.000001,
        Alpha: 0.25,
        Beta: 0.50,
        Gamma: 0.20,
        MinimumUtility: 0.15,
        MaxElapsedHours: 24);
}

/// <summary>
/// A proposal plus the model-supplied semantic score per drive. Scores are
/// bounded [0,1]; a hard denial is filtered before ranking.
/// </summary>
public sealed record MotivationAssessment(
    CognitiveProposal Proposal,
    IReadOnlyDictionary<MotivationDrive, double> SemanticScores,
    bool HardDenied = false,
    bool ContinuesResearch = false,
    double Redundancy = 0);

/// <summary>
/// The selector either chooses one assessed proposal or rests. Rest is always
/// eligible when no legal candidate clears the utility threshold.
/// </summary>
public enum MotivationDecisionKind
{
    Action = 0,
    Rest = 1,
}

/// <summary>
/// Deterministic selection result. A Rest decision has no selected proposal and
/// never implies external activity.
/// </summary>
public sealed record MotivationDecision(
    MotivationDecisionKind Kind,
    MotivationAssessment? Selected,
    double Utility,
    IReadOnlyList<MotivationAssessment> Rejected,
    string Reason)
{
    public static MotivationDecision Rest(
        IReadOnlyList<MotivationAssessment>? rejected,
        string reason) =>
        new(
            MotivationDecisionKind.Rest,
            null,
            Utility: 0,
            rejected ?? Array.Empty<MotivationAssessment>(),
            reason);
}
