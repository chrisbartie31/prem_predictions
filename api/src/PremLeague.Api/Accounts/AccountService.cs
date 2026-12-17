using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Accounts;

public enum DeleteAccountResult { Deleted, WrongPassword, NotFound }

public class AccountService(LeagueDbContext db, UserManager<AppUser> users)
{
    /// <summary>
    /// Removes the account and everything of theirs: predictions, picks, memberships and reset links.
    /// A league they own goes to the member who has been in it longest, or is deleted if nobody else is in it.
    /// Their refresh tokens stop working as soon as the account is gone.
    /// </summary>
    public async Task<DeleteAccountResult> DeleteAsync(string userId, string? password, CancellationToken ct = default)
    {
        if (await users.FindByIdAsync(userId) is not { } user)
            return DeleteAccountResult.NotFound;
        if (string.IsNullOrEmpty(password) || !await users.CheckPasswordAsync(user, password))
            return DeleteAccountResult.WrongPassword;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var mine = await db.LeagueMembers.Where(m => m.UserId == userId).Select(m => m.LeagueId).ToListAsync(ct);
        foreach (var leagueId in mine)
        {
            var others = await db.LeagueMembers.AsNoTracking()
                .Where(m => m.LeagueId == leagueId && m.UserId != userId)
                .ToListAsync(ct);

            if (others.Count == 0)
            {
                await LeagueDeletion.DeleteAsync(db, leagueId, ct);
                continue;
            }

            var league = await db.Leagues.SingleAsync(l => l.Id == leagueId, ct);
            if (league.OwnerId == userId)
                league.OwnerId = LeagueDeletion.LongestStanding(others);
        }
        await db.SaveChangesAsync(ct);

        // Their picks go with them, so rounds already played in leagues they were in are replayed without them
        await db.LastOneStandingPicks.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.LeagueMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Predictions.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.PasswordResetTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
            throw new InvalidOperationException("Deleting the account failed: " + string.Join("; ", result.Errors.Select(e => e.Code)));

        await transaction.CommitAsync(ct);
        return DeleteAccountResult.Deleted;
    }
}
