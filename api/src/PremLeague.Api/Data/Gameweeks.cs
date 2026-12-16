using Microsoft.EntityFrameworkCore;

namespace PremLeague.Api.Data;

public static class Gameweeks
{
    /// <summary>
    /// The gameweek of the next match to be played (or being played now).
    /// Falls back to the last gameweek once the season is over.
    /// </summary>
    public static async Task<int?> CurrentAsync(LeagueDbContext db, DateTime nowUtc, CancellationToken ct = default)
    {
        var cutoff = nowUtc.AddHours(-3); // keeps a match "current" while it is being played

        var next = await db.Matches
            .Where(m => m.KickoffUtc >= cutoff && m.Status != "POSTPONED" && m.Status != "CANCELLED")
            .OrderBy(m => m.KickoffUtc)
            .Select(m => (int?)m.Gameweek)
            .FirstOrDefaultAsync(ct);

        return next ?? await db.Matches.MaxAsync(m => (int?)m.Gameweek, ct);
    }
}
