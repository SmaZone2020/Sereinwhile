using Sereinwhile.Cognition;
using Sereinwhile.Motivation;

namespace SW0011.MotivationChecks;

internal static class MotivationChecks
{
    private const string Owner = "owner-motivation";
    private static readonly Guid AgentId = Guid.Parse("5a1f3c0e-0d1b-4a6e-9a51-000000000011");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T03:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void TimeEvolution()
    {
        var engine = new MotivationEngine();
        MotivationSnapshot snapshot = Snapshot(
            Drive(MotivationDrive.Curiosity, level: 0.79, baseline: 0.4, growth: 0.1, decay: 1, saturation: 0.8, satisfaction: 0.5));
        MotivationSnapshot next = engine.Advance(
            snapshot,
            Now.AddHours(1),
            new Dictionary<MotivationDrive, double> { [MotivationDrive.Curiosity] = 0.2 });
        double expected = 0.4
            + ((0.79 - 0.4) * Math.Exp(-1))
            + 0.1
            - (0.5 * 0.2);
        Check.Close(expected, Level(next, MotivationDrive.Curiosity), 1e-9, "The decay/growth/satisfaction formula holds.");
        Check.Equal(1L, next.Version, "Advance increments the snapshot version.");
        Check.Equal(Now.AddHours(1), next.UpdatedAt, "Advance records the trusted time.");
        Check.Close(0.79, Level(snapshot, MotivationDrive.Curiosity), 1e-9, "Advance is immutable.");

        MotivationSnapshot saturated = engine.Advance(
            Snapshot(Drive(MotivationDrive.Curiosity, level: 0.79, baseline: 0.5, growth: 1, decay: 0, saturation: 0.8)),
            Now.AddHours(10));
        Check.Close(0.8, Level(saturated, MotivationDrive.Curiosity), 1e-9, "Growth is bounded by saturation.");

        var shortPolicy = new MotivationParameters(0.000001, 0.25, 0.5, 0.2, 0.15, 1);
        var shortEngine = new MotivationEngine(shortPolicy);
        MotivationSnapshot oneHour = shortEngine.Advance(snapshot, Now.AddHours(1));
        MotivationSnapshot hundredHours = shortEngine.Advance(snapshot, Now.AddHours(100));
        Check.Close(
            Level(oneHour, MotivationDrive.Curiosity),
            Level(hundredHours, MotivationDrive.Curiosity),
            1e-12,
            "The offline catch-up is capped by MaxElapsedHours.");

        MotivationSnapshot satisfied = engine.Advance(
            Snapshot(Drive(MotivationDrive.Curiosity, level: 0.8, baseline: 0.5, satisfaction: 0.5)),
            Now,
            new Dictionary<MotivationDrive, double> { [MotivationDrive.Curiosity] = 1 });
        Check.Close(0.3, Level(satisfied, MotivationDrive.Curiosity), 1e-9, "Verified satisfaction lowers the drive.");
        MotivationSnapshot failed = engine.Advance(
            Snapshot(Drive(MotivationDrive.Curiosity, level: 0.8, baseline: 0.5, satisfaction: 0.5)),
            Now,
            new Dictionary<MotivationDrive, double> { [MotivationDrive.Curiosity] = 0 });
        Check.Close(0.8, Level(failed, MotivationDrive.Curiosity), 1e-9, "A failure is not satisfaction.");

        MotivationSnapshot boosted = engine.Advance(
            Snapshot(Drive(MotivationDrive.Curiosity, level: 0.7, baseline: 0.5, saturation: 0.9)),
            Now,
            eventBoosts: new Dictionary<MotivationDrive, double> { [MotivationDrive.Curiosity] = 1 });
        Check.Close(0.9, Level(boosted, MotivationDrive.Curiosity), 1e-9, "Event boosts are saturated.");
    }

