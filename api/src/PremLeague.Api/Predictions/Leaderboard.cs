using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Predictions;

/// <summary>A row of the table. Holds no email or user id, because every player can see it.</summary>
public record Standing(int Position, string Name, int Points, int Exact, int Played, bool IsYou);

public static class Leaderboard
{
    /// <summary>Everyone or one league; the whole season or one gameweek. Players level on points and exact scores share a position.</summary>
    public static async Task<IReadOnlyList<Standing>> BuildAsync(LeagueDbContext db, string viewerId,
        int? gameweek = null, int? leagueId = null, CancellationToken ct = default)
    {
        var players = await db.Users
            .Where(u => u.DisplayName != null)
            .Where(u => leagueId == null || db.LeagueMembers.Any(m => m.LeagueId == leagueId && m.UserId == u.Id))
            .Select(u => new { u.Id, Name = u.DisplayName! })
            .ToListAsync(ct);

        var predictions = await db.Predictions.AsNoTracking()
            .Include(p => p.Match)
            .Where(p => gameweek == null || p.Match!.Gameweek == gameweek)
            .ToListAsync(ct);

        var scored = predictions
            .Select(p => (p.UserId, Points: Scoring.Points(p, p.Match!)))
            .Where(p => p.Points is not null)
            .ToLookup(p => p.UserId, p => p.Points!.Value);

        var rows = players
            .Select(u => (u.Id, u.Name,
                Points: scored[u.Id].Sum(),
                Exact: scored[u.Id].Count(points => points == Scoring.ExactScore),
                Played: scored[u.Id].Count()))
            .OrderByDescending(r => r.Points).ThenByDescending(r => r.Exact)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return rows
            .Select(r => new Standing(
                1 + rows.Count(o => o.Points > r.Points || (o.Points == r.Points && o.Exact > r.Exact)),
                r.Name, r.Points, r.Exact, r.Played, r.Id == viewerId))
            .ToList();
    }
}
