using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class FixtureTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly LeagueDbContext _db;
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    public FixtureTests()
    {
        _connection.Open();
        _db = new LeagueDbContext(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static Match Fixture(int id, int gameweek, DateTime kickoff, string status = "TIMED", int? home = null) => new()
    {
        Id = id, Gameweek = gameweek, KickoffUtc = kickoff, Status = status,
        HomeTeam = "Arsenal FC", AwayTeam = "Chelsea FC", HomeScore = home, AwayScore = home,
    };

    private sealed class FakeSource(params Match[] matches) : IFixtureSource
    {
        public Task<IReadOnlyList<Match>> GetSeasonAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Match>>(matches);

        public Task<IReadOnlyList<Match>> GetSeasonAsync(int season, CancellationToken ct) => GetSeasonAsync(ct);
    }

    [Fact]
    public async Task Importing_again_updates_the_score_without_duplicating()
    {
        await new FixtureImporter(new FakeSource(Fixture(1, 16, Now)), _db).ImportAsync(default);
        await new FixtureImporter(new FakeSource(Fixture(1, 16, Now, "FINISHED", 2)), _db).ImportAsync(default);

        var match = Assert.Single(await _db.Matches.ToListAsync());
        Assert.Equal("FINISHED", match.Status);
        Assert.Equal(2, match.HomeScore);
    }

    // Imports each version of match 1 in turn and returns what ends up stored
    private async Task<Match> ImportInTurnAsync(params Match[] versions)
    {
        foreach (var version in versions)
        {
            await new FixtureImporter(new FakeSource(version), _db).ImportAsync(default);
            _db.ChangeTracker.Clear();
        }

        return Assert.Single(await _db.Matches.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData("TIMED", null)]
    [InlineData("SCHEDULED", null)]
    [InlineData("IN_PLAY", 1)]
    [InlineData("PAUSED", 1)]
    [InlineData("FINISHED", null)]
    [InlineData("AWARDED", null)]
    public async Task An_older_copy_does_not_wipe_a_result(string status, int? score)
    {
        var match = await ImportInTurnAsync(Fixture(1, 16, Now, "FINISHED", 2), Fixture(1, 16, Now, status, score));

        Assert.Equal(("FINISHED", 2, 2), (match.Status, match.HomeScore, match.AwayScore));
    }

    [Fact]
    public async Task A_finished_match_still_waiting_for_its_score_does_not_go_back_to_unplayed()
    {
        var match = await ImportInTurnAsync(Fixture(1, 16, Now, "FINISHED"), Fixture(1, 16, Now));

        Assert.Equal("FINISHED", match.Status);
    }

    [Theory]
    [InlineData("FINISHED", 3)] // a corrected score
    [InlineData("AWARDED", 3)]
    [InlineData("POSTPONED", null)]
    [InlineData("CANCELLED", null)]
    public async Task A_correction_to_a_finished_match_applies(string status, int? score)
    {
        var match = await ImportInTurnAsync(Fixture(1, 16, Now, "FINISHED", 2), Fixture(1, 16, Now, status, score));

        Assert.Equal((status, score, score), (match.Status, match.HomeScore, match.AwayScore));
    }

    [Fact]
    public async Task A_finished_match_given_a_later_date_is_to_be_played_again()
    {
        var match = await ImportInTurnAsync(
            Fixture(1, 16, Now, "FINISHED", 2), Fixture(1, 20, Now.AddDays(30)));

        Assert.Equal(("TIMED", 20, Now.AddDays(30)), (match.Status, match.Gameweek, match.KickoffUtc));
        Assert.Null(match.HomeScore);
    }

    [Fact]
    public async Task An_unfinished_match_takes_whatever_the_source_says()
    {
        var match = await ImportInTurnAsync(Fixture(1, 16, Now, "IN_PLAY", 1), Fixture(1, 16, Now.AddHours(2)));

        Assert.Equal(("TIMED", Now.AddHours(2)), (match.Status, match.KickoffUtc));
        Assert.Null(match.HomeScore);
    }

    [Fact]
    public async Task Current_gameweek_is_the_next_one_to_be_played()
    {
        _db.Matches.AddRange(
            Fixture(1, 10, Now.AddDays(2), "POSTPONED"),
            Fixture(2, 16, Now.AddDays(-3), "FINISHED", 1),
            Fixture(3, 17, Now.AddDays(3)));
        await _db.SaveChangesAsync();

        Assert.Equal(17, await Gameweeks.CurrentAsync(_db, Now));
    }

    [Fact]
    public async Task Current_gameweek_stays_on_a_match_in_progress()
    {
        _db.Matches.AddRange(Fixture(1, 16, Now.AddHours(-1), "IN_PLAY"), Fixture(2, 17, Now.AddDays(3)));
        await _db.SaveChangesAsync();

        Assert.Equal(16, await Gameweeks.CurrentAsync(_db, Now));
    }

    [Fact]
    public async Task Current_gameweek_is_the_last_one_after_the_season_and_null_when_empty()
    {
        Assert.Null(await Gameweeks.CurrentAsync(_db, Now));

        _db.Matches.Add(Fixture(1, 38, Now.AddDays(-30), "FINISHED", 0));
        await _db.SaveChangesAsync();

        Assert.Equal(38, await Gameweeks.CurrentAsync(_db, Now));
    }

    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    [Fact]
    public async Task Client_reads_the_api_shape_and_skips_undecided_fixtures()
    {
        const string json = """
        {"matches":[
          {"id":1,"utcDate":"2026-12-19T15:00:00Z","status":"TIMED","matchday":17,
           "homeTeam":{"name":"Arsenal FC"},"awayTeam":{"name":"Chelsea FC"},
           "score":{"fullTime":{"home":null,"away":null}}},
          {"id":2,"utcDate":"2027-05-01T15:00:00Z","status":"SCHEDULED","matchday":null,
           "homeTeam":{"name":null},"awayTeam":{"name":null},
           "score":{"fullTime":{"home":null,"away":null}}}
        ]}
        """;
        var http = new HttpClient(new StubHandler(json)) { BaseAddress = new Uri("https://example.test/") };

        var match = Assert.Single(await new FootballDataClient(http).GetSeasonAsync(default));

        Assert.Equal(17, match.Gameweek);
        Assert.Equal(new DateTime(2026, 12, 19, 15, 0, 0, DateTimeKind.Utc), match.KickoffUtc);
        Assert.Null(match.HomeScore);
    }
}
