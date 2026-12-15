using Sereinwhile.Cognition;

namespace Sereinwhile.Motivation;

/// <summary>
/// Deterministic time evolution for bounded motivation drives. It never calls a
/// model or writes external state; a caller supplies verified satisfaction and
/// bounded event boosts explicitly.
/// </summary>
public sealed class MotivationEngine
{
    private readonly MotivationParameters _parameters;

    public MotivationEngine(MotivationParameters? parameters = null)
    {
        _parameters = parameters ?? MotivationParameters.Default;
        MotivationRules.ValidateParameters(_parameters);
    }

    public MotivationParameters Parameters => _parameters;

    public void ValidateSnapshot(MotivationSnapshot snapshot) =>
        MotivationRules.ValidateSnapshot(snapshot);

    public MotivationSnapshot CreateInitialSnapshot(
        string ownerUserId,
        Guid agentId,
        DateTimeOffset now,
        IReadOnlyList<MotivationDriveState> drives)
    {
        var snapshot = new MotivationSnapshot(ownerUserId, agentId, 0, now, drives);
        MotivationRules.ValidateSnapshot(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Applies the bounded decay/growth formula for the elapsed time. Elapsed time
    /// is capped so an offline host does not create a catch-up storm. Verified
    /// satisfaction is the only value that lowers a drive; failures are not
    /// satisfaction and must be recorded by the caller as such.
    /// </summary>
    public MotivationSnapshot Advance(
        MotivationSnapshot snapshot,
        DateTimeOffset now,
        IReadOnlyDictionary<MotivationDrive, double>? verifiedSatisfaction = null,
        IReadOnlyDictionary<MotivationDrive, double>? eventBoosts = null)
    {
        MotivationRules.ValidateSnapshot(snapshot);
        if (now < snapshot.UpdatedAt)
        {
            throw new ArgumentException("Motivation time cannot move backwards.", nameof(now));
        }

        MotivationRules.ValidateUpdateMap(verifiedSatisfaction, nameof(verifiedSatisfaction));
        MotivationRules.ValidateUpdateMap(eventBoosts, nameof(eventBoosts));
        double hours = Math.Min(
            (now - snapshot.UpdatedAt).TotalHours,
            _parameters.MaxElapsedHours);
        var drives = new List<MotivationDriveState>(snapshot.Drives.Count);
        foreach (MotivationDriveState drive in snapshot.Drives)
        {
            double boost = eventBoosts?.GetValueOrDefault(drive.Drive) ?? 0;
            double satisfaction = verifiedSatisfaction?.GetValueOrDefault(drive.Drive) ?? 0;
            double beforeSatisfaction = MotivationRules.Clamp(
                drive.Baseline
                    + ((drive.Level - drive.Baseline) * Math.Exp(-drive.DecayPerHour * hours))
                    + (drive.GrowthPerHour * hours)
                    + boost,
                0,
                drive.Saturation);
            double next = MotivationRules.Clamp(
                beforeSatisfaction - (drive.SatisfactionFactor * satisfaction),
                0,
                drive.Saturation);
            drives.Add(drive with { Level = next });
        }

        long nextVersion;
        try
        {
            nextVersion = checked(snapshot.Version + 1);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("The motivation version is exhausted.");
        }

        return snapshot with
        {
            Version = nextVersion,
            UpdatedAt = now,
            Drives = drives,
        };
    }
}

/// <summary>
/// Deterministic utility selector. Hard-denied and malformed assessments are
/// rejected; missing semantic scores count as zero; Rest is always eligible.
/// </summary>
public sealed class MotivationSelector
{
    private readonly MotivationParameters _parameters;

    public MotivationSelector(MotivationParameters? parameters = null)
    {
        _parameters = parameters ?? MotivationParameters.Default;
        MotivationRules.ValidateParameters(_parameters);
    }

    public MotivationDecision Select(
        MotivationSnapshot snapshot,
        IReadOnlyList<MotivationAssessment>? assessments)
    {
        MotivationRules.ValidateSnapshot(snapshot);
        if (assessments is null || assessments.Count == 0)
        {
            return MotivationDecision.Rest(
                Array.Empty<MotivationAssessment>(),
                "No candidates are available.");
        }

        var rejected = new List<MotivationAssessment>();
        var candidates = new List<Candidate>(assessments.Count);
        foreach (MotivationAssessment assessment in assessments)
        {
            if (assessment is null)
            {
                continue;
            }

            try
            {
                MotivationRules.ValidateAssessment(assessment);
            }
            catch (ArgumentException)
            {
                rejected.Add(assessment);
                continue;
            }

            if (assessment.HardDenied)
            {
                rejected.Add(assessment);
                continue;
            }

            if (assessment.Proposal.Action == CognitiveAction.Rest)
            {
                // Rest is represented by the decision, not by a committed
                // proposal; it remains eligible without competing on utility.
                rejected.Add(assessment);
                continue;
            }

            candidates.Add(new Candidate(assessment, Utility(snapshot, assessment)));
        }

        if (candidates.Count == 0)
        {
            return MotivationDecision.Rest(
                rejected,
                "No legal candidate survived the hard filters.");
        }

        Candidate best = candidates
            .OrderByDescending(static candidate => candidate.Utility)
            .ThenBy(static candidate => candidate.Assessment.Proposal.EstimatedCost)
            .ThenByDescending(static candidate => candidate.Assessment.ContinuesResearch)
            .ThenBy(
                static candidate => candidate.Assessment.Proposal.ProposalId,
                StringComparer.Ordinal)
            .First();
        if (best.Utility < _parameters.MinimumUtility)
        {
            rejected.AddRange(candidates.Select(static candidate => candidate.Assessment));
            return MotivationDecision.Rest(
                rejected,
                "No candidate clears the utility threshold.");
        }

        rejected.AddRange(
            candidates
                .Where(candidate => candidate.Assessment.Proposal.ProposalId
                    != best.Assessment.Proposal.ProposalId)
                .Select(static candidate => candidate.Assessment));
        return new MotivationDecision(
            MotivationDecisionKind.Action,
            best.Assessment,
            best.Utility,
            rejected,
            "The highest deterministic utility clears the threshold.");
    }

    private double Utility(MotivationSnapshot snapshot, MotivationAssessment assessment)
    {
        double weighted = 0;
        double weightSum = 0;
        foreach (MotivationDriveState drive in snapshot.Drives)
        {
            double score = assessment.SemanticScores.GetValueOrDefault(drive.Drive);
            weighted += drive.Weight * drive.Level * score;
            weightSum += drive.Weight;
        }

        double benefit = weighted / Math.Max(_parameters.Epsilon, weightSum);
        return benefit
            - (_parameters.Alpha * (double)assessment.Proposal.EstimatedCost)
            - (_parameters.Beta * (double)assessment.Proposal.ResidualRisk)
            - (_parameters.Gamma * assessment.Redundancy);
    }

    private sealed record Candidate(MotivationAssessment Assessment, double Utility);
}
