using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Accounts;

public static class LeagueDeletion
{
    /// <summary>Removes a league with its picks and memberships. Call inside the caller's transaction.</summary>
    public static async Task DeleteAsync(LeagueDbContext db, int leagueId, CancellationToken ct)
    {
        await db.LastOneStandingPicks.Where(p => p.LeagueId == leagueId).ExecuteDeleteAsync(ct);
        await db.LeagueMembers.Where(m => m.LeagueId == leagueId).ExecuteDeleteAsync(ct);
        await db.Leagues.Where(l => l.Id == leagueId).ExecuteDeleteAsync(ct);
    }

    /// <summary>Memberships from before joins were timed come first, then the earliest; ties go by id so it's stable.</summary>
    public static string LongestStanding(IEnumerable<LeagueMember> members) => members
        .OrderBy(m => m.JoinedUtc ?? DateTime.MinValue).ThenBy(m => m.UserId, StringComparer.Ordinal)
        .First().UserId;
}
