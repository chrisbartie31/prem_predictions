using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Leagues;
using PremLeague.Api.Predictions;
using static PremLeague.Api.Leagues.LeagueService;

namespace PremLeague.Tests;

public sealed class LeagueTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly LeagueDbContext _db;
    private readonly LeagueService _service;

    public LeagueTests()
    {
        _connection.Open();
        _db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
            _db.Users.Add(new AppUser { Id = name, DisplayName = name });
        _db.SaveChanges();
        _service = new LeagueService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task A_friend_can_join_with_the_code_however_it_is_typed()
    {
        var league = await _service.CreateAsync("Ann", "Work");

        var typed = $"  {league!.JoinCode.ToLowerInvariant()} ";
        Assert.Equal((JoinResult.Joined, league.Id), await _service.JoinAsync("Ben", typed));
        Assert.Equal((JoinResult.Joined, league.Id), await _service.JoinAsync("Ben", typed));

        var mine = Assert.Single(await _service.ForPlayerAsync("Ben"));
        Assert.Equal(2, mine.Members);
        Assert.Empty(await _service.ForPlayerAsync("Cat"));
    }

    [Fact]
    public async Task A_wrong_code_joins_nothing()
    {
        await _service.CreateAsync("Ann", "Work");

        Assert.Equal(JoinResult.NotFound, (await _service.JoinAsync("Ben", "NOPE")).Result);
        Assert.Empty(await _service.ForPlayerAsync("Ben"));
    }

    [Fact]
    public async Task A_league_table_lists_only_its_members()
    {
        var league = await _service.CreateAsync("Ann", "Work");
        await _service.JoinAsync("Ben", league!.JoinCode);

        var table = await Leaderboard.BuildAsync(_db, "Ann", leagueId: league.Id);

        Assert.Equal(new[] { "Ann", "Ben" }, table.Select(r => r.Name));
    }

    [Fact]
    public async Task The_league_is_deleted_when_the_last_member_leaves()
    {
        var league = await _service.CreateAsync("Ann", "Work");
        await _service.JoinAsync("Ben", league!.JoinCode);

        Assert.Equal(LeaveResult.Left, await _service.LeaveAsync(league.Id, "Ben"));
        Assert.Single(await _db.Leagues.AsNoTracking().ToListAsync());

        Assert.Equal(LeaveResult.LeagueDeleted, await _service.LeaveAsync(league.Id, "Ann"));
        Assert.Empty(await _db.Leagues.AsNoTracking().ToListAsync());
        Assert.Equal(LeaveResult.NotMember, await _service.LeaveAsync(league.Id, "Ann"));
    }

    [Fact]
    public async Task The_owner_cannot_leave_while_others_are_in()
    {
        var league = await _service.CreateAsync("Ann", "Work");
        await _service.JoinAsync("Ben", league!.JoinCode);

        Assert.Equal(LeaveResult.OwnerMustStay, await _service.LeaveAsync(league.Id, "Ann"));
        Assert.Equal(2, Assert.Single(await _service.ForPlayerAsync("Ann")).Members);
    }

    [Fact]
    public async Task Only_the_owner_can_delete_a_league_and_everything_in_it()
    {
        var league = await _service.CreateAsync("Ann", "Work");
        await _service.JoinAsync("Ben", league!.JoinCode);
        _db.LastOneStandingPicks.Add(new LastOneStandingPick { LeagueId = league.Id, UserId = "Ben", Gameweek = 1, Team = "Reds" });
        await _db.SaveChangesAsync();

        Assert.Equal(DeleteResult.NotOwner, await _service.DeleteAsync(league.Id, "Ben"));
        Assert.Equal(DeleteResult.NotFound, await _service.DeleteAsync(league.Id, "Cat"));
        Assert.Single(await _db.Leagues.AsNoTracking().ToListAsync());

        Assert.Equal(DeleteResult.Deleted, await _service.DeleteAsync(league.Id, "Ann"));
        Assert.Empty(await _db.Leagues.AsNoTracking().ToListAsync());
        Assert.Empty(await _db.LeagueMembers.AsNoTracking().ToListAsync());
        Assert.Empty(await _db.LastOneStandingPicks.AsNoTracking().ToListAsync());
        Assert.Equal(DeleteResult.NotFound, await _service.DeleteAsync(league.Id, "Ann"));
    }

    [Fact]
    public async Task A_player_cannot_be_in_unlimited_leagues()
    {
        for (var i = 0; i < MaxPerPlayer; i++)
            Assert.NotNull(await _service.CreateAsync("Ann", $"League {i}"));

        Assert.Null(await _service.CreateAsync("Ann", "One more"));

        var other = await _service.CreateAsync("Ben", "Ben's");
        Assert.Equal(JoinResult.TooMany, (await _service.JoinAsync("Ann", other!.JoinCode)).Result);
    }
}
