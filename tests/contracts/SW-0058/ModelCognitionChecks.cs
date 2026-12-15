using Sereinwhile.Cognition;
using Sereinwhile.Host;
using Sereinwhile.Motivation;

namespace Sereinwhile.Contracts.SW0058;

internal static class ModelCognitionChecks
{
    private const string Scores =
        "\"semanticScores\":{\"curiosity\":0.1,\"learning\":0.9,\"relevance\":0.8,"
        + "\"goalProgress\":0.2,\"novelty\":0.5,\"uncertainty\":0.1,\"maintenance\":0.1}";

    public static Task RunAsync()
    {
        ModelCognitionParseOutcome valid = ModelCognitionParser.Parse(
            "{\"proposals\":[{\"action\":\"Learn\",\"scope\":\"memory\","
            + "\"expectedOutcome\":\"Consolidate verified learning.\",\"evidenceRefs\":[\"reflection-1\"],"
            + "\"estimatedCost\":0.5,\"residualRisk\":0.1," + Scores + "}]}");
        Check.True(valid.Succeeded, "valid strict proposal JSON parses");
        Check.Equal(1, valid.Proposals.Count, "valid output yields one proposal");
        Check.Equal(CognitiveAction.Learn, valid.Proposals[0].Action, "action parsed");
        Check.Equal(0.9, valid.Proposals[0].SemanticScores[MotivationDrive.Learning], "drive score parsed");

        Check.Equal(
            ModelCognitionParseError.InvalidJson,
            ModelCognitionParser.Parse("not json PRIVATE_SENTINEL").Error,
            "non-JSON output fails closed");
        Check.False(
            ModelCognitionParser.Parse("not json PRIVATE_SENTINEL").Succeeded,
            "malformed output does not succeed");
        Check.Equal(
            ModelCognitionParseError.InvalidSchema,
            ModelCognitionParser.Parse(
                "{\"proposals\":[{\"action\":\"Learn\",\"scope\":\"memory\","
                + "\"expectedOutcome\":\"outcome\",\"evidenceRefs\":[\"r\"],"
                + "\"estimatedCost\":0.5,\"residualRisk\":0.1," + Scores
                + ",\"reasoning\":\"PRIVATE_SENTINEL\"}]}").Error,
            "unknown extra fields fail closed");
        Check.Equal(
            ModelCognitionParseError.InvalidSchema,
            ModelCognitionParser.Parse(
                "{\"proposals\":[{\"action\":\"ExecuteAuthorized\",\"scope\":\"memory\","
                + "\"expectedOutcome\":\"outcome\",\"evidenceRefs\":[\"r\"],"
                + "\"estimatedCost\":0.5,\"residualRisk\":0.1," + Scores + "}]}").Error,
            "external actions are never accepted from the model");
        Check.Equal(
            ModelCognitionParseError.InvalidSchema,
            ModelCognitionParser.Parse(
                "{\"proposals\":[{\"action\":\"Learn\",\"scope\":\"memory\","
                + "\"expectedOutcome\":\"outcome\",\"evidenceRefs\":[\"r\"],"
                + "\"estimatedCost\":0.5,\"residualRisk\":0.1,"
                + "\"semanticScores\":{\"curiosity\":0.1}}]}").Error,
            "incomplete semantic scores fail closed");
        Check.Equal(
            ModelCognitionParseError.TooLarge,
            ModelCognitionParser.Parse(new string(' ', ModelCognitionParser.MaximumOutputCharacters + 1)).Error,
            "oversized output fails closed");
        ModelCognitionParseOutcome rest = ModelCognitionParser.Parse(
            "{\"proposals\":[{\"action\":\"Rest\",\"scope\":\"rest\",\"expectedOutcome\":\"No action.\","
            + "\"evidenceRefs\":[],\"estimatedCost\":0,\"residualRisk\":0," + Scores + "}]}");
        Check.True(rest.Succeeded && rest.Proposals[0].Action == CognitiveAction.Rest,
            "Rest proposal parses with empty evidence");
        return Task.CompletedTask;
    }
}
