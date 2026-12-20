using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

public class FixtureImporter(IFixtureSource source, LeagueDbContext db, ILogger<FixtureImporter>? logger = null)
{
    /// <summary>Adds new fixtures and updates existing ones. Safe to run repeatedly.</summary>
    public async Task<int> ImportAsync(CancellationToken ct)
    {
        var incoming = await source.GetSeasonAsync(ct);
        var existing = await db.Matches.ToDictionaryAsync(m => m.Id, ct);
        var outdated = new List<int>();

        foreach (var match in incoming)
        {
            if (!existing.TryGetValue(match.Id, out var current))
                db.Matches.Add(match);
            else if (IsOutdated(match, current))
                outdated.Add(match.Id);
            else
                db.Entry(current).CurrentValues.SetValues(match);
        }

        await db.SaveChangesAsync(ct);
        if (outdated.Count > 0)
            logger?.LogWarning("Kept the stored result for {Count} finished matches the source sent without it: {Ids}",
                outdated.Count, string.Join(", ", outdated));
        return incoming.Count;
    }

    /// <summary>
    /// The source sometimes answers with an older copy of the season, which must not wipe a result (and the
    /// points that hang on it). A changed score, a postponement, a cancellation or an awarded result is a
    /// correction, and so is a kickoff moved to a later day: the match is to be played again.
    /// </summary>
    private static bool IsOutdated(Match incoming, Match stored)
    {
        if (!IsOver(stored.Status) || incoming.Status is "POSTPONED" or "CANCELLED")
            return false;

        if (!IsOver(incoming.Status))
            return incoming.KickoffUtc - stored.KickoffUtc < TimeSpan.FromDays(1);

        return HasScore(stored) && !HasScore(incoming);
    }

    private static bool IsOver(string status) => status is "FINISHED" or "AWARDED";

    private static bool HasScore(Match match) => match is { HomeScore: not null, AwayScore: not null };
}
