using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Accounts;
using PremLeague.Api.Data;
using PremLeague.Api.Games;

namespace PremLeague.Api.Leagues;

public record LeagueSummary(int Id, string Name, string JoinCode, int Members);

public class LeagueService(LeagueDbContext db, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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
        var league = new League { Name = name, JoinCode = RandomNumberGenerator.GetString(CodeAlphabet, 8), OwnerId = userId };
        league.Members.Add(new LeagueMember { UserId = userId, JoinedUtc = Now });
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

            db.LeagueMembers.Add(new LeagueMember { LeagueId = league.Id, UserId = userId, JoinedUtc = Now });
            await db.SaveChangesAsync(ct);
        }

        return (JoinResult.Joined, league.Id);
    }

    public enum LeaveResult { Left, LeagueDeleted, NotMember, OwnerMustStay }

    /// <summary>
    /// Removes the player. The owner can't leave while others are still in (they delete the league instead);
    /// the last one out takes the league with them.
    /// </summary>
    /// <remarks>
    /// Picks for weeks that haven't closed are dropped, so they can't keep someone alive after they've gone. Picks for
    /// weeks that have closed stay: the rounds already played, and who is out of the current one, don't change, and
    /// someone who rejoins can't use leaving to get a fresh start. A player who stays in the current round without
    /// picking goes out at the next result, so the remaining players aren't held up.
    /// </remarks>
    public async Task<LeaveResult> LeaveAsync(int leagueId, string userId, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var member = await db.LeagueMembers.SingleOrDefaultAsync(m => m.LeagueId == leagueId && m.UserId == userId, ct);
        if (member is null)
            return LeaveResult.NotMember;

        var others = await db.LeagueMembers.AsNoTracking()
            .CountAsync(m => m.LeagueId == leagueId && m.UserId != userId, ct);
        var league = await db.Leagues.SingleAsync(l => l.Id == leagueId, ct);

        if (others == 0)
        {
            await LeagueDeletion.DeleteAsync(db, leagueId, ct);
            await transaction.CommitAsync(ct);
            return LeaveResult.LeagueDeleted;
        }
        if (league.OwnerId == userId)
            return LeaveResult.OwnerMustStay;

        await DropUnlockedPicksAsync(leagueId, userId, ct);
        db.LeagueMembers.Remove(member);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return LeaveResult.Left;
    }

    public enum DeleteResult { Deleted, NotFound, NotOwner }

    /// <summary>Only the owner can delete a league. Its picks and memberships go in the same transaction.</summary>
    public async Task<DeleteResult> DeleteAsync(int leagueId, string userId, CancellationToken ct = default)
    {
        // Outsiders get the same answer as for a league that doesn't exist
        if (!await IsMemberAsync(leagueId, userId, ct))
            return DeleteResult.NotFound;
        if (!await db.Leagues.AnyAsync(l => l.Id == leagueId && l.OwnerId == userId, ct))
            return DeleteResult.NotOwner;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LeagueDeletion.DeleteAsync(db, leagueId, ct);
        await transaction.CommitAsync(ct);
        return DeleteResult.Deleted;
    }

    private async Task DropUnlockedPicksAsync(int leagueId, string userId, CancellationToken ct)
    {
        var matches = await db.Matches.AsNoTracking().ToListAsync(ct);
        var open = new LastOneStanding(matches, [], _clock.GetUtcNow().UtcDateTime).Weeks
            .Where(w => !w.Locked).Select(w => w.Number).ToList();
        if (open.Count == 0)
            return;

        await db.LastOneStandingPicks
            .Where(p => p.LeagueId == leagueId && p.UserId == userId && open.Contains(p.Gameweek))
            .ExecuteDeleteAsync(ct);
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<bool> IsFullAsync(string userId, CancellationToken ct) =>
        await db.LeagueMembers.CountAsync(m => m.UserId == userId, ct) >= MaxPerPlayer;
}
