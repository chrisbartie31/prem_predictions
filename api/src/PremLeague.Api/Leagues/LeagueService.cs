using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Leagues;

public record LeagueSummary(int Id, string Name, string JoinCode, int Members);

public class LeagueService(LeagueDbContext db)
{
    public const int MaxPerPlayer = 20;

    // No 0/O or 1/I/L, so a code survives being read out or retyped
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public Task<List<LeagueSummary>> ForPlayerAsync(string userId, CancellationToken ct = default) =>
        db.Leagues
            .Where(l => l.Members.Any(m => m.UserId == userId))
            .OrderBy(l => l.Name)
            .Select(l => new LeagueSummary(l.Id, l.Name, l.JoinCode, l.Members.Count))
            .ToListAsync(ct);

    public Task<bool> IsMemberAsync(int leagueId, string userId, CancellationToken ct = default) =>
        db.LeagueMembers.AnyAsync(m => m.LeagueId == leagueId && m.UserId == userId, ct);

    /// <summary>Returns null when the player is already in as many leagues as allowed.</summary>
    public async Task<LeagueSummary?> CreateAsync(string userId, string name, CancellationToken ct = default)
    {
        if (await IsFullAsync(userId, ct))
            return null;

        // 31^8 codes, so a clash is practically impossible; the unique index catches one anyway
        var league = new League { Name = name, JoinCode = RandomNumberGenerator.GetString(CodeAlphabet, 8) };
        league.Members.Add(new LeagueMember { UserId = userId });
        db.Leagues.Add(league);
        await db.SaveChangesAsync(ct);

        return new LeagueSummary(league.Id, league.Name, league.JoinCode, 1);
    }

    public enum JoinResult { Joined, NotFound, TooMany }

    /// <summary>Joining a league you're already in succeeds without changing anything.</summary>
    public async Task<(JoinResult Result, int LeagueId)> JoinAsync(string userId, string code,
        CancellationToken ct = default)
    {
        var wanted = code.Trim().ToUpperInvariant();
        var league = await db.Leagues.SingleOrDefaultAsync(l => l.JoinCode == wanted, ct);
        if (league is null)
            return (JoinResult.NotFound, 0);

        if (!await IsMemberAsync(league.Id, userId, ct))
        {
            if (await IsFullAsync(userId, ct))
                return (JoinResult.TooMany, 0);

            db.LeagueMembers.Add(new LeagueMember { LeagueId = league.Id, UserId = userId });
            await db.SaveChangesAsync(ct);
        }

        return (JoinResult.Joined, league.Id);
    }

    /// <summary>Removes the player, and the league too once nobody is left in it.</summary>
    public async Task<bool> LeaveAsync(int leagueId, string userId, CancellationToken ct = default)
    {
        var member = await db.LeagueMembers.FindAsync([leagueId, userId], ct);
        if (member is null)
            return false;

        db.LeagueMembers.Remove(member);
        await db.SaveChangesAsync(ct);

        if (!await db.LeagueMembers.AnyAsync(m => m.LeagueId == leagueId, ct))
            await db.Leagues.Where(l => l.Id == leagueId).ExecuteDeleteAsync(ct);

        return true;
    }

    private async Task<bool> IsFullAsync(string userId, CancellationToken ct) =>
        await db.LeagueMembers.CountAsync(m => m.UserId == userId, ct) >= MaxPerPlayer;
}
