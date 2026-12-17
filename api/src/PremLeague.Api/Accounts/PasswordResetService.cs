using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Accounts;

public enum ResetResult { Done, InvalidToken, WeakPassword }

public class PasswordResetService(LeagueDbContext db, UserManager<AppUser> users, IEmailSender email,
    IConfiguration config, IHostEnvironment environment, TimeProvider clock, ILogger<PasswordResetService> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Emails a reset link if there is an account for the address. Does nothing otherwise, and never says which,
    /// so the answer to the player is the same either way.
    /// </summary>
    public async Task RequestAsync(string emailAddress, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // Expired and used tokens are of no use to anyone
        await db.PasswordResetTokens.Where(t => t.ExpiresUtc < now).ExecuteDeleteAsync(ct);

        if (await users.FindByEmailAsync(emailAddress.Trim()) is not { Email: { } to } user)
            return;

        var baseUrl = config["App:Url"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl) && environment.IsDevelopment())
            baseUrl = "http://localhost:8081";
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            logger.LogWarning("App:Url is not set, so a password reset link can't be built. Set App__Url.");
            return;
        }

        // One live link per account: asking again replaces the last one
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id).ExecuteDeleteAsync(ct);

        var token = WebEncoders(RandomNumberGenerator.GetBytes(32));
        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = Hash(token),
            CreatedUtc = now,
            ExpiresUtc = now + Lifetime,
        });
        await db.SaveChangesAsync(ct);

        var link = $"{baseUrl}/reset-password?token={token}";
        var text = $"""
            Someone asked to reset the password for your TopCorner account.

            Open this link within an hour to choose a new password:
            {link}

            If that wasn't you, ignore this email and nothing will change.
            """;
        var html = $"""
            <p>Someone asked to reset the password for your TopCorner account.</p>
            <p><a href="{link}">Choose a new password</a> (the link works once, for an hour).</p>
            <p>If that wasn't you, ignore this email and nothing will change.</p>
            """;

        try
        {
            await email.SendAsync(new EmailMessage(to, "Reset your TopCorner password", text, html), ct);
        }
        catch (Exception ex)
        {
            // Not the token or link: the log mustn't be a way to take over an account
            logger.LogError("Sending a password reset email failed: {Error}", ex.Message);
        }
    }

    /// <summary>
    /// Sets a new password if the token is live. The token is used up by the attempt that succeeds, and a wrong
    /// password (too weak) leaves it usable. Every sign-in the account had stops working.
    /// </summary>
    public async Task<(ResetResult Result, IEnumerable<IdentityError> Errors)> ResetAsync(string token, string password,
        CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Hash(token.Trim());

        var stored = await db.PasswordResetTokens.AsNoTracking()
            .SingleOrDefaultAsync(t => t.TokenHash == hash && t.UsedUtc == null && t.ExpiresUtc > now, ct);
        if (stored is null || await users.FindByIdAsync(stored.UserId) is not { } user)
            return (ResetResult.InvalidToken, []);

        // Claim the token first, so two requests with the same link can't both win
        var claimed = await db.PasswordResetTokens
            .Where(t => t.Id == stored.Id && t.UsedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedUtc, now), ct);
        if (claimed == 0)
            return (ResetResult.InvalidToken, []);

        // Identity checks the password rules, and changes the security stamp, which ends every refresh token
        var identityToken = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, identityToken, password);
        if (!result.Succeeded)
        {
            await db.PasswordResetTokens.Where(t => t.Id == stored.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedUtc, (DateTime?)null), ct);
            return (ResetResult.WeakPassword, result.Errors);
        }

        await db.PasswordResetTokens.Where(t => t.UserId == user.Id).ExecuteDeleteAsync(ct);
        return (ResetResult.Done, []);
    }

    private static string WebEncoders(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