    public static void Scoring()
    {
        var selector = new MotivationSelector();
        MotivationSnapshot snapshot = Snapshot(
            Drive(MotivationDrive.Curiosity, level: 0.8),
            Drive(MotivationDrive.Learning, level: 0.8));
        var first = Assessment("a", score: 1);
        var second = Assessment("b", score: 0.5);
        MotivationDecision decision = selector.Select(snapshot, [first, second]);
        Check.Equal(MotivationDecisionKind.Action, decision.Kind, "A candidate above the threshold is selected.");
        Check.Equal("a", decision.Selected?.Proposal.ProposalId, "The highest-utility proposal wins.");
        Check.Close((0.8 + 0.8 + (5 * 0.5)) / 7, decision.Utility, 1e-9, "The utility formula uses the normalized weighted score.");

        var penaltyPolicy = new MotivationParameters(0.000001, 0.25, 0.5, 0.2, 0.15, 24);
        var penaltySelector = new MotivationSelector(penaltyPolicy);
        var penalized = Assessment("a", score: 1, cost: 2, risk: 0.4, redundancy: 0.5);
        var cleaner = Assessment("b", score: 0.9);
        MotivationDecision penaltyDecision = penaltySelector.Select(snapshot, [penalized, cleaner]);
        Check.Equal("b", penaltyDecision.Selected?.Proposal.ProposalId, "Cost, risk and redundancy reduce utility.");

        var tieCost = selector.Select(
            snapshot,
            [Assessment("a", score: 1, cost: 0.2), Assessment("b", score: 1, cost: 0)]);
        Check.Equal("b", tieCost.Selected?.Proposal.ProposalId, "A tie prefers lower cost.");

        var tieContinuation = selector.Select(
            snapshot,
            [
                Assessment("a", score: 1, continuesResearch: true),
                Assessment("b", score: 1, continuesResearch: false),
            ]);
        Check.Equal("a", tieContinuation.Selected?.Proposal.ProposalId, "A cost tie prefers continuing research.");

        var tieId = selector.Select(
            snapshot,
            [Assessment("b", score: 1), Assessment("a", score: 1)]);
        Check.Equal("a", tieId.Selected?.Proposal.ProposalId, "A final tie is deterministic by proposal id.");

        MotivationDecision missingScore = selector.Select(
            snapshot,
            [Assessment("empty", score: null)]);
        Check.Equal(MotivationDecisionKind.Rest, missingScore.Kind, "A missing semantic score counts as zero.");
    }

    public static void Rest()
    {
        var selector = new MotivationSelector();
        MotivationSnapshot snapshot = Snapshot();
        MotivationDecision empty = selector.Select(snapshot, Array.Empty<MotivationAssessment>());
        Check.Equal(MotivationDecisionKind.Rest, empty.Kind, "No candidates rests.");
        Check.True(empty.Selected is null, "Rest has no selected proposal.");

        MotivationDecision zero = selector.Select(snapshot, [Assessment("zero", score: 0)]);
        Check.Equal(MotivationDecisionKind.Rest, zero.Kind, "A zero utility rests.");
        Check.True(
            zero.Rejected.Any(assessment => assessment.Proposal.ProposalId == "zero"),
            "The rejected below-threshold candidate is reported.");

        MotivationDecision denied = selector.Select(
            snapshot,
            [Assessment("denied", score: 1, hardDenied: true)]);
        Check.Equal(MotivationDecisionKind.Rest, denied.Kind, "A hard-denied candidate is filtered.");
        Check.True(
            denied.Rejected.Any(assessment => assessment.Proposal.ProposalId == "denied"),
            "The hard-denied candidate is reported.");

        MotivationDecision explicitRest = selector.Select(
            snapshot,
            [
                new MotivationAssessment(
                    Proposal("rest", CognitiveAction.Rest),
                    AllScores(1)),
            ]);
        Check.Equal(MotivationDecisionKind.Rest, explicitRest.Kind, "An explicit Rest remains a Rest decision.");

        var thresholdSelector = new MotivationSelector(new MotivationParameters(0.000001, 0.25, 0.5, 0.2, 0.15, 24));
        MotivationSnapshot full = AllDrivesAt(1);
        MotivationDecision threshold = thresholdSelector.Select(
            full,
            [Assessment("threshold", score: 0.15)]);
        Check.Equal(MotivationDecisionKind.Action, threshold.Kind, "The threshold is inclusive.");
    }

    public static void Validation()
    {
        Check.Throws<ArgumentException>(
            () => new MotivationEngine(new MotivationParameters(0, 0.25, 0.5, 0.2, 0.15, 24)),
            "An epsilon must be positive.");
        Check.Throws<ArgumentException>(
            () => new MotivationEngine(new MotivationParameters(0.000001, 0.25, 0.5, 0.2, 1.1, 24)),
            "The minimum utility is bounded.");
        Check.Throws<ArgumentException>(
            () => new MotivationEngine(new MotivationParameters(0.000001, 0.25, 0.5, 0.2, 0.15, 25)),
            "The offline catch-up is bounded.");

        var engine = new MotivationEngine();
        Check.Throws<ArgumentException>(
            () => engine.Advance(Snapshot(), Now.AddHours(-1)),
            "Time cannot move backwards.");
        Check.Throws<ArgumentException>(
            () => engine.Advance(
                Snapshot(),
                Now,
                eventBoosts: new Dictionary<MotivationDrive, double> { [MotivationDrive.Curiosity] = 1.1 }),
            "An event boost must be bounded.");
        Check.Throws<ArgumentException>(
            () => engine.Advance(
                Snapshot(Drive(MotivationDrive.Curiosity, level: 1, saturation: 0.5)),
                Now),
            "A level above saturation is invalid.");
        Check.Throws<ArgumentException>(
            () => engine.Advance(
                new MotivationSnapshot(
                    Owner,
                    AgentId,
                    0,
                    Now,
                    [BaseDrives()[0], BaseDrives()[0]]),
                Now),
            "Duplicate drives are invalid.");
        Check.Throws<ArgumentException>(
            () => engine.Advance(
                new MotivationSnapshot(
                    Owner,
                    AgentId,
                    0,
                    Now,
                    [BaseDrives()[0]]),
                Now),
            "An incomplete drive set is invalid.");

        var selector = new MotivationSelector();
        MotivationDecision invalidScore = selector.Select(
            Snapshot(),
            [Assessment("invalid", score: 2)]);
        Check.Equal(MotivationDecisionKind.Rest, invalidScore.Kind, "An out-of-range score is rejected.");
        Check.True(
            invalidScore.Rejected.Any(assessment => assessment.Proposal.ProposalId == "invalid"),
            "The invalid score is reported.");

        MotivationDecision invalidRedundancy = selector.Select(
            Snapshot(),
            [Assessment("redundancy", score: 1, redundancy: -1)]);
        Check.Equal(MotivationDecisionKind.Rest, invalidRedundancy.Kind, "Negative redundancy is rejected.");
        Check.True(
            invalidRedundancy.Rejected.Any(assessment => assessment.Proposal.ProposalId == "redundancy"),
            "The invalid redundancy is reported.");
    }

