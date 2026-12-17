using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using PremLeague.Api.Data;
using PremLeague.Api.Predictions;
using static PremLeague.Api.Leagues.LeagueService;

namespace PremLeague.Api.Leagues;

public record CreateLeagueRequest(string? Name);
public record JoinLeagueRequest(string? Code);

public static class LeagueEndpoints
{
    public static void MapLeagueEndpoints(this IEndpointRouteBuilder app)
    {
        var leagues = app.MapGroup("/api/leagues").RequireAuthorization();

        leagues.MapGet("", async (ClaimsPrincipal principal, UserManager<AppUser> users, LeagueService service,
            CancellationToken ct) => Results.Ok(await service.ForPlayerAsync(users.GetUserId(principal)!, ct)));

        leagues.MapPost("", async (CreateLeagueRequest request, ClaimsPrincipal principal,
            UserManager<AppUser> users, LeagueService service, CancellationToken ct) =>
        {
            var name = request.Name?.Trim();
            if (name is null || name.Length is < 2 or > 40)
                return Results.Problem("League name must be 2 to 40 characters.", statusCode: 400);

            if (await users.GetUserAsync(principal) is not { DisplayName: not null } user)
                return Results.Problem("Pick a display name first.", statusCode: 400);

            return await service.CreateAsync(user.Id, name, ct) is { } league
                ? Results.Ok(league)
                : TooMany();
        });

        leagues.MapPost("/join", async (JoinLeagueRequest request, ClaimsPrincipal principal,
            UserManager<AppUser> users, LeagueService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Code))
                return Results.Problem("Enter an invite code.", statusCode: 400);

            if (await users.GetUserAsync(principal) is not { DisplayName: not null } user)
                return Results.Problem("Pick a display name first.", statusCode: 400);

            var (result, leagueId) = await service.JoinAsync(user.Id, request.Code, ct);
            return result switch
            {
                JoinResult.Joined => Results.Ok(new { leagueId }),
                JoinResult.NotFound => Results.Problem("No league has that code.", statusCode: 404),
                _ => TooMany(),
            };
        });

        // Only members can see a league. Others get the same answer as for a league that doesn't exist.
        leagues.MapGet("/{id:int}/leaderboard", async (int id, int? gameweek, ClaimsPrincipal principal,
            UserManager<AppUser> users, LeagueService service, LeagueDbContext db, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            return await service.IsMemberAsync(id, userId, ct)
                ? Results.Ok(await Leaderboard.BuildAsync(db, userId, gameweek, id, ct))
                : Results.Problem("No such league.", statusCode: 404);
        });

        // Leave a league. /membership is the older name for the same thing.
        foreach (var path in new[] { "/{id:int}/members/me", "/{id:int}/membership" })
            leagues.MapDelete(path, async (int id, ClaimsPrincipal principal,
                UserManager<AppUser> users, LeagueService service, CancellationToken ct) =>
                await service.LeaveAsync(id, users.GetUserId(principal)!, ct) switch
                {
                    LeaveResult.Left or LeaveResult.LeagueDeleted => Results.NoContent(),
                    LeaveResult.OwnerMustStay => Results.Problem(
                        "You own this league, so you can't leave while other people are in it. Delete the league instead, or ask the others to leave first.",
                        statusCode: 409),
                    _ => Results.Problem("No such league.", statusCode: 404),
                });

        leagues.MapDelete("/{id:int}", async (int id, ClaimsPrincipal principal,
            UserManager<AppUser> users, LeagueService service, CancellationToken ct) =>
            await service.DeleteAsync(id, users.GetUserId(principal)!, ct) switch
            {
                DeleteResult.Deleted => Results.NoContent(),
                DeleteResult.NotOwner => Results.Problem("Only the person who created the league can delete it.", statusCode: 403),
                _ => Results.Problem("No such league.", statusCode: 404),
            });
    }

    private static IResult TooMany() =>
        Results.Problem($"You can be in at most {MaxPerPlayer} leagues.", statusCode: 409);
}
