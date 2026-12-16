using System.Globalization;
using System.Net.Http.Json;
using PremLeague.Api.Competitions;

namespace PremLeague.Api.Football;

public partial class FootballDataClient : ICompetitionSource
{
    public async Task<IReadOnlyList<CompetitionMatch>> GetCompetitionMatchesAsync(string competition, CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<SeasonResponse>($"competitions/{competition}/matches", ct)
            ?? throw new InvalidOperationException("football-data.org returned an empty response.");

        var matches = new List<CompetitionMatch>();
        foreach (var m in response.Matches)
        {
            // Knockout ties are listed before anyone knows who plays in them
            if (m.HomeTeam.Name is null || m.AwayTeam.Name is null || RoundOf(m) is not { } round)
                continue;

            var penalties = m.Score.Penalties;
            matches.Add(new CompetitionMatch(m.Id, round.Id, round.Name, m.UtcDate.UtcDateTime, m.Status,
                m.HomeTeam.ShortName ?? m.HomeTeam.Name, m.AwayTeam.ShortName ?? m.AwayTeam.Name,
                // "Full time" counts the shoot-out goals too, so take them back off
                m.Score.FullTime.Home - (penalties?.Home ?? 0), m.Score.FullTime.Away - (penalties?.Away ?? 0),
                penalties?.Home, penalties?.Away));
        }

        return matches;
    }

    private static Round? RoundOf(SeasonMatch match)
    {
        if (match.Stage is "REGULAR_SEASON" or "LEAGUE_STAGE")
            return match.Matchday is { } day ? new Round($"{day}", $"Matchday {day}") : null;

        // Both legs of a knockout tie belong to the same round
        var name = match.Stage switch
        {
            "PLAYOFFS" => "Play-offs",
            "LAST_16" => "Round of 16",
            "QUARTER_FINALS" => "Quarter-finals",
            "SEMI_FINALS" => "Semi-finals",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(match.Stage.Replace('_', ' ').ToLowerInvariant()),
        };
        return new Round(match.Stage, name);
    }

    private record SeasonResponse(List<SeasonMatch> Matches);
    private record SeasonMatch(int Id, DateTimeOffset UtcDate, string Status, string Stage, int? Matchday,
        ApiTeam HomeTeam, ApiTeam AwayTeam, SeasonScore Score);
    private record SeasonScore(ApiGoals FullTime, ApiGoals? Penalties);
}
