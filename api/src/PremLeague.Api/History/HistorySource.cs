using PremLeague.Api.Football;

namespace PremLeague.Api.History;

public interface IHistorySource
{
    /// <summary>Every result from <see cref="Seasons.First"/> up to the end of last season.</summary>
    Task<IReadOnlyList<HistoricMatch>> GetMatchesAsync(CancellationToken ct);
}

/// <summary>
/// openfootball for the older seasons. Last season comes from football-data.org, which the free
/// key still covers, because openfootball can take a while to fill it in.
/// </summary>
public class HistorySource(OpenFootballClient openFootball, IFixtureSource footballData, TimeProvider clock)
    : IHistorySource
{
    public async Task<IReadOnlyList<HistoricMatch>> GetMatchesAsync(CancellationToken ct)
    {
        var last = Seasons.Current(clock.GetUtcNow()) - 1;
        var older = Enumerable.Range(Seasons.First, last - Seasons.First)
            .Select(season => openFootball.GetSeasonAsync(season, ct));
        var lastSeason = footballData.GetSeasonAsync(last, ct);

        var matches = (await Task.WhenAll(older)).SelectMany(m => m).ToList();
        matches.AddRange((await lastSeason)
            .Where(m => m.HomeScore is not null && m.AwayScore is not null)
            .Select(m => new HistoricMatch(last, DateOnly.FromDateTime(m.KickoffUtc),
                TeamNames.Normalise(m.HomeTeam), TeamNames.Normalise(m.AwayTeam),
                m.HomeScore!.Value, m.AwayScore!.Value)));
        return matches;
    }
}
