using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PremLeague.Api.Football;

/// <summary>A player's totals for this season.</summary>
public record Player(int Id, string Name, string FullName, string Team, string Position, string? News,
    int Minutes, int Starts, int Goals, int Assists, double ExpectedGoals, double ExpectedAssists,
    int CleanSheets, int GoalsConceded, int Saves, int YellowCards, int RedCards, int FantasyPoints,
    PlayerPhoto? Photo = null);

public interface IPlayerSource
{
    Task<IReadOnlyList<Player>> GetPlayersAsync(CancellationToken ct);
}

/// <summary>
/// Reads player statistics from the public feed behind Fantasy Premier League. It needs no key,
/// but it is not a published API, so its shape can change without warning.
/// </summary>
public class FantasyPremierLeagueClient(HttpClient http, PlayerPhotos photos) : IPlayerSource
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString, // expected goals arrive as text
    };

    public async Task<IReadOnlyList<Player>> GetPlayersAsync(CancellationToken ct)
    {
        var feed = await http.GetFromJsonAsync<Feed>("bootstrap-static/", Json, ct)
            ?? throw new InvalidOperationException("Fantasy Premier League returned an empty response.");

        var teams = feed.Teams.ToDictionary(t => t.Id, t => t.Name);
        var positions = feed.ElementTypes.ToDictionary(t => t.Id, t => t.SingularNameShort);

        return feed.Elements
            .Where(e => e.Status != "u") // no longer at the club
            .Select(e => new Player(e.Id, e.WebName, $"{e.FirstName} {e.SecondName}", teams[e.Team],
                positions[e.ElementType], string.IsNullOrWhiteSpace(e.News) ? null : e.News,
                e.Minutes, e.Starts, e.GoalsScored, e.Assists, e.ExpectedGoals, e.ExpectedAssists,
                e.CleanSheets, e.GoalsConceded, e.Saves, e.YellowCards, e.RedCards, e.TotalPoints, photos.Find(e.Code)))
            .ToList();
    }

    private record Feed(List<FeedTeam> Teams, List<FeedPosition> ElementTypes, List<FeedPlayer> Elements);
    private record FeedTeam(int Id, string Name);
    private record FeedPosition(int Id, string SingularNameShort);
    private record FeedPlayer(int Id, string WebName, string FirstName, string SecondName, int Team,
        int ElementType, string Status, string? News, int Minutes, int Starts, int GoalsScored, int Assists,
        double ExpectedGoals, double ExpectedAssists, int CleanSheets, int GoalsConceded, int Saves,
        int YellowCards, int RedCards, int TotalPoints, int Code);
}
