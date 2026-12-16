using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Predictions;

public enum SaveResult { Saved, MatchNotFound, Locked, InvalidScore }

public class PredictionService(LeagueDbContext db, TimeProvider clock)
{
    public const int MaxGoals = 20;

    /// <summary>
    /// Creates or changes a player's prediction. The lock is decided here, from the server's clock,
    /// so nothing the browser sends can get a late prediction in.
    /// </summary>
    public async Task<SaveResult> SaveAsync(string userId, int matchId, int homeGoals, int awayGoals,
        CancellationToken ct = default)
    {
        if (homeGoals is < 0 or > MaxGoals || awayGoals is < 0 or > MaxGoals)
            return SaveResult.InvalidScore;

        var match = await db.Matches.FindAsync([matchId], ct);
        if (match is null)
            return SaveResult.MatchNotFound;

        var now = clock.GetUtcNow().UtcDateTime;
        if (!IsOpen(match, now))
            return SaveResult.Locked;

        var prediction = await db.Predictions.FindAsync([userId, matchId], ct);
        if (prediction is null)
            db.Predictions.Add(prediction = new Prediction { UserId = userId, MatchId = matchId });

        prediction.HomeGoals = homeGoals;
        prediction.AwayGoals = awayGoals;
        prediction.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return SaveResult.Saved;
    }

    /// <summary>Open only before kickoff. The status check covers matches that start early.</summary>
    public static bool IsOpen(Match match, DateTime nowUtc) =>
        match.Status is "SCHEDULED" or "TIMED" && nowUtc < match.KickoffUtc;
}
