using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Competitions;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class CompetitionPlayerTests
{
    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task Client_reads_scorers_into_the_players_shape_and_leaves_out_what_it_lacks()
    {
        const string json = """
        {"count":3,"scorers":[
          {"player":{"id":2,"name":"Lewandowski","firstName":"Robert","lastName":"Lewandowski","section":"Offence"},
           "team":{"id":81,"name":"FC Barcelona","shortName":"Barça"},"playedMatches":16,"goals":12,"assists":2,"penalties":5},
          {"player":{"id":1,"name":"Raphinha","firstName":"","lastName":"Raphinha","section":"Midfield"},
           "team":{"id":81,"name":"FC Barcelona","shortName":"Barça"},"playedMatches":16,"goals":12,"assists":6},
          {"player":{"id":3,"name":"Nobody","firstName":null,"lastName":null,"section":null},
           "team":{"id":9,"name":"Real Betis"},"playedMatches":10,"goals":3}
        ]}
        """;
        var handler = new StubHandler(json);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/v4/") };

        var players = await new FootballDataClient(http).GetCompetitionPlayersAsync("PD", default);

        Assert.Equal("/v4/competitions/PD/scorers?limit=500", Assert.Single(handler.Asked));
        // Level on goals: more assists first
        Assert.Equal(["Raphinha", "Lewandowski", "Nobody"], players.Select(p => p.Name));

        Assert.Equal(new CompetitionPlayer(1, "Raphinha", "Raphinha", "Barça", "FC Barcelona", "MID", null,
            null, null, 12, 6, null, null, null, null, null, null, null, null, 0, 16), players[0]);
        Assert.Equal("Robert Lewandowski", players[1].FullName);
        Assert.Equal(("FWD", 5), (players[1].Position, players[1].Penalties));
        // No first name, no position, no short name
        Assert.Equal(("Nobody", null, "Real Betis", 0), (players[2].FullName, players[2].Position, players[2].Team, players[2].Assists));
        Assert.All(players, p => Assert.Null(p.Photo));
    }

    [Fact]
    public void Premier_league_players_keep_every_stat_and_have_no_scorer_only_fields()
    {
        var player = new Player(1, "Haaland", "Erling Haaland", "Man City", "FWD", null,
            1339, 15, 13, 0, 11.51, 1.03, 4, 20, 0, 1, 0, 101);

        var row = CompetitionPlayer.From(player);

        Assert.Equal(("Haaland", "Man City", 1339, 11.51, 101), (row.Name, row.Team, row.Minutes, row.ExpectedGoals, row.FantasyPoints));
        Assert.Null(row.Penalties);
        Assert.Null(row.PlayedMatches);
    }

    [Fact]
    public async Task Each_competition_is_asked_once_until_the_copy_goes_stale()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var cache = new CompetitionPlayerCache(clock, NullLogger<SnapshotCache<CompetitionPlayer>>.Instance);
        var source = new CountingSource();

        await cache.GetAsync("PD", source, default);
        await cache.GetAsync("PD", source, default);
        await cache.GetAsync("SA", source, default);
        clock.Now += CompetitionPlayerCache.KeepFor - TimeSpan.FromMinutes(1);
        await cache.GetAsync("PD", source, default);
        Assert.Equal(["PD", "SA"], source.Asked);

        clock.Now += TimeSpan.FromMinutes(2);
        await cache.GetAsync("PD", source, default);
        Assert.Equal(["PD", "SA", "PD"], source.Asked);
        Assert.True(CompetitionPlayerCache.KeepFor >= TimeSpan.FromHours(3));
    }

    [Fact]
    public void Every_other_league_the_app_offers_is_a_known_competition() =>
        Assert.Equal(["BL1", "BSA", "CL", "DED", "ELC", "FL1", "PD", "PPL", "SA"], CompetitionList.Codes.Order());

    private sealed class CountingSource : ICompetitionPlayerSource
    {
        public readonly List<string> Asked = [];

        public Task<IReadOnlyList<CompetitionPlayer>> GetCompetitionPlayersAsync(string competition, CancellationToken ct)
        {
            Asked.Add(competition);
            return Task.FromResult<IReadOnlyList<CompetitionPlayer>>([]);
        }
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
