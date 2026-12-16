using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Games;

namespace PremLeague.Tests;

public sealed class LastOneStandingTests : IDisposable
{
    private static readonly DateTime FirstKickoff = new(2026, 8, 22, 15, 0, 0, DateTimeKind.Utc);
    private const int League = 1;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly LeagueDbContext _db;
    private readonly Clock _clock = new() { Now = FirstKickoff.AddDays(-1) };
    private readonly LastOneStandingService _service;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    // Each week: Reds v Blues (Saturday), then Greens v Golds (Sunday)
    public LastOneStandingTests()
    {
        _connection.Open();
        _db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var league = new League { Id = League, Name = "Friends", JoinCode = "ABCDEFGH" };
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            _db.Users.Add(new AppUser { Id = name, DisplayName = name });
            league.Members.Add(new LeagueMember { UserId = name });
        }
        _db.Leagues.Add(league);

        for (var week = 1; week <= 6; week++)
        {
            _db.Matches.Add(Fixture(week * 10, week, "Reds", "Blues", Saturday(week)));
            _db.Matches.Add(Fixture(week * 10 + 1, week, "Greens", "Golds", Saturday(week).AddDays(1)));
        }
        _db.SaveChanges();
        _service = new LastOneStandingService(_db, _clock);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static DateTime Saturday(int week) => FirstKickoff.AddDays(7 * (week - 1));

    private static Match Fixture(int id, int week, string home, string away, DateTime kickoff) => new()
    {
        Id = id, Gameweek = week, KickoffUtc = kickoff, Status = "TIMED", HomeTeam = home, AwayTeam = away,
    };

    private async Task Picks(int week, params (string Player, string Team)[] picks)
    {
        _clock.Now = Saturday(week).AddDays(-1);
        foreach (var (player, team) in picks)
            Assert.Equal(PickSaveResult.Saved, await Pick(player, week, team));
    }

    private Task<PickSaveResult> Pick(string player, int week, string team) =>
        _service.PickAsync(League, player, week, team);

    /// <summary>Plays both matches of a week and moves the clock past them.</summary>
    private async Task Results(int week, (int, int) redsBlues, (int, int) greensGolds)
    {
        await Score(week * 10, redsBlues);
        await Score(week * 10 + 1, greensGolds);
        _clock.Now = Saturday(week).AddDays(3);
    }

    private async Task Score(int matchId, (int Home, int Away) score)
    {
        var match = await _db.Matches.SingleAsync(m => m.Id == matchId);
        (match.Status, match.HomeScore, match.AwayScore) = ("FINISHED", score.Home, score.Away);
        await _db.SaveChangesAsync();
    }

    private async Task<PlayerView> Player(string name) =>
        (await _service.ViewAsync(League, name)).Players.Single(p => p.Name == name);

    [Fact]
    public async Task Only_a_win_keeps_you_in_and_the_last_one_in_takes_the_round()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Blues"), ("Cat", "Greens"));
        await Results(1, redsBlues: (2, 0), greensGolds: (1, 1));

