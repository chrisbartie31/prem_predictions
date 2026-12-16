using System.Net.Http.Json;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

public interface IFixtureSource
{
    Task<IReadOnlyList<Match>> GetSeasonAsync(CancellationToken ct);
}

/// <summary>Reads Premier League fixtures and results from football-data.org (v4).</summary>
public class FootballDataClient(HttpClient http) : IFixtureSource
{
    public async Task<IReadOnlyList<Match>> GetSeasonAsync(CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<MatchesResponse>("competitions/PL/matches", ct)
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

    private record MatchesResponse(List<ApiMatch> Matches);
    private record ApiMatch(int Id, DateTimeOffset UtcDate, string Status, int? Matchday,
        ApiTeam HomeTeam, ApiTeam AwayTeam, ApiScore Score);
    private record ApiTeam(string? Name);
    private record ApiScore(ApiGoals FullTime);
    private record ApiGoals(int? Home, int? Away);
}
