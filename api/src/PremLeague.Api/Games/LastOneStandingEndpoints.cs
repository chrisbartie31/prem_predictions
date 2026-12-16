using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using PremLeague.Api.Data;
using PremLeague.Api.Leagues;

namespace PremLeague.Api.Games;

public record PickRequest(int? Gameweek, string? Team);

public static class LastOneStandingEndpoints
{
    public static void MapLastOneStandingEndpoints(this IEndpointRouteBuilder app)
    {
        var game = app.MapGroup("/api/leagues/{id:int}/last-one-standing").RequireAuthorization();

        // As with the league table, outsiders get the same answer as for a league that doesn't exist
        game.MapGet("", async (int id, ClaimsPrincipal principal, UserManager<AppUser> users, LeagueService leagues,
            LastOneStandingService service, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            return await leagues.IsMemberAsync(id, userId, ct)
                ? Results.Ok(await service.ViewAsync(id, userId, ct))
                : NoSuchLeague();
        });

        game.MapPut("/pick", async (int id, PickRequest request, ClaimsPrincipal principal,
            UserManager<AppUser> users, LeagueService leagues, LastOneStandingService service, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            if (!await leagues.IsMemberAsync(id, userId, ct))
                return NoSuchLeague();
            if (request is not { Gameweek: { } gameweek, Team: { } team })
                return Results.Problem("Both gameweek and team are required.", statusCode: 400);

            return await service.PickAsync(id, userId, gameweek, team, ct) switch
            {
                PickSaveResult.Saved => Results.NoContent(),
                PickSaveResult.Closed => Conflict("Picks for that gameweek are closed."),
                PickSaveResult.Out => Conflict("You're out of this round."),
                PickSaveResult.Waiting => Conflict("This round has started. You can join the next one."),
                PickSaveResult.TeamUsed => Conflict("You've already used that team this round."),
                _ => Results.Problem("That team isn't playing this gameweek.", statusCode: 400),
            };
        });
    }

    private static IResult NoSuchLeague() => Results.Problem("No such league.", statusCode: 404);

    private static IResult Conflict(string message) => Results.Problem(message, statusCode: 409);
}