        Assert.Equal("Ann", (await _service.ViewAsync(League, "Ben")).LastWinner!.Name);
        Assert.Equal(1, (await Player("Ann")).RoundsWon);
    }

    [Fact]
    public async Task A_loser_and_a_missed_pick_are_out_while_the_round_goes_on()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Reds"), ("Cat", "Blues"));
        await Results(1, (2, 0), (0, 0));

        Assert.Equal(("out", 1), ((await Player("Cat")).Status, (await Player("Cat")).OutGameweek));
        _clock.Now = Saturday(2).AddDays(-1);
        Assert.Equal(PickSaveResult.Out, await Pick("Cat", 2, "Greens"));

        await Picks(2, ("Ann", "Greens"));
        await Results(2, (1, 0), (3, 0));

        Assert.Equal(1, (await Player("Ann")).RoundsWon);
        Assert.Equal(0, (await Player("Ben")).RoundsWon);
    }

    [Fact]
    public async Task No_team_twice_in_a_round_but_every_team_returns_in_the_next()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Reds"));
        await Results(1, (2, 0), (0, 0));

        _clock.Now = Saturday(2).AddDays(-1);
        Assert.Equal(PickSaveResult.TeamUsed, await Pick("Ann", 2, "Reds"));
        Assert.True((await _service.ViewAsync(League, "Ann")).Pick!.Options.Single(o => o.Team == "Reds").Used);

        await Picks(2, ("Ann", "Greens"), ("Ben", "Golds"));
        await Results(2, (0, 0), (1, 0));

        await Picks(3, ("Ann", "Reds"), ("Ben", "Reds"));
    }

    [Fact]
    public async Task If_everyone_left_goes_out_together_they_all_stay_in()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Greens"));
        await Results(1, (0, 1), (0, 0));

        var view = await _service.ViewAsync(League, "Ann");
        Assert.Equal(1, view.Round!.Number);
        Assert.Equal(["in", "in", "waiting"], view.Players.Select(p => p.Status));
        Assert.True(view.Pick!.Options.Single(o => o.Team == "Reds").Used);
    }

    [Fact]
    public async Task A_late_joiner_waits_for_the_next_round()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Reds"));
        await Results(1, (2, 0), (0, 0));

        _clock.Now = Saturday(2).AddDays(-1);
        Assert.Equal(PickSaveResult.Waiting, await Pick("Cat", 2, "Greens"));
        Assert.Equal("waiting", (await _service.ViewAsync(League, "Cat")).Pick!.Blocked);

        await Picks(2, ("Ann", "Greens"), ("Ben", "Golds"));
        await Results(2, (0, 0), (1, 0));

        await Picks(3, ("Cat", "Reds"));
    }

    [Fact]
    public async Task A_round_needs_two_players()
    {
        await Picks(1, ("Ann", "Reds"));
        await Results(1, (2, 0), (0, 0));

        var view = await _service.ViewAsync(League, "Ann");
        Assert.Null(view.Round);
        Assert.Null(view.LastWinner);
    }

    [Fact]
    public async Task Picks_close_at_the_first_kickoff_and_stay_private_until_then()
    {
        await Picks(1, ("Ann", "Greens"), ("Ben", "Golds"));
        Assert.All((await _service.ViewAsync(League, "Ben")).Players, p => Assert.Empty(p.Picks));
        Assert.Equal("Golds", (await _service.ViewAsync(League, "Ben")).Pick!.Team);

        // Greens play on Sunday, but the week locked with Saturday's match
        _clock.Now = Saturday(1);
        Assert.Equal(PickSaveResult.Closed, await Pick("Ann", 1, "Golds"));

        var ann = (await _service.ViewAsync(League, "Ben")).Players.Single(p => p.Name == "Ann");
        Assert.Equal(new PastPick(1, "Greens", "pending"), Assert.Single(ann.Picks));
    }

    [Fact]
    public async Task Nobody_is_put_out_until_the_whole_week_has_been_played()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Greens"));
        await Score(10, (0, 2));
        _clock.Now = Saturday(1).AddHours(3);

        Assert.Equal("in", (await Player("Ann")).Status);
    }

    [Theory]
    [InlineData("POSTPONED", 0)]
    [InlineData("TIMED", 30)] // rearranged for a month later
    public async Task A_postponed_pick_keeps_you_in_and_gives_the_team_back(string status, int daysLater)
    {
        await Picks(1, ("Ann", "Greens"), ("Ben", "Reds"), ("Cat", "Blues"));
        // Two more matches keep the postponed one from deciding what a normal date for the week is
        _db.Matches.Add(Fixture(12, 1, "Whites", "Blacks", Saturday(1)));
        var match = await _db.Matches.SingleAsync(m => m.Id == 11);
        (match.Status, match.KickoffUtc) = (status, match.KickoffUtc.AddDays(daysLater));
        await _db.SaveChangesAsync();
        await Score(10, (2, 0));
        await Score(12, (0, 0));
        _clock.Now = Saturday(1).AddDays(3);

        Assert.Equal("in", (await Player("Ann")).Status);
        Assert.Equal("void", (await Player("Ann")).Picks.Single().Result);
        var next = (await _service.ViewAsync(League, "Ann")).Pick!;
        Assert.False(next.Options.Single(o => o.Team == "Greens").Used);
    }

    [Fact]
    public async Task A_round_everyone_has_walked_away_from_is_dropped()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Reds"));
        await Results(1, (2, 0), (0, 0));
        for (var week = 2; week <= 4; week++)
            await Results(week, (1, 0), (1, 0));

        Assert.Null((await _service.ViewAsync(League, "Cat")).Round);
        await Picks(5, ("Cat", "Reds"));
    }

    [Fact]
    public async Task A_team_not_playing_is_refused()
    {
        Assert.Equal(PickSaveResult.UnknownTeam, await Pick("Ann", 1, "Purples"));
    }
}
