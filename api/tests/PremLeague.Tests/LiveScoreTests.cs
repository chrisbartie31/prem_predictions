using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Competitions;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Tests;

public sealed class LiveScoreTests
{
    private static readonly DateTime Kickoff = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);

    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Espn(string? board) : IEspnMatches
    {
        public int Boards;
        public string? Board = board;
        public Task<string?> GetScoreboardJsonAsync(string league, DateOnly day, CancellationToken ct)
        {
            Boards++;
            return Task.FromResult(day == DateOnly.FromDateTime(Kickoff) ? Board : null);
        }

        public Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct) =>
            Task.FromResult<string?>(null);
    }

    private static object Side(string homeAway, string name, int goals) =>
        new { homeAway, score = $"{goals}", team = new { displayName = name, shortDisplayName = name } };

    private static object Event(int id, string home, string away, string state, int homeGoals, int awayGoals) => new
    {
        id = $"{id}",
        date = "2026-12-20T15:00Z",
        status = new { type = new { name = "STATUS_X", state } },
        competitions = new[] { new { competitors = new[] { Side("home", home, homeGoals), Side("away", away, awayGoals) } } },
    };

    private static string Board(params object[] events) => JsonSerializer.Serialize(new { events });

    private static CompetitionMatch Match(string home, string away, string status = "TIMED") =>
        new(1, "1", "Matchday 1", Kickoff, status, home, away, null, null, null, null);

    private static LiveScores Live(Espn espn, Clock clock) => new(espn, clock, NullLogger<LiveScores>.Instance);

    [Fact]
    public async Task A_late_status_and_score_are_taken_from_espn()
    {
        var espn = new Espn(Board(Event(7, "Barcelona", "Sevilla", "in", 2, 1)));
        var source = Match("Barça", "Sevilla FC");
        var updated = await Live(espn, new Clock(Kickoff.AddMinutes(30))).ApplyAsync("PD", [source], default);

        Assert.Equal(("IN_PLAY", 2, 1), (updated[0].Status, updated[0].HomeScore!.Value, updated[0].AwayScore!.Value));
        Assert.Equal("TIMED", source.Status); // the cached copy is left alone
    }

    [Fact]
    public async Task One_matching_name_is_enough_only_when_one_match_fits()
    {
        var clock = new Clock(Kickoff.AddMinutes(30));
        var one = new Espn(Board(Event(7, "Atlético Madrid", "Real Betis", "in", 1, 0)));
        Assert.Equal("IN_PLAY", (await Live(one, clock).ApplyAsync("PD", [Match("Los Colchoneros", "Real Betis")], default))[0].Status);

        var two = new Espn(Board(Event(7, "Aaa", "Real Betis", "in", 1, 0), Event(8, "Bbb", "Real Betis", "in", 0, 0)));
        Assert.Equal("TIMED", (await Live(two, clock).ApplyAsync("PD", [Match("Ccc", "Real Betis")], default))[0].Status);
    }

    [Fact]
    public async Task Espn_is_only_asked_while_a_match_should_be_on()
    {
        var espn = new Espn(Board(Event(7, "Arsenal", "Chelsea", "in", 1, 0)));
        var clock = new Clock(Kickoff.AddMinutes(-1));
        var live = Live(espn, clock);
        await live.ApplyAsync("PL", [Match("Arsenal FC", "Chelsea FC")], default);
        clock.Now = Kickoff.AddHours(5);
        await live.ApplyAsync("PL", [Match("Arsenal FC", "Chelsea FC")], default);
        clock.Now = Kickoff.AddHours(1);
        await live.ApplyAsync("PL", [Match("Arsenal FC", "Chelsea FC", "FINISHED")], default);

        Assert.Equal(0, espn.Boards);
    }

    [Fact]
    public async Task A_league_day_is_read_at_most_every_half_minute_and_a_failure_changes_nothing()
    {
        var espn = new Espn(Board(Event(7, "Arsenal", "Chelsea", "in", 1, 0), Event(8, "Fulham", "Everton", "pre", 0, 0)));
        var clock = new Clock(Kickoff.AddMinutes(10));
        var live = Live(espn, clock);
        var matches = new[] { Match("Arsenal FC", "Chelsea FC"), Match("Fulham FC", "Everton FC") };

        var updated = await live.ApplyAsync("PL", matches, default);
        Assert.Equal(["IN_PLAY", "TIMED"], updated.Select(m => m.Status));
        Assert.Equal(1, espn.Boards);

        espn.Board = "not json";
        clock.Now += TimeSpan.FromSeconds(31);
        updated = await live.ApplyAsync("PL", matches, default);
        Assert.Equal("TIMED", updated[0].Status);
        Assert.Equal(3, espn.Boards); // the day again, then the day before in case it is filed there
    }

    [Fact]
    public async Task Fixtures_are_left_alone_until_a_kickoff_is_near()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        Task<DateTime> Next(DateTime now) => FixtureSyncService.NextImportAsync(db, now, default);
        var now = Kickoff.AddDays(-3);

        Assert.Equal(now + FixtureSyncService.IdleEvery, await Next(now));

        db.Matches.Add(new Match { Id = 1, Gameweek = 1, KickoffUtc = Kickoff, Status = "TIMED", HomeTeam = "A", AwayTeam = "B" });
        db.SaveChanges();
        Assert.Equal(now + FixtureSyncService.IdleEvery, await Next(now));
        Assert.Equal(Kickoff.AddMinutes(-15), await Next(Kickoff.AddHours(-1)));
        Assert.Equal(Kickoff.AddHours(1), await Next(Kickoff.AddHours(1))); // on, so every tick

        db.Matches.Single().Status = "FINISHED";
        db.SaveChanges();
        Assert.Equal(Kickoff.AddHours(2) + FixtureSyncService.IdleEvery, await Next(Kickoff.AddHours(2)));
    }
}
