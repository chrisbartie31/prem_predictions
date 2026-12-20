using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Push;

namespace PremLeague.Api.Accounts;

public record SavedTeam(string? Team, string? League, List<string>? Names);
public record SavedMatch(string? Competition, int Id, DateTime KickoffUtc);
public record SettingsBody(List<SavedTeam>? Teams, List<SavedMatch>? Matches, bool? Alerts);

public static class SettingsEndpoints
{
    public const int MaxTeams = 30, MaxNames = 8, MaxName = 60, MaxMatches = 50;

    /// <summary>GET and PUT /api/me/settings, for the signed-in player only.</summary>
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/api/me/settings").RequireAuthorization();

        settings.MapGet("", async (ClaimsPrincipal principal, UserManager<AppUser> users, LeagueDbContext db,
            CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            var saved = await db.UserSettings.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId, ct);
            var body = saved is null ? null : JsonSerializer.Deserialize<SettingsBody>(saved.Json, JsonSerializerOptions.Web);
            // saved: false tells a device there is nothing here yet, which is not the same as following no clubs
            return Results.Ok(new
            {
                saved = body is not null,
                teams = body?.Teams ?? [],
                matches = body?.Matches ?? [],
                alerts = body?.Alerts ?? false,
            });
        });

        settings.MapPut("", async (SettingsBody body, ClaimsPrincipal principal, UserManager<AppUser> users,
            LeagueDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (Problem(body) is { } problem)
                return Results.Problem(problem, statusCode: 400);
            // A token can outlive its account for a few minutes
            if (await users.GetUserAsync(principal) is not { } user)
                return Results.Unauthorized();

            var saved = await db.UserSettings.SingleOrDefaultAsync(s => s.UserId == user.Id, ct);
            if (saved is null)
                db.UserSettings.Add(saved = new UserSettings { UserId = user.Id });
            saved.Json = JsonSerializer.Serialize(body, JsonSerializerOptions.Web);
            saved.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Two devices saving for the first time at once: the app tries again
                return Results.Problem("Couldn't save just now. Try again.", statusCode: 409);
            }

            return Results.NoContent();
        });
    }

    private static string? Problem(SettingsBody body)
    {
        static bool Name(string? name) => name is { Length: > 0 and <= MaxName } && !name.Any(char.IsControl);

        if (body.Teams is null || body.Matches is null)
            return "Both teams and matches are required.";
        if (body.Teams.Count > MaxTeams)
            return $"At most {MaxTeams} clubs.";
        if (!body.Teams.All(t => t is not null && Name(t.Team) && PushCompetitions.IsKnown(t.League)
                && (t.Names is null || t.Names.Count <= MaxNames && t.Names.All(Name))))
            return "A club isn't valid.";
        if (body.Matches.Count > MaxMatches)
            return $"At most {MaxMatches} matches.";
        return body.Matches.All(m => m is { Id: > 0 } && PushCompetitions.IsKnown(m.Competition)) ? null : "A match isn't valid.";
    }
}
