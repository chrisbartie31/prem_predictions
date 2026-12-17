using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;

namespace PremLeague.Api.Push;

/// <summary>A competition the sender watches. Add one of these to cover another league.</summary>
public interface IPushCompetition
{
    string Code { get; }
    Task<IReadOnlyList<PushMatch>> GetMatchesAsync(IServiceProvider services, CancellationToken ct);
    /// <summary>Asks the source for fresh scores. Called about once a minute, and only while a match is on.</summary>
    Task RefreshAsync(IServiceProvider services, CancellationToken ct);
}

/// <summary>
/// The Premier League. Its matches are already stored by <see cref="FixtureSyncService"/> (one football-data.org
/// request every few minutes), so notifying reads that table. While a match is on, it also asks
/// the same importer for a refresh, a single extra request a minute, well inside the 10-a-minute limit.
/// </summary>
public class PremierLeaguePush(IConfiguration config) : IPushCompetition
{
    public string Code => "PL";

    public async Task<IReadOnlyList<PushMatch>> GetMatchesAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<LeagueDbContext>();
        // Only matches that can matter now: not the whole season
        var from = DateTime.UtcNow.AddDays(-2);
        var rows = await db.Matches.AsNoTracking().Where(m => m.KickoffUtc >= from).ToListAsync(ct);
        return rows.Select(m => new PushMatch(Code, m.Id, m.KickoffUtc, m.Status, m.HomeTeam, m.AwayTeam,
            m.HomeScore, m.AwayScore)).ToList();
    }

    public async Task RefreshAsync(IServiceProvider services, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config["FootballData:ApiKey"])) return;
        await services.GetRequiredService<FixtureImporter>().ImportAsync(ct);
    }
}
