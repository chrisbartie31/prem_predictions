using PremLeague.Api.Data;

namespace PremLeague.Api.Predictions;

public static class Scoring
{
    public const int ExactScore = 3;
    public const int CorrectResult = 1;

    /// <summary>
    /// Points for a prediction, or null while the match has no final result. Points are worked out
    /// whenever they're asked for, so a corrected result fixes the leaderboard by itself.
    /// </summary>
    public static int? Points(Prediction prediction, Match match)
    {
        if (match is not { Status: "FINISHED" or "AWARDED", HomeScore: { } home, AwayScore: { } away })
            return null;

        if (prediction.HomeGoals == home && prediction.AwayGoals == away)
            return ExactScore;

        var predicted = Math.Sign(prediction.HomeGoals - prediction.AwayGoals);
        return predicted == Math.Sign(home - away) ? CorrectResult : 0;
    }
}
