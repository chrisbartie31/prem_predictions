using System.Net.Http.Json;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

public interface IFixtureSource
{
    Task<IReadOnlyList<Match>> GetSeasonAsync(CancellationToken ct);

    /// <summary>A given season, named by the year it started. The free key only reaches recent ones.</summary>
    Task<IReadOnlyList<Match>> GetSeasonAsync(int season, CancellationToken ct);
}

/// <summary>Reads Premier League fixtures and results from football-data.org (v4).</summary>
public partial class FootballDataClient(HttpClient http) : IFixtureSource, IStandingsSource
{
    public Task<IReadOnlyList<Match>> GetSeasonAsync(CancellationToken ct) => GetMatchesAsync("", ct);

    public Task<IReadOnlyList<Match>> GetSeasonAsync(int season, CancellationToken ct) =>
        GetMatchesAsync($"?season={season}", ct);

    private async Task<IReadOnlyList<Match>> GetMatchesAsync(string query, CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<MatchesResponse>($"competitions/PL/matches{query}", ct)
            ?? throw new InvalidOperationException("football-data.org returned an empty response.");

        return response.Matches
            // Fixtures without confirmed teams or gameweek can't be predicted yet
            .Where(m => m.Matchday is not null && m.HomeTeam.Name is not null && m.AwayTeam.Name is not null)
            .Select(m => new Match
            {
                Id = m.Id,
                Gameweek = m.Matchday!.Value,
                KickoffUtc = m.UtcDate.UtcDateTime,
                Status = m.Status,
                HomeTeam = m.HomeTeam.Name!,
                AwayTeam = m.AwayTeam.Name!,
                HomeScore = m.Score.FullTime.Home,
                AwayScore = m.Score.FullTime.Away,
            })
            .ToList();
    }

    public Task<IReadOnlyList<TableRow>> GetTableAsync(CancellationToken ct) => GetTableAsync("PL", ct);

    public async Task<IReadOnlyList<TableRow>> GetTableAsync(string competition, CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<StandingsResponse>($"competitions/{competition}/standings", ct)
            ?? throw new InvalidOperationException("football-data.org returned an empty response.");

        return response.Standings
            .Single(s => s.Type == "TOTAL") // the others are home-only and away-only
            .Table
            .Select(r => new TableRow(r.Position, r.Team.Name!, r.Team.ShortName ?? r.Team.Name!,
                r.PlayedGames, r.Won, r.Draw, r.Lost, r.GoalDifference, r.Points))
            .ToList();
    }

    private record MatchesResponse(List<ApiMatch> Matches);
    private record StandingsResponse(List<ApiStandings> Standings);
    private record ApiStandings(string Type, List<ApiRow> Table);
    private record ApiRow(int Position, ApiTeam Team, int PlayedGames, int Won, int Draw, int Lost,
        int GoalDifference, int Points);
    private record ApiMatch(int Id, DateTimeOffset UtcDate, string Status, int? Matchday,
        ApiTeam HomeTeam, ApiTeam AwayTeam, ApiScore Score);
    private record ApiTeam(string? Name, string? ShortName = null);
    private record ApiScore(ApiGoals FullTime);
    private record ApiGoals(int? Home, int? Away);
}
