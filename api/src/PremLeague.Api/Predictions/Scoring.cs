using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Predictions;

/// <summary>One player's scored predictions added up.</summary>
public record ScoreTotals(int Points, int Exact, int Played);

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

    /// <summary>
    /// <see cref="Points"/> added up for each player, counted by the database. A season of predictions is
    /// thousands of rows, too many to read every time somebody opens the leaderboard.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, ScoreTotals>> TotalsAsync(LeagueDbContext db,
        int? gameweek, int? leagueId, CancellationToken ct)
    {
        var rows = await db.Predictions.AsNoTracking()
            .Where(p => (p.Match!.Status == "FINISHED" || p.Match.Status == "AWARDED")
                && p.Match.HomeScore != null && p.Match.AwayScore != null)
            .Where(p => gameweek == null || p.Match!.Gameweek == gameweek)
            .Where(p => leagueId == null || db.LeagueMembers.Any(m => m.LeagueId == leagueId && m.UserId == p.UserId))
            .GroupBy(p => p.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                Played = g.Count(),
                Exact = g.Count(p => p.HomeGoals == p.Match!.HomeScore && p.AwayGoals == p.Match.AwayScore),
                // The same winner, or a draw both times. Exact scores are among these.
                Results = g.Count(p => (p.HomeGoals > p.AwayGoals && p.Match!.HomeScore > p.Match.AwayScore)
                    || (p.HomeGoals < p.AwayGoals && p.Match!.HomeScore < p.Match.AwayScore)
                    || (p.HomeGoals == p.AwayGoals && p.Match!.HomeScore == p.Match.AwayScore)),
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.UserId, r => new ScoreTotals(
            r.Exact * ExactScore + (r.Results - r.Exact) * CorrectResult, r.Exact, r.Played));
    }
}
