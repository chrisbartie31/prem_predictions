using PremLeague.Api.Football;

namespace PremLeague.Api.Competitions;

public static class CompetitionEndpoints
{
    public static void MapCompetitionEndpoints(this WebApplication app, string corsPolicy)
    {
        var competitions = app.MapGroup("/api/competitions/{code}").RequireCors(corsPolicy);

        // The current round by default, or ?round=5 or ?round=LAST_16
        competitions.MapGet("/matches", async (string code, string? round, CompetitionCache<CompetitionMatch> cache,
            ICompetitionSource source, TimeProvider clock, CancellationToken ct) =>
        {
            if (!CompetitionList.Codes.Contains(code))
                return Results.NotFound();

            return await cache.GetAsync(code, source.GetCompetitionMatchesAsync, ct) is { } season
                ? Results.Ok(Rounds.Pick(season.Rows, round, clock.GetUtcNow().UtcDateTime))
                : Unavailable();
        });

        competitions.MapGet("/table", async (string code, CompetitionCache<TableRow> cache,
            ICompetitionSource source, CancellationToken ct) =>
        {
            if (!CompetitionList.Codes.Contains(code))
                return Results.NotFound();

            return await cache.GetAsync(code, source.GetTableAsync, ct) is { } table
                ? Results.Ok(table)
                : Unavailable();
        });
    }

    private static IResult Unavailable() =>
        Results.Problem("This competition isn't available right now. Try again in a minute.", statusCode: 503);
}
