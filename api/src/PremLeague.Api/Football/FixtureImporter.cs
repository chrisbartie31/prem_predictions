using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

public class FixtureImporter(IFixtureSource source, LeagueDbContext db)
{
    /// <summary>Adds new fixtures and updates existing ones. Safe to run repeatedly.</summary>
    public async Task<int> ImportAsync(CancellationToken ct)
    {
        var incoming = await source.GetSeasonAsync(ct);
        var existing = await db.Matches.ToDictionaryAsync(m => m.Id, ct);

        foreach (var match in incoming)
        {
            if (existing.TryGetValue(match.Id, out var current))
                db.Entry(current).CurrentValues.SetValues(match);
            else
                db.Matches.Add(match);
        }

        await db.SaveChangesAsync(ct);
        return incoming.Count;
    }
}
