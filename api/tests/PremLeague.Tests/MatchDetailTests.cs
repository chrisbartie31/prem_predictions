using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Tests;

public sealed class MatchDetailTests
{
    // football-data.org free tier: the scoreline and teams, but no goals, lineups or statistics
    private const string ThinMatch = """
    {"id":500,"utcDate":"2026-12-13T14:00:00Z","status":"FINISHED","competition":{"code":"PL"},
     "homeTeam":{"id":57,"name":"Arsenal FC","shortName":"Arsenal","tla":"ARS"},
     "awayTeam":{"id":1044,"name":"AFC Bournemouth","shortName":"Bournemouth","tla":"BOU"},
     "score":{"fullTime":{"home":4,"away":1}}}
    """;

    // football-data.org with everything a paid plan gives
    private const string RichMatch = """
    {"id":501,"utcDate":"2026-12-13T14:00:00Z","status":"FINISHED","competition":{"code":"PL"},
     "homeTeam":{"id":57,"name":"Arsenal FC","shortName":"Arsenal","formation":"4-3-3","coach":{"name":"M. Arteta"},
       "lineup":[{"name":"David Raya","position":"Goalkeeper","shirtNumber":1},{"name":"Bukayo Saka","position":"Right Winger","shirtNumber":7}],
       "bench":[{"name":"Kepa","position":"Goalkeeper","shirtNumber":13}],
       "statistics":{"ball_possession":54,"shots":13,"shots_on_goal":8,"corner_kicks":5,"fouls":6,"offsides":2,"yellow_cards":0,"red_cards":0,"saves":2}},
     "awayTeam":{"id":1044,"name":"AFC Bournemouth","shortName":"Bournemouth",
       "statistics":{"ball_possession":46,"shots":5,"shots_on_goal":2,"corner_kicks":2,"fouls":9,"offsides":1,"yellow_cards":1,"red_cards":0,"saves":4}},
     "score":{"fullTime":{"home":1,"away":1}},
     "goals":[
       {"minute":32,"type":"REGULAR","team":{"id":1044},"scorer":{"name":"James Hill"},"assist":{"name":"Justin Kluivert"}},
       {"minute":9,"type":"PENALTY","team":{"id":57},"scorer":{"name":"Kai Havertz"},"assist":null}],
     "bookings":[{"minute":90,"injuryTime":3,"team":{"id":1044},"player":{"name":"Ryan Christie"},"card":"YELLOW"}],
     "substitutions":[{"minute":64,"team":{"id":1044},"playerOut":{"name":"Justin Kluivert"},"playerIn":{"name":"Junior Kroupi"}}]}
    """;

    private const string Scoreboard = """
    {"events":[
      {"id":"900","date":"2026-12-13T14:00Z","competitions":[{"competitors":[
        {"homeAway":"home","team":{"id":"1","displayName":"Everton","shortDisplayName":"Everton"}},
        {"homeAway":"away","team":{"id":"2","displayName":"Brighton & Hove Albion","shortDisplayName":"Brighton"}}]}]},
      {"id":"901","date":"2026-12-13T14:00Z","competitions":[{"competitors":[
        {"homeAway":"home","team":{"id":"359","displayName":"Arsenal","shortDisplayName":"Arsenal"}},
        {"homeAway":"away","team":{"id":"349","displayName":"AFC Bournemouth","shortDisplayName":"Bournemouth"}}]}]}]}
    """;

