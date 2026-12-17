using System.Collections.Concurrent;
using PremLeague.Api.Competitions.Espn;
using PremLeague.Api.Football;

namespace PremLeague.Api.Competitions;

/// <summary>
/// A player's season totals in a competition. The fields match <see cref="Player"/> (what /api/players
/// returns for the Premier League); a stat the source doesn't have is null, so apps can hide it.
/// football-data.org only lists top scorers, so for the other leagues that is everything but
/// Goals, Assists, Penalties and PlayedMatches.
/// </summary>
/// <param name="TeamName">The club's full name, as the competition table spells it. Team is as the matches do.</param>
/// <param name="Penalties">Goals scored from the spot (inside Goals). Null for the Premier League.</param>
/// <param name="PlayedMatches">Matches played. Null for the Premier League, which has Starts and Minutes.</param>
public record CompetitionPlayer(int Id, string Name, string FullName, string Team, string TeamName, string? Position,
    string? News, int? Minutes, int? Starts, int Goals, int? Assists, double? ExpectedGoals, double? ExpectedAssists,
    int? CleanSheets, int? GoalsConceded, int? Saves, int? YellowCards, int? RedCards, int? FantasyPoints,
    int? Penalties, int? PlayedMatches, PlayerPhoto? Photo = null)
{
    public static CompetitionPlayer From(Player p) => new(p.Id, p.Name, p.FullName, p.Team, p.Team, p.Position,
        p.News, p.Minutes, p.Starts, p.Goals, p.Assists, p.ExpectedGoals, p.ExpectedAssists, p.CleanSheets,
        p.GoalsConceded, p.Saves, p.YellowCards, p.RedCards, p.FantasyPoints, null, null, p.Photo);
}

public interface ICompetitionPlayerSource
{
    /// <summary>The competition's top scorers this season, most goals first.</summary>
    Task<IReadOnlyList<CompetitionPlayer>> GetCompetitionPlayersAsync(string competition, CancellationToken ct);
}

/// <summary>
/// Scorers change at most a few times a week, and football-data.org allows 10 requests a minute,
/// so each competition is read at most once in <see cref="KeepFor"/>.
/// </summary>
public class CompetitionPlayerCache(TimeProvider clock, ILogger<SnapshotCache<CompetitionPlayer>> logger)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<string, SnapshotCache<CompetitionPlayer>> _caches = new();

    public Task<Snapshot<CompetitionPlayer>?> GetAsync(string competition, ICompetitionPlayerSource source,
        CancellationToken ct) =>
        _caches.GetOrAdd(competition, _ => new SnapshotCache<CompetitionPlayer>(clock, logger, KeepFor))
            .GetAsync(token => source.GetCompetitionPlayersAsync(competition, token), ct);
}

public static class CompetitionPlayerEndpoints
{
    /// <summary>GET /api/competitions/{code}/players: { updatedUtc, rows }, like /api/players.</summary>
    public static void MapCompetitionPlayerEndpoints(this WebApplication app, string corsPolicy) =>
        app.MapGet("/api/competitions/{code}/players", async (string code, CompetitionPlayerCache cache,
            ICompetitionPlayerSource source, EspnCompetitionService espn, SnapshotCache<Player> premierLeague,
            IPlayerSource premierLeagueSource, CancellationToken ct) =>
        {
            if (code == "PL")
                return await premierLeague.GetAsync(premierLeagueSource.GetPlayersAsync, ct) is { } all
                    ? Results.Ok(new Snapshot<CompetitionPlayer>(all.UpdatedUtc, all.Rows.Select(CompetitionPlayer.From).ToList()))
                    : Unavailable();

            var fromEspn = EspnCatalog.Find(code);
            if (fromEspn is null && !CompetitionList.Codes.Contains(code))
                return Results.NotFound();

            return await cache.GetAsync(fromEspn?.Code ?? code, fromEspn is null ? source : espn, ct) is { } players ? Results.Ok(players) : Unavailable();
        }).RequireCors(corsPolicy);

    private static IResult Unavailable() =>
        Results.Problem("Player stats aren't available right now.", statusCode: 503);
}
