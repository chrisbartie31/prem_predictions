using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Accounts;
using PremLeague.Api.Data;

namespace PremLeague.Api.Predictions;

public record ScoreRequest(int? HomeGoals, int? AwayGoals);
public record ProfileRequest(string? DisplayName);

public static class PlayerEndpoints
{
    /// <summary>Endpoints for the signed-in player. Every query is limited to their own id.</summary>
    public static void MapPlayerEndpoints(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization();

        me.MapDeleteAccount();

        app.MapGet("/api/leaderboard", async (int? gameweek, ClaimsPrincipal principal, UserManager<AppUser> users,
            LeagueDbContext db, CancellationToken ct) =>
                Results.Ok(await Leaderboard.BuildAsync(db, users.GetUserId(principal)!, gameweek, ct: ct)))
            .RequireAuthorization();

        me.MapGet("", async (ClaimsPrincipal principal, UserManager<AppUser> users) =>
            await users.GetUserAsync(principal) is { } user
                ? Results.Ok(new { user.Email, user.DisplayName })
                : Results.Unauthorized());

        me.MapPut("", async (ProfileRequest request, ClaimsPrincipal principal, UserManager<AppUser> users) =>
        {
            var name = request.DisplayName?.Trim();
            if (name is null || name.Length is < 2 or > 30)
                return Results.Problem("Display name must be 2 to 30 characters.", statusCode: 400);

            if (await users.GetUserAsync(principal) is not { } user)
                return Results.Unauthorized();

            user.DisplayName = name;
            await users.UpdateAsync(user);
            return Results.NoContent();
        });

        me.MapGet("/predictions", async (int? gameweek, ClaimsPrincipal principal, UserManager<AppUser> users,
            LeagueDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            gameweek ??= await Gameweeks.CurrentAsync(db, clock.GetUtcNow().UtcDateTime, ct);

            var saved = await db.Predictions.AsNoTracking()
                .Include(p => p.Match)
                .Where(p => p.UserId == userId && p.Match!.Gameweek == gameweek)
                .ToListAsync(ct);

            var predictions = saved.Select(p => new
            {
                p.MatchId, p.HomeGoals, p.AwayGoals, p.UpdatedUtc,
                Points = Scoring.Points(p, p.Match!),
            });

            return Results.Ok(new { gameweek, predictions });
        });

        me.MapPut("/predictions/{matchId:int}", async (int matchId, ScoreRequest request, ClaimsPrincipal principal,
            UserManager<AppUser> users, PredictionService service, CancellationToken ct) =>
        {
            if (request is not { HomeGoals: { } home, AwayGoals: { } away })
                return Results.Problem("Both homeGoals and awayGoals are required.", statusCode: 400);

            return await service.SaveAsync(users.GetUserId(principal)!, matchId, home, away, ct) switch
            {
                SaveResult.Saved => Results.NoContent(),
                SaveResult.MatchNotFound => Results.Problem("No such match.", statusCode: 404),
                SaveResult.Locked => Results.Problem("Predictions for this match are closed.", statusCode: 409),
                _ => Results.Problem($"Goals must be between 0 and {PredictionService.MaxGoals}.", statusCode: 400),
            };
        });
    }
}
