using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Competitions;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class CompetitionTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static CompetitionMatch Match(int id, string round, DateTime kickoff, string status = "TIMED") =>
        new(id, round, round, kickoff, status, "Ajax", "PSV", null, null, null, null);

    [Fact]
    public void Rounds_go_by_matchday_and_then_knockout_date()
    {
        var picked = Rounds.Pick(
        [
            Match(1, "FINAL", Now.AddDays(90)),
            Match(2, "10", Now.AddDays(20)),
            Match(3, "9", Now.AddDays(3)),
            Match(4, "LAST_16", Now.AddDays(40)),
        ], null, Now);

        Assert.Equal(["9", "10", "LAST_16", "FINAL"], picked.Rounds.Select(r => r.Id));
        Assert.Equal("9", picked.Round);
        Assert.Equal(3, Assert.Single(picked.Matches).Id);
    }

    [Fact]
    public void Current_round_skips_postponed_matches_and_holds_one_being_played()
    {
        CompetitionMatch[] matches =
        [
            Match(1, "3", Now.AddDays(1), "POSTPONED"),
            Match(2, "8", Now.AddHours(-1), "IN_PLAY"),
            Match(3, "9", Now.AddDays(3)),
        ];

        Assert.Equal("8", Rounds.Pick(matches, null, Now).Round);
        Assert.Equal("3", Rounds.Pick(matches, "3", Now).Round);
    }

    [Fact]
    public void A_finished_season_shows_its_last_round_and_an_empty_one_nothing()
    {
        var finished = Rounds.Pick(
        [
            Match(1, "37", Now.AddDays(-20), "FINISHED"),
            Match(2, "38", Now.AddDays(-13), "FINISHED"),
        ], null, Now);
        Assert.Equal("38", finished.Round);

        var empty = Rounds.Pick([], null, Now);
        Assert.Null(empty.Round);
        Assert.Empty(empty.Rounds);
    }

    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task Client_reads_knockouts_and_keeps_shootout_goals_out_of_the_score()
    {
        const string json = """
        {"matches":[
          {"id":1,"utcDate":"2026-05-30T16:00:00Z","status":"FINISHED","stage":"FINAL","matchday":null,
           "homeTeam":{"name":"Paris Saint-Germain FC","shortName":"PSG"},
           "awayTeam":{"name":"Arsenal FC","shortName":"Arsenal"},
           "score":{"fullTime":{"home":5,"away":4},"penalties":{"home":4,"away":3}}},
          {"id":2,"utcDate":"2026-03-10T20:00:00Z","status":"TIMED","stage":"LAST_16","matchday":2,
           "homeTeam":{"name":"AFC Ajax"},"awayTeam":{"name":"PSV"},
           "score":{"fullTime":{"home":null,"away":null}}},
          {"id":3,"utcDate":"2026-04-08T20:00:00Z","status":"SCHEDULED","stage":"QUARTER_FINALS","matchday":1,
           "homeTeam":{"name":null},"awayTeam":{"name":null},
           "score":{"fullTime":{"home":null,"away":null}}}
        ]}
        """;
        var handler = new StubHandler(json);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/v4/") };

        var matches = await new FootballDataClient(http).GetCompetitionMatchesAsync("CL", default);

        Assert.Equal("/v4/competitions/CL/matches", Assert.Single(handler.Asked));
        Assert.Equal(2, matches.Count);
        Assert.Equal(("FINAL", "Final", "PSG", 1, 1, 4, 3), (matches[0].Round, matches[0].RoundName,
            matches[0].HomeTeam, matches[0].HomeScore, matches[0].AwayScore, matches[0].HomePenalties,
            matches[0].AwayPenalties));
        Assert.Equal(("LAST_16", "Round of 16", "AFC Ajax"),
            (matches[1].Round, matches[1].RoundName, matches[1].HomeTeam));
        Assert.Null(matches[1].HomeScore);
    }

    [Fact]
    public async Task Each_competition_is_cached_on_its_own()
    {
        var cache = new CompetitionCache<string>(TimeProvider.System, NullLogger<SnapshotCache<string>>.Instance);
        var asked = new List<string>();
        Task<IReadOnlyList<string>> Fetch(string code, CancellationToken ct)
        {
            asked.Add(code);
            return Task.FromResult<IReadOnlyList<string>>([code]);
        }

        await cache.GetAsync("PD", Fetch, default);
        var italy = await cache.GetAsync("SA", Fetch, default);
        await cache.GetAsync("PD", Fetch, default);

        Assert.Equal(["PD", "SA"], asked);
        Assert.Equal(["SA"], italy!.Rows);
    }

    [Fact]
    public void The_predicted_league_keeps_its_own_endpoints() =>
        Assert.DoesNotContain("PL", CompetitionList.Codes);
}
