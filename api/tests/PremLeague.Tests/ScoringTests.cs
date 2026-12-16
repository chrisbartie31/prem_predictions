using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Predictions;

namespace PremLeague.Tests;

public sealed class ScoringTests
{
    private static Match Result(int id, int? home, int? away, string status = "FINISHED", int gameweek = 16) => new()
    {
        Id = id, Gameweek = gameweek, KickoffUtc = DateTime.UnixEpoch, Status = status,
        HomeTeam = "Home", AwayTeam = "Away", HomeScore = home, AwayScore = away,
    };

    private static Prediction Pick(string user, int match, int home, int away) =>
        new() { UserId = user, MatchId = match, HomeGoals = home, AwayGoals = away };

    [Theory]
    [InlineData(2, 1, 2, 1, 3)]  // exact
    [InlineData(1, 0, 3, 1, 1)]  // right winner
    [InlineData(0, 2, 1, 3, 1)]  // right away winner
    [InlineData(1, 1, 2, 2, 1)]  // right draw
    [InlineData(2, 1, 1, 2, 0)]  // wrong way round
    [InlineData(1, 1, 1, 0, 0)]  // predicted a draw, wasn't one
    public void Points_follow_the_rules(int home, int away, int actualHome, int actualAway, int expected) =>
        Assert.Equal(expected, Scoring.Points(Pick("a", 1, home, away), Result(1, actualHome, actualAway)));

    [Theory]
    [InlineData("IN_PLAY")]
    [InlineData("TIMED")]
    public void Nothing_is_scored_before_full_time(string status) =>
        Assert.Null(Scoring.Points(Pick("a", 1, 1, 0), Result(1, 1, 0, status)));

    [Fact]
    public async Task Leaderboard_ranks_players_shares_ties_and_filters_by_gameweek()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        using var db = new LeagueDbContext(
            new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();

        foreach (var name in new[] { "Ann", "Ben", "Cat" })
            db.Users.Add(new AppUser { Id = name, DisplayName = name });
        db.Users.Add(new AppUser { Id = "unnamed" });
        db.Matches.AddRange(Result(1, 2, 0), Result(2, 1, 1, gameweek: 17));
        db.Predictions.AddRange(
            Pick("Ann", 1, 1, 0),                          // 1
            Pick("Ben", 1, 2, 0), Pick("Ben", 2, 0, 0),    // 3 + 1
            Pick("Cat", 2, 2, 2));                         // 1
        await db.SaveChangesAsync();

        var season = await Leaderboard.BuildAsync(db, "Cat");
        Assert.Equal(new[] { "Ben", "Ann", "Cat" }, season.Select(r => r.Name));
        Assert.Equal(new[] { 1, 2, 2 }, season.Select(r => r.Position));
        Assert.Equal((4, 1, 2), (season[0].Points, season[0].Exact, season[0].Played));
        Assert.True(season[2].IsYou);

        var week17 = await Leaderboard.BuildAsync(db, "Cat", 17);
        Assert.Equal(new[] { 1, 1, 0 }, week17.Select(r => r.Points));
    }
}
