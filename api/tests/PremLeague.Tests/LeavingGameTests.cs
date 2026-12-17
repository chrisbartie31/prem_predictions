using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Games;
using PremLeague.Api.Leagues;
using static PremLeague.Api.Leagues.LeagueService;

namespace PremLeague.Tests;

/// <summary>What leaving a league, or deleting an account, does to the Last one standing game that stays behind.</summary>
public sealed class LeavingGameTests : IDisposable
{
    private static readonly DateTime FirstKickoff = new(2026, 8, 22, 15, 0, 0, DateTimeKind.Utc);
    private const int League = 1;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly LeagueDbContext _db;
    private readonly Clock _clock = new() { Now = FirstKickoff.AddDays(-1) };
    private readonly LastOneStandingService _game;
    private readonly LeagueService _leagues;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    public LeavingGameTests()
    {
        _connection.Open();
        _db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var league = new League { Id = League, Name = "Friends", JoinCode = "ABCDEFGH", OwnerId = "Ann" };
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
        _game = new LastOneStandingService(_db, _clock);
        _leagues = new LeagueService(_db, _clock);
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
            Assert.Equal(PickSaveResult.Saved, await _game.PickAsync(League, player, week, team));
    }

    private async Task Results(int week, (int, int) redsBlues, (int, int) greensGolds)
    {
        foreach (var (id, (home, away)) in new[] { (week * 10, redsBlues), (week * 10 + 1, greensGolds) })
        {
            var match = await _db.Matches.SingleAsync(m => m.Id == id);
            (match.Status, match.HomeScore, match.AwayScore) = ("FINISHED", home, away);
        }
        await _db.SaveChangesAsync();
        _clock.Now = Saturday(week).AddDays(3);
    }

    private async Task<PlayerView> Player(string name, string viewer = "Ann") =>
        (await _game.ViewAsync(League, viewer)).Players.Single(p => p.Name == name);

    // Week 1: Cat loses and is out; Ann and Ben win and go on.
    private async Task PlayWeekOne()
    {
        await Picks(1, ("Ann", "Reds"), ("Ben", "Greens"), ("Cat", "Blues"));
        await Results(1, (2, 0), (1, 0));
    }

    [Fact]
    public async Task A_player_who_leaves_mid_round_goes_out_and_the_last_one_left_wins()
    {
        await PlayWeekOne();
        await Picks(2, ("Ann", "Blues"), ("Ben", "Golds"));

        Assert.Equal(LeaveResult.Left, await _leagues.LeaveAsync(League, "Ben"));

        // Ben's pick for the open week is gone, so a win for it can't keep him in
        Assert.DoesNotContain(await _db.LastOneStandingPicks.AsNoTracking().ToListAsync(),
            p => p.UserId == "Ben" && p.Gameweek == 2);

        await Results(2, (0, 1), (0, 1));

        var view = await _game.ViewAsync(League, "Ann");
        Assert.Equal(["Ann", "Cat"], view.Players.Select(p => p.Name).Order());
        Assert.Equal("Ann", view.LastWinner!.Name);
        Assert.True(view.LastWinner.IsYou);
        Assert.Equal(1, (await Player("Ann")).RoundsWon);
    }

    [Fact]
    public async Task Picks_from_weeks_that_have_closed_stay_so_played_rounds_do_not_change()
    {
        await PlayWeekOne();
        await Picks(2, ("Ann", "Blues"), ("Ben", "Golds"));

        await _leagues.LeaveAsync(League, "Cat");

        Assert.Contains(await _db.LastOneStandingPicks.AsNoTracking().ToListAsync(), p => p is { UserId: "Cat", Gameweek: 1 });
        Assert.Equal("in", (await Player("Ann")).Status);
        Assert.Equal("in", (await Player("Ben")).Status);
        Assert.DoesNotContain((await _game.ViewAsync(League, "Ann")).Players, p => p.Name == "Cat");
    }

    [Fact]
    public async Task Leaving_and_rejoining_does_not_get_you_back_into_the_round()
    {
        await PlayWeekOne();
        Assert.Equal("out", (await Player("Cat")).Status);

        await _leagues.LeaveAsync(League, "Cat");
        await _leagues.JoinAsync("Cat", "ABCDEFGH");

        Assert.Equal("out", (await Player("Cat")).Status);
        _clock.Now = Saturday(2).AddDays(-1);
        Assert.Equal(PickSaveResult.Out, await _game.PickAsync(League, "Cat", 2, "Greens"));
    }

    [Fact]
    public async Task The_players_left_can_still_pick_and_play_after_someone_leaves()
    {
        await PlayWeekOne();
        await _leagues.LeaveAsync(League, "Ben");

        _clock.Now = Saturday(2).AddDays(-1);
        Assert.Equal(PickSaveResult.Saved, await _game.PickAsync(League, "Ann", 2, "Golds"));
        Assert.Equal("Golds", (await _game.ViewAsync(League, "Ann")).Pick!.Team);
    }
}