    private const string Summary = """
    {"header":{"competitions":[{"competitors":[
        {"id":"359","homeAway":"home","team":{"id":"359"}},{"id":"349","homeAway":"away","team":{"id":"349"}}]}]},
     "boxscore":{"teams":[
       {"team":{"id":"359"},"statistics":[{"name":"possessionPct","displayValue":"53.9"},{"name":"totalShots","displayValue":"13"},
         {"name":"shotsOnTarget","displayValue":"8"},{"name":"wonCorners","displayValue":"5"},{"name":"foulsCommitted","displayValue":"6"},
         {"name":"offsides","displayValue":"2"},{"name":"yellowCards","displayValue":"0"},{"name":"redCards","displayValue":"0"},
         {"name":"totalPasses","displayValue":"500"},{"name":"accuratePasses","displayValue":"400"}]},
       {"team":{"id":"349"},"statistics":[{"name":"possessionPct","displayValue":"46.1"},{"name":"totalShots","displayValue":"5"},
         {"name":"shotsOnTarget","displayValue":"2"},{"name":"wonCorners","displayValue":"2"},{"name":"foulsCommitted","displayValue":"9"},
         {"name":"offsides","displayValue":"1"},{"name":"yellowCards","displayValue":"1"},{"name":"redCards","displayValue":"0"},
         {"name":"totalPasses","displayValue":"250"},{"name":"accuratePasses","displayValue":"150"}]}]},
     "rosters":[
       {"homeAway":"home","formation":"4-2-3-1","roster":[
         {"starter":false,"jersey":"23","position":{"displayName":"Substitute"},"formationPlace":"0","athlete":{"displayName":"Mikel Merino"}},
         {"starter":true,"jersey":"6","position":{"displayName":"Center Left Defender"},"formationPlace":"6","athlete":{"displayName":"Gabriel Magalhaes"}},
         {"starter":true,"jersey":"1","position":{"displayName":"Goalkeeper"},"formationPlace":"1","athlete":{"displayName":"David Raya"}}]},
       {"homeAway":"away","formation":"4-4-2","roster":[
         {"starter":true,"jersey":"1","position":{"displayName":"Goalkeeper"},"formationPlace":"1","athlete":{"displayName":"Djordje Petrovic"}}]}],
     "keyEvents":[
       {"type":{"type":"kickoff"},"clock":{"displayValue":""}},
       {"type":{"type":"goal---header"},"clock":{"displayValue":"32'"},"team":{"id":"349"},
        "participants":[{"athlete":{"displayName":"James Hill"}},{"athlete":{"displayName":"Justin Kluivert"}}]},
       {"type":{"type":"penalty---scored"},"clock":{"displayValue":"9'"},"team":{"id":"359"},"participants":[{"athlete":{"displayName":"Kai Havertz"}}]},
       {"type":{"type":"yellow-card"},"clock":{"displayValue":"90'+3'"},"team":{"id":"349"},"participants":[{"athlete":{"displayName":"Ryan Christie"}}]},
       {"type":{"type":"substitution"},"clock":{"displayValue":"64'"},"team":{"id":"349"},
        "participants":[{"athlete":{"displayName":"Junior Kroupi"}},{"athlete":{"displayName":"Justin Kluivert"}}]}]}
    """;

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeFootballData(string? json, bool fail = false) : IFootballDataMatches
    {
        public string? Json { get; set; } = json;
        public bool Fail { get; set; } = fail;
        public int Calls { get; private set; }

        public Task<string?> GetMatchJsonAsync(int id, CancellationToken ct)
        {
            Calls++;
            return Fail ? throw new MatchSourceUnavailableException("429") : Task.FromResult(Json);
        }
    }

    private sealed class FakeEspn(string? scoreboard, string? summary, string? dayWithMatch = null) : IEspnMatches
    {
        public List<string> Asked { get; } = [];

        // Like ESPN, only a single day is understood; with dayWithMatch set, other days are empty
        public Task<string?> GetScoreboardJsonAsync(string league, DateOnly day, CancellationToken ct)
        {
            Asked.Add($"scoreboard {league} {day:yyyyMMdd}");
            return Task.FromResult(dayWithMatch is null || dayWithMatch == $"{day:yyyyMMdd}" ? scoreboard : """{"events":[]}""");
        }