    public static void Determinism()
    {
        var engine = new MotivationEngine();
        var selector = new MotivationSelector();
        MotivationSnapshot snapshot = Snapshot(Drive(MotivationDrive.Curiosity, level: 0.7));
        MotivationSnapshot first = engine.Advance(snapshot, Now.AddMinutes(30));
        MotivationSnapshot second = engine.Advance(snapshot, Now.AddMinutes(30));
        Check.Equal(first.Version, second.Version, "Repeated evolution has the same version.");
        Check.Close(
            Level(first, MotivationDrive.Curiosity),
            Level(second, MotivationDrive.Curiosity),
            0,
            "Repeated evolution is deterministic.");
        var assessments = new[] { Assessment("a", score: 0.8), Assessment("b", score: 0.8) };
        MotivationDecision firstDecision = selector.Select(first, assessments);
        MotivationDecision secondDecision = selector.Select(first, assessments);
        Check.Equal(
            firstDecision.Selected?.Proposal.ProposalId,
            secondDecision.Selected?.Proposal.ProposalId,
            "Repeated selection chooses the same proposal.");
        Check.Close(firstDecision.Utility, secondDecision.Utility, 0, "Repeated selection has the same utility.");
    }

    private static MotivationSnapshot AllDrivesAt(double level) =>
        Snapshot(
            Enum.GetValues<MotivationDrive>()
                .Select(drive => Drive(drive, level))
                .ToArray());

    private static MotivationSnapshot Snapshot(params MotivationDriveState[] overrides)
    {
        List<MotivationDriveState> drives = BaseDrives();
        foreach (MotivationDriveState drive in overrides)
        {
            int index = drives.FindIndex(item => item.Drive == drive.Drive);
            Check.True(index >= 0, "The override drive is known.");
            drives[index] = drive;
        }

        return new MotivationSnapshot(Owner, AgentId, 0, Now, drives);
    }

    private static List<MotivationDriveState> BaseDrives() =>
        Enum.GetValues<MotivationDrive>()
            .Select(drive => new MotivationDriveState(
                Drive: drive,
                Weight: 1,
                Baseline: 0.5,
                Level: 0.5,
                GrowthPerHour: 0,
                DecayPerHour: 0,
                Saturation: 1,
                SatisfactionFactor: 0.5))
            .ToList();

    private static MotivationDriveState Drive(
        MotivationDrive drive,
        double level,
        double baseline = 0.5,
        double weight = 1,
        double growth = 0,
        double decay = 0,
        double saturation = 1,
        double satisfaction = 0.5) =>
        new(drive, weight, baseline, level, growth, decay, saturation, satisfaction);

    private static MotivationAssessment Assessment(
        string id,
        double? score,
        double cost = 0,
        double risk = 0,
        bool hardDenied = false,
        bool continuesResearch = false,
        double redundancy = 0) =>
        new(
            Proposal(id, CognitiveAction.Continue, cost, risk),
            score is null ? new Dictionary<MotivationDrive, double>() : AllScores(score.Value),
            hardDenied,
            continuesResearch,
            redundancy);

    private static CognitiveProposal Proposal(
        string id,
        CognitiveAction action,
        double cost = 0,
        double risk = 0) =>
        new(
            id,
            CognitiveWorkerRole.Consciousness,
            action,
            "scope",
            "Expected outcome.",
            ["evidence"],
            (decimal)cost,
            (decimal)risk,
            ExpectedVersion: 0);

    private static Dictionary<MotivationDrive, double> AllScores(double value) =>
        Enum.GetValues<MotivationDrive>().ToDictionary(drive => drive, _ => value);

    private static double Level(MotivationSnapshot snapshot, MotivationDrive drive) =>
        snapshot.Drives.Single(item => item.Drive == drive).Level;
}
