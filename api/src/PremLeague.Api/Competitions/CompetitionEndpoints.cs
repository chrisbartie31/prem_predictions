using PremLeague.Api.Competitions.Espn;
using PremLeague.Api.Football;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Api.Competitions;

public static class CompetitionEndpoints
{
    public static void MapCompetitionEndpoints(this WebApplication app, string corsPolicy)
    {
        // Every competition the app can show, for its league picker
        app.MapGet("/api/competitions", () => Results.Ok(EspnCatalog.Everything)).RequireCors(corsPolicy);

        var competitions = app.MapGroup("/api/competitions/{code}").RequireCors(corsPolicy);

        // The current round by default, or ?round=5 or ?round=LAST_16
        competitions.MapGet("/matches", async (string code, string? round, CompetitionCache<CompetitionMatch> cache,
            ICompetitionSource source, EspnCompetitionService espn, TimeProvider clock, IServiceProvider services,
            CancellationToken ct) =>
        {
            if (EspnCatalog.Find(code) is { } fromEspn)
            {
                try
                {
                    return Results.Ok(await espn.GetRoundAsync(fromEspn, round, ct));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is EspnUnavailableException or System.Text.Json.JsonException)
                {
                    return Unavailable();
                }
            }

            if (!CompetitionList.Codes.Contains(code))
                return Results.NotFound();

            if (await cache.GetAsync(code, source.GetCompetitionMatchesAsync, ct) is not { } season)
                return Unavailable();

            var picked = Rounds.Pick(season.Rows, round, clock.GetUtcNow().UtcDateTime);
            if (services.GetService<LiveScores>() is { } live)
                picked = picked with { Matches = await live.ApplyAsync(code, picked.Matches, ct) };
            return Results.Ok(picked);
        });

        competitions.MapGet("/table", async (string code, CompetitionCache<TableRow> cache,
            ICompetitionSource source, EspnCompetitionService espn, CancellationToken ct) =>
        {
            var fromEspn = EspnCatalog.Find(code);
            if (fromEspn is null && !CompetitionList.Codes.Contains(code))
                return Results.NotFound();
            // A cup has no table: say so with no rows (GET /api/competitions has hasTable: false)
            if (fromEspn is { Cup: true })
                return Results.Ok(new Snapshot<TableRow>(DateTime.UtcNow, []));

            return await cache.GetAsync(fromEspn?.Code ?? code, fromEspn is null ? source.GetTableAsync : espn.GetTableAsync, ct) is { } table
                ? Results.Ok(table)
                : Unavailable();
        });
    }

    private static IResult Unavailable() =>
        Results.Problem("This competition isn't available right now. Try again in a minute.", statusCode: 503);
}
