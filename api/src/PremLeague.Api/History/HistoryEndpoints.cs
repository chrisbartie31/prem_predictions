using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;

namespace PremLeague.Api.History;

public static class HistoryEndpoints
{
    public static void MapHistoryEndpoints(this WebApplication app, string corsPolicy)
    {
        var history = app.MapGroup("/api/history").RequireCors(corsPolicy);

        // ?season=2003 is 2003-04
        history.MapGet("/table", async (int season, SnapshotCache<HistoricMatch> cache, IHistorySource source,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (season < Seasons.First || season >= Seasons.Current(clock.GetUtcNow()))
                return Results.NotFound();

            return await cache.GetAsync(source.GetMatchesAsync, ct) is { } past
                ? Results.Ok(HistoryStats.Table(past.Rows, season))
                : Unavailable();
        });

        history.MapGet("/head-to-head", async (string first, string second, SnapshotCache<HistoricMatch> cache,
            IHistorySource source, LeagueDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await cache.GetAsync(source.GetMatchesAsync, ct) is not { } past)
                return Unavailable();

            // Plus anything they have already played this season
            var season = Seasons.Current(clock.GetUtcNow());
            var thisSeason = (await db.Matches
                    .Where(m => m.Status == "FINISHED" && m.HomeScore != null && m.AwayScore != null)
                    .ToListAsync(ct))
                .Select(m => new HistoricMatch(season, DateOnly.FromDateTime(m.KickoffUtc),
                    TeamNames.Normalise(m.HomeTeam), TeamNames.Normalise(m.AwayTeam),
                    m.HomeScore!.Value, m.AwayScore!.Value));

            return Results.Ok(HistoryStats.Between(past.Rows.Concat(thisSeason), first, second));
        }).CacheOutput(CachedAnswers.Policy);
    }

    private static IResult Unavailable() =>
        Results.Problem("Past results aren't available right now.", statusCode: 503);
}
