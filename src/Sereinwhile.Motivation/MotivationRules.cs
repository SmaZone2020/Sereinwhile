using Sereinwhile.Cognition;

namespace Sereinwhile.Motivation;

internal static class MotivationRules
{
    public static void ValidateParameters(MotivationParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!IsFinite(parameters.Epsilon) || parameters.Epsilon <= 0
            || !IsFinite(parameters.Alpha) || parameters.Alpha < 0
            || !IsFinite(parameters.Beta) || parameters.Beta < 0
            || !IsFinite(parameters.Gamma) || parameters.Gamma < 0
            || !IsFinite(parameters.MinimumUtility)
            || parameters.MinimumUtility < 0
            || parameters.MinimumUtility > 1
            || !IsFinite(parameters.MaxElapsedHours)
            || parameters.MaxElapsedHours <= 0
            || parameters.MaxElapsedHours > 24)
        {
            throw new ArgumentException("Motivation parameters are invalid.", nameof(parameters));
        }
    }

    public static void ValidateSnapshot(MotivationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!IsIdentifier(snapshot.OwnerUserId)
            || snapshot.AgentId == Guid.Empty
            || snapshot.Version < 0
            || snapshot.UpdatedAt == default
            || snapshot.Drives is null
            || snapshot.Drives.Count == 0)
        {
            throw new ArgumentException("The motivation snapshot is invalid.", nameof(snapshot));
        }

        var seen = new HashSet<MotivationDrive>();
        double weightSum = 0;
        foreach (MotivationDriveState drive in snapshot.Drives)
        {
            if (drive is null
                || !Enum.IsDefined(drive.Drive)
                || !seen.Add(drive.Drive)
                || !IsFinite(drive.Weight)
                || drive.Weight < 0
                || drive.Weight > 1
                || !IsFinite(drive.Baseline)
                || drive.Baseline < 0
                || drive.Baseline > 1
                || !IsFinite(drive.Level)
                || drive.Level < 0
                || drive.Level > 1
                || !IsFinite(drive.GrowthPerHour)
                || drive.GrowthPerHour < 0
                || !IsFinite(drive.DecayPerHour)
                || drive.DecayPerHour < 0
                || !IsFinite(drive.Saturation)
                || drive.Saturation < 0
                || drive.Saturation > 1
                || drive.Saturation < drive.Baseline
                || drive.Level > drive.Saturation
                || !IsFinite(drive.SatisfactionFactor)
                || drive.SatisfactionFactor < 0
                || drive.SatisfactionFactor > 1)
            {
                throw new ArgumentException("A motivation drive state is invalid.", nameof(snapshot));
            }

            weightSum += drive.Weight;
        }

        if (seen.Count != Enum.GetValues<MotivationDrive>().Length || weightSum <= 0)
        {
            throw new ArgumentException(
                "The snapshot must contain all seven drives with nonzero total weight.",
                nameof(snapshot));
        }
    }

    public static void ValidateUpdateMap(
        IReadOnlyDictionary<MotivationDrive, double>? values,
        string parameterName)
    {
        if (values is null)
        {
            return;
        }

        foreach ((MotivationDrive drive, double value) in values)
        {
            if (!Enum.IsDefined(drive)
                || !IsFinite(value)
                || value < 0
                || value > 1)
            {
                throw new ArgumentException(
                    "A motivation update must be a bounded known drive value.",
                    parameterName);
            }
        }
    }

    public static void ValidateAssessment(MotivationAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        if (assessment.Proposal is null
            || assessment.SemanticScores is null
            || assessment.SemanticScores.Count > 16
            || !IsFinite(assessment.Redundancy)
            || assessment.Redundancy < 0
            || assessment.Redundancy > 1)
        {
            throw new ArgumentException("A motivation assessment is invalid.", nameof(assessment));
        }

        if (assessment.Proposal.EstimatedCost < 0
            || assessment.Proposal.ResidualRisk < 0
            || assessment.Proposal.ResidualRisk > 1)
        {
            throw new ArgumentException("The proposal cost or risk is invalid.", nameof(assessment));
        }

        foreach ((MotivationDrive drive, double score) in assessment.SemanticScores)
        {
            if (!Enum.IsDefined(drive) || !IsFinite(score) || score < 0 || score > 1)
            {
                throw new ArgumentException(
                    "A semantic score must be a bounded known drive value.",
                    nameof(assessment));
            }
        }
    }

    public static double Clamp(double value, double minimum, double maximum) =>
        Math.Min(Math.Max(value, minimum), maximum);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
}
