using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Competitions;
using PremLeague.Api.Competitions.Espn;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.MatchDetail;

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
        if (services.GetService<LiveScores>() is { } live)
            await live.ApplyAsync(rows, ct);
        return rows.Select(m => new PushMatch(Code, m.Id, m.KickoffUtc, m.Status, m.HomeTeam, m.AwayTeam,
            m.HomeScore, m.AwayScore)).ToList();
    }

    public async Task RefreshAsync(IServiceProvider services, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config["FootballData:ApiKey"])) return;
        await services.GetRequiredService<FixtureImporter>().ImportAsync(ct);
    }
}

/// <summary>
/// Any other league or cup the app lists, watched only while a subscription asks about it. Read from
/// the same feeds and caches as the app's own pages, so watching adds little to what they are asked.
/// </summary>
public class LeaguePush(string code) : IPushCompetition
{
    /// <summary>How old football-data.org's scores may get while a match is on.</summary>
    public static readonly TimeSpan LiveAge = TimeSpan.FromSeconds(90);

    public string Code => code;

    public Task<IReadOnlyList<PushMatch>> GetMatchesAsync(IServiceProvider services, CancellationToken ct) =>
        ReadAsync(services, maxAge: null, ct);

    public async Task RefreshAsync(IServiceProvider services, CancellationToken ct)
    {
        // ESPN's days expire by themselves, within a minute while a match is on
        if (EspnCatalog.Find(code) is null) await ReadAsync(services, LiveAge, ct);
    }

    private async Task<IReadOnlyList<PushMatch>> ReadAsync(IServiceProvider services, TimeSpan? maxAge, CancellationToken ct)
    {
        IReadOnlyList<CompetitionMatch> matches;
        if (EspnCatalog.Find(code) is { } fromEspn)
        {
            var espn = services.GetRequiredService<EspnCompetitionService>();
            matches = (await espn.GetRoundAsync(fromEspn, null, ct)).Matches;
        }
        else
        {
            var cache = services.GetRequiredService<CompetitionCache<CompetitionMatch>>();
            var source = services.GetRequiredService<ICompetitionSource>();
            var season = await cache.GetAsync(code, source.GetCompetitionMatchesAsync, ct, maxAge);
            var from = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddDays(-2);
            matches = season?.Rows.Where(m => m.KickoffUtc >= from).ToList() ?? [];
            if (services.GetService<LiveScores>() is { } live)
                matches = await live.ApplyAsync(code, matches, ct);
        }
        return matches.Select(m => new PushMatch(code, m.Id, m.KickoffUtc, m.Status, m.HomeTeam, m.AwayTeam,
            m.HomeScore, m.AwayScore)).ToList();
    }
}

public static class PushCompetitions
{
    public static bool IsKnown(string? code) =>
        code == "PL" || code is not null && (CompetitionList.Codes.Contains(code) || EspnCatalog.Find(code)?.Code == code);

    /// <summary>The leagues beyond the Premier League that somebody is waiting to hear from.</summary>
    public static async Task<IReadOnlyList<string>> WantedAsync(LeagueDbContext db, CancellationToken ct)
    {
        var rows = await db.PushSubscriptions.AsNoTracking()
            .Where(s => s.Leagues != "" || s.Matches != "").ToListAsync(ct);
        return rows.SelectMany(s => s.LeagueList.Concat(s.MatchList.Select(m => m.Split(':')[0])))
            .Where(c => c != "PL").Distinct().Order().ToList();
    }
}