        public Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct)
        {
            Asked.Add($"summary {league} {eventId}");
            return Task.FromResult(summary);
        }
    }

    private static MatchDetailService Service(IFootballDataMatches fd, IEspnMatches espn, TimeProvider? clock = null) =>
        new(fd, espn, clock ?? new FakeClock(), NullLogger<MatchDetailService>.Instance);

    private const string EspnOnlySummary = """
        {"header":{"league":{"slug":"eng.3"},"competitions":[{"date":"2026-12-12T12:30Z",
           "status":{"type":{"name":"STATUS_FULL_TIME","state":"post"}},
           "competitors":[
             {"id":"2567","homeAway":"home","score":"2","team":{"id":"2567","displayName":"Burton Albion","shortDisplayName":"Burton"}},
             {"id":"1","homeAway":"away","score":"5","team":{"id":"1","displayName":"Reading","shortDisplayName":"Reading"}}]}]},
         "rosters":[{"homeAway":"home","formation":"3-4-2-1","roster":[{"starter":true,"jersey":"1","position":{"displayName":"Goalkeeper"},"formationPlace":"1","athlete":{"displayName":"A Keeper"}}]},
                    {"homeAway":"away","formation":"4-2-3-1","roster":[{"starter":true,"jersey":"1","position":{"displayName":"Goalkeeper"},"formationPlace":"1","athlete":{"displayName":"B Keeper"}}]}],
         "keyEvents":[{"type":{"type":"goal"},"clock":{"displayValue":"3'"},"team":{"id":"2567"},"participants":[{"athlete":{"displayName":"Scorer One"}}]}],
         "boxscore":{"teams":[]}}
        """;

    [Fact]
    public async Task An_espn_competition_match_is_read_from_espn_alone_and_its_league_comes_from_the_summary()
    {
        var espn = new FakeEspn(null, EspnOnlySummary);
        var fd = new FakeFootballData(null, fail: true);
        var service = Service(fd, espn);

        var d = (await service.GetAsync(1_401_880_705, default)).Detail!;

        Assert.Equal(0, fd.Calls);
        Assert.Contains("401880705", Assert.Single(espn.Asked));
        Assert.Equal((1_401_880_705, "L1", "FINISHED", "Burton", "Reading", 2, 5),
            (d.Id, d.Competition, d.Status, d.HomeTeam, d.AwayTeam, d.HomeScore, d.AwayScore));
        Assert.Equal(["espn"], d.Sources);
        Assert.Equal("3-4-2-1", d.Lineups!.Home!.Formation);
        Assert.Equal("Scorer One", Assert.Single(d.Events!).Player);
        Assert.Null(d.Stats);
    }

    [Fact]
    public async Task An_espn_id_for_a_league_we_dont_serve_is_not_found()
    {
        var other = EspnOnlySummary.Replace("eng.3", "eng.1");
        var result = await Service(new FakeFootballData(null, fail: true), new FakeEspn(null, other)).GetAsync(1_401_880_705, default);
        Assert.Equal(DetailOutcome.NotFound, result.Outcome);
    }

    [Fact]
    public async Task Football_data_with_everything_needs_no_espn_and_events_come_in_time_order()
    {
        var espn = new FakeEspn(Scoreboard, Summary);
        var result = await Service(new FakeFootballData(RichMatch), espn).GetAsync(501, default);

        var d = result.Detail!;
        Assert.Empty(espn.Asked);
        Assert.Equal(["football-data.org"], d.Sources);
        Assert.Equal(["penaltyGoal", "goal", "substitution", "yellowCard"], d.Events!.Select(e => e.Type));
        Assert.Equal(["home", "away", "away", "away"], d.Events!.Select(e => e.Side));
        Assert.Equal("Justin Kluivert", d.Events![1].Assist);
        Assert.Equal("Justin Kluivert", d.Events![2].PlayerOff);
        Assert.Equal("90'+3'", d.Events![3].Clock);
        Assert.Equal(3, d.Events![3].Extra);

        Assert.Equal("4-3-3", d.Lineups!.Home!.Formation);
        Assert.Equal(["GK", "FW"], d.Lineups.Home.Starters.Select(p => p.Position));
        Assert.Null(d.Lineups.Away);
        Assert.Equal(54, d.Stats!.Single(s => s.Key == "possession").Home);
        Assert.Equal(4, d.Stats!.Single(s => s.Key == "saves").Away);
    }

    [Fact]
    public async Task What_the_free_tier_leaves_out_comes_from_espn_matched_by_date_and_team_names()
    {
        var espn = new FakeEspn(Scoreboard, Summary);
        var d = (await Service(new FakeFootballData(ThinMatch), espn).GetAsync(500, default)).Detail!;

        Assert.Equal(["scoreboard eng.1 20261213", "summary eng.1 901"], espn.Asked);
        Assert.Equal(["football-data.org", "espn"], d.Sources);
        Assert.Equal("Arsenal FC", d.HomeTeam);

        Assert.Equal(["penaltyGoal", "goal", "substitution", "yellowCard"], d.Events!.Select(e => e.Type));
        Assert.Equal(["home", "away", "away", "away"], d.Events!.Select(e => e.Side));
        Assert.Equal("Justin Kluivert", d.Events![1].Assist);

        // Goalkeeper first, substitutes apart, positions grouped
        Assert.Equal(["David Raya", "Gabriel Magalhaes"], d.Lineups!.Home!.Starters.Select(p => p.Name));
        Assert.Equal(["GK", "DF"], d.Lineups.Home.Starters.Select(p => p.Position));
        Assert.Equal("Mikel Merino", Assert.Single(d.Lineups.Home.Substitutes).Name);
        Assert.Equal(23, d.Lineups.Home.Substitutes[0].ShirtNumber);
        Assert.Equal("4-4-2", d.Lineups.Away!.Formation);

        Assert.Equal(53.9, d.Stats!.Single(s => s.Key == "possession").Home);
        Assert.Equal(2, d.Stats!.Single(s => s.Key == "shotsOnTarget").Away);
        var accuracy = d.Stats!.Single(s => s.Key == "passAccuracy");
        Assert.Equal((80, 60), (accuracy.Home, accuracy.Away));
    }

    // Real shape: football-data.org says "Fulham FC" and "Brentford FC", ESPN "Fulham" and "Brentford"
    private const string FulhamBrentford = """
    {"id":560691,"utcDate":"2026-12-12T15:00:00Z","status":"FINISHED","competition":{"code":"PL"},
     "homeTeam":{"id":63,"name":"Fulham FC","shortName":"Fulham","tla":"FUL"},
     "awayTeam":{"id":402,"name":"Brentford FC","shortName":"Brentford","tla":"BRE"},
     "score":{"fullTime":{"home":0,"away":2}}}
    """;

    private const string RealScoreboard = """
    {"events":[
      {"id":"401879206","date":"2026-12-12T15:00Z","competitions":[{"competitors":[
        {"id":"370","homeAway":"home","team":{"id":"370","displayName":"Fulham","shortDisplayName":"Fulham","name":"Fulham","location":"Fulham"}},
        {"id":"337","homeAway":"away","team":{"id":"337","displayName":"Brentford","shortDisplayName":"Brentford","name":"Brentford","location":"Brentford"}}]}]}]}
    """;

    [Fact]
    public async Task Fulham_v_Brentford_is_found_on_its_own_day_with_one_single_day_request()
    {
        var espn = new FakeEspn(RealScoreboard, Summary.Replace("\"359\"", "\"370\"").Replace("\"349\"", "\"337\""), "20261212");
        var d = (await Service(new FakeFootballData(FulhamBrentford), espn).GetAsync(560691, default)).Detail!;

        Assert.Equal(["scoreboard eng.1 20261212", "summary eng.1 401879206"], espn.Asked);
        Assert.Equal(["football-data.org", "espn"], d.Sources);
        Assert.NotNull(d.Events);
        Assert.NotNull(d.Lineups);
        Assert.NotNull(d.Stats);
    }

    [Fact]
    public async Task A_match_listed_on_the_next_day_in_espn_is_still_found()
    {
        var espn = new FakeEspn(RealScoreboard, Summary.Replace("\"359\"", "\"370\"").Replace("\"349\"", "\"337\""), "20261213");
        var d = (await Service(new FakeFootballData(FulhamBrentford), espn).GetAsync(560691, default)).Detail!;

        Assert.Equal(["scoreboard eng.1 20261212", "scoreboard eng.1 20261211", "scoreboard eng.1 20261213", "summary eng.1 401879206"], espn.Asked);
        Assert.Contains("espn", d.Sources);
    }

    [Fact]
    public async Task A_match_espn_does_not_know_still_returns_what_football_data_had()
    {
        var espn = new FakeEspn("""{"events":[]}""", null);
        var result = await Service(new FakeFootballData(ThinMatch), espn).GetAsync(500, default);

        Assert.Equal(DetailOutcome.Found, result.Outcome);
        Assert.Equal(["football-data.org"], result.Detail!.Sources);
        Assert.Null(result.Detail.Events);
        Assert.Null(result.Detail.Lineups);
        Assert.Null(result.Detail.Stats);
        Assert.Equal(4, result.Detail.HomeScore);
    }

    [Fact]
    public async Task An_espn_failure_never_fails_the_call()
    {
        var espn = new ThrowingEspn();
        var result = await Service(new FakeFootballData(ThinMatch), espn).GetAsync(500, default);
        Assert.Equal(DetailOutcome.Found, result.Outcome);
    }

    private sealed class ThrowingEspn : IEspnMatches
    {
        public Task<string?> GetScoreboardJsonAsync(string league, DateOnly day, CancellationToken ct) =>
            throw new HttpRequestException("down");
        public Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct) =>
            throw new HttpRequestException("down");
    }

    [Fact]
    public async Task An_unknown_match_is_not_found_and_an_unreachable_source_is_unavailable()
    {
        Assert.Equal(DetailOutcome.NotFound,
            (await Service(new FakeFootballData(null), new FakeEspn(null, null)).GetAsync(1, default)).Outcome);
        Assert.Equal(DetailOutcome.Unavailable,
            (await Service(new FakeFootballData(null, fail: true), new FakeEspn(null, null)).GetAsync(1, default)).Outcome);
    }

    [Fact]
    public async Task Finished_matches_are_kept_for_hours_and_live_ones_briefly()
    {
        var clock = new FakeClock();
        var fd = new FakeFootballData(RichMatch);
        var service = Service(fd, new FakeEspn(null, null), clock);

        await service.GetAsync(501, default);
        clock.Now += TimeSpan.FromHours(5);
        await service.GetAsync(501, default);
        Assert.Equal(1, fd.Calls);
        clock.Now += TimeSpan.FromHours(2);
        await service.GetAsync(501, default);
        Assert.Equal(2, fd.Calls);

        fd.Json = RichMatch.Replace("FINISHED", "IN_PLAY");
        clock.Now += TimeSpan.FromHours(7);
        await service.GetAsync(501, default); // fetched, now live
        await service.GetAsync(501, default);
        Assert.Equal(3, fd.Calls);
        clock.Now += TimeSpan.FromSeconds(61);
        await service.GetAsync(501, default);
        Assert.Equal(4, fd.Calls);
    }

    [Fact]
    public async Task When_football_data_fails_the_last_good_copy_is_served()
    {
        var clock = new FakeClock();
        var fd = new FakeFootballData(RichMatch.Replace("FINISHED", "IN_PLAY"));
        var service = Service(fd, new FakeEspn(null, null), clock);

        await service.GetAsync(501, default);
        fd.Fail = true;
        clock.Now += TimeSpan.FromMinutes(2);

        var result = await service.GetAsync(501, default);
        Assert.Equal(DetailOutcome.Found, result.Outcome);
        Assert.Equal(501, result.Detail!.Id);
    }

    [Fact]
    public async Task Lineups_are_looked_for_shortly_before_kickoff()
    {
        var kickoff = new DateTimeOffset(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);
        var fd = new FakeFootballData(ThinMatch.Replace("FINISHED", "TIMED"));
        var espn = new FakeEspn(Scoreboard, Summary);

        var early = await Service(fd, espn, new FakeClock { Now = kickoff.AddHours(-5) }).GetAsync(500, default);
        Assert.Null(early.Detail!.Lineups);

        var due = await Service(fd, espn, new FakeClock { Now = kickoff.AddMinutes(-50) }).GetAsync(500, default);
        Assert.NotNull(due.Detail!.Lineups);
        Assert.Null(due.Detail.Events);
        Assert.Null(due.Detail.Stats);
        Assert.Equal("TIMED", due.Detail.Status);
    }

    [Theory]
    [InlineData("Brighton & Hove Albion FC", "Brighton & Hove Albion", true)]
    [InlineData("Wolverhampton Wanderers FC", "Wolves", true)]
    [InlineData("FC Bayern München", "Bayern Munich", true)]
    [InlineData("Club Atlético de Madrid", "Atlético Madrid", true)]
    [InlineData("Man City", "Manchester City", true)]
    [InlineData("Manchester City FC", "Manchester United", false)]
    [InlineData("Real Madrid CF", "Atlético Madrid", false)]
    public void Team_names_match_across_services(string a, string b, bool same) =>
        Assert.Equal(same, TeamNames.Same(a, b));

    [Fact]
    public void The_rate_gate_allows_a_few_requests_a_minute()
    {
        var clock = new FakeClock();
        var gate = new RateGate(clock, limit: 2);

        Assert.True(gate.TryTake());
        Assert.True(gate.TryTake());
        Assert.False(gate.TryTake());
        clock.Now += TimeSpan.FromSeconds(61);
        Assert.True(gate.TryTake());
    }
}
