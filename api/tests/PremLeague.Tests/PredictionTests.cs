using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Predictions;

namespace PremLeague.Tests;

public sealed class PredictionTests : IDisposable
{
    private static readonly DateTime Kickoff = new(2026, 12, 19, 15, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly LeagueDbContext _db;
    private readonly Clock _clock = new() { Now = Kickoff.AddDays(-1) };
    private readonly PredictionService _service;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    public PredictionTests()
    {
        _connection.Open();
        _db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.Users.Add(new AppUser { Id = "player" });
        _db.Matches.Add(new Match
        {
            Id = 1, Gameweek = 16, KickoffUtc = Kickoff, Status = "TIMED",
            HomeTeam = "Leeds United FC", AwayTeam = "Fulham FC",
        });
        _db.SaveChanges();
        _service = new PredictionService(_db, _clock);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Changing_a_prediction_before_kickoff_replaces_it()
    {
        Assert.Equal(SaveResult.Saved, await _service.SaveAsync("player", 1, 1, 0));
        Assert.Equal(SaveResult.Saved, await _service.SaveAsync("player", 1, 2, 2));

        var saved = Assert.Single(await _db.Predictions.ToListAsync());
        Assert.Equal((2, 2), (saved.HomeGoals, saved.AwayGoals));
    }

    [Theory]
    [InlineData(0)]   // exactly at kickoff
    [InlineData(45)]  // during the match
    public async Task A_late_change_is_rejected_and_the_old_score_stays(int minutesAfterKickoff)
    {
        await _service.SaveAsync("player", 1, 1, 0);
        _clock.Now = Kickoff.AddMinutes(minutesAfterKickoff);

        Assert.Equal(SaveResult.Locked, await _service.SaveAsync("player", 1, 3, 0));
        Assert.Equal(1, (await _db.Predictions.SingleAsync()).HomeGoals);
    }

    [Theory]
    [InlineData("IN_PLAY")]
    [InlineData("POSTPONED")]
    public async Task A_match_that_is_not_waiting_to_start_is_closed(string status)
    {
        (await _db.Matches.SingleAsync()).Status = status;
        await _db.SaveChangesAsync();

        Assert.Equal(SaveResult.Locked, await _service.SaveAsync("player", 1, 1, 0));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 21)]
    public async Task Impossible_scores_are_rejected(int home, int away) =>
        Assert.Equal(SaveResult.InvalidScore, await _service.SaveAsync("player", 1, home, away));

    [Fact]
    public async Task An_unknown_match_is_reported() =>
        Assert.Equal(SaveResult.MatchNotFound, await _service.SaveAsync("player", 999, 1, 0));
}
