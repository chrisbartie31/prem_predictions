using System.Net.Http.Json;
using PremLeague.Api.Competitions;

namespace PremLeague.Api.Football;

public partial class FootballDataClient : ICompetitionPlayerSource
{
    public async Task<IReadOnlyList<CompetitionPlayer>> GetCompetitionPlayersAsync(string competition, CancellationToken ct)
    {
        // The default is 10. The free key accepts a limit that takes in everyone who has scored.
        var response = await http.GetFromJsonAsync<ScorersResponse>($"competitions/{competition}/scorers?limit=500", ct)
            ?? throw new InvalidOperationException("football-data.org returned an empty response.");

        return response.Scorers
            .Where(s => s.Team.Name is not null)
            .Select(s => new CompetitionPlayer(s.Player.Id, s.Player.Name, FullName(s.Player), 
                s.Team.ShortName ?? s.Team.Name!, s.Team.Name!, PositionOf(s.Player.Section), null,
                null, null, s.Goals,
                // football-data leaves out a count of nothing
                s.Assists ?? 0, null, null, null, null, null, null, null, null,
                s.Penalties ?? 0, s.PlayedMatches))
            .OrderByDescending(p => p.Goals).ThenByDescending(p => p.Assists)
            .ThenBy(p => p.PlayedMatches).ThenBy(p => p.Name)
            .ToList();
    }

    private static string FullName(ScorerPlayer p) =>
        string.Join(' ', new[] { p.FirstName, p.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } full
            ? full
            : p.Name;

    // The same short codes as the Premier League feed, which the app filters on
    private static string? PositionOf(string? section) => section switch
    {
        "Goalkeeper" => "GKP",
        "Defence" => "DEF",
        "Midfield" => "MID",
        "Offence" => "FWD",
        _ => null,
    };

    private record ScorersResponse(List<Scorer> Scorers);
    private record Scorer(ScorerPlayer Player, ApiTeam Team, int? PlayedMatches, int Goals, int? Assists, int? Penalties);
    private record ScorerPlayer(int Id, string Name, string? FirstName, string? LastName, string? Section);
}
