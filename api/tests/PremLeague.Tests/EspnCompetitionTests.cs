using PremLeague.Api.Competitions;
using PremLeague.Api.Competitions.Espn;

namespace PremLeague.Tests;

public sealed class EspnCompetitionTests
{
    private static readonly Round R = new("3", "12–14 Dec");

    private const string Calendar = """
        {"leagues":[{"calendar":["2026-12-05T07:00Z","2026-12-12T07:00Z","2026-12-13T07:00Z","2026-12-19T07:00Z","2026-12-19T07:00Z","2026-12-30T07:00Z"]}],"events":[]}
        """;

    private static string Day(params (string id, string date, string state, string name, string home, string away, string hs, string aw)[] events) =>
        "{\"events\":[" + string.Join(",", events.Select(e => $$$"""
        {"id":"{{{e.id}}}","date":"{{{e.date}}}","status":{"type":{"name":"{{{e.name}}}","state":"{{{e.state}}}"}},
         "competitions":[{"competitors":[
           {"homeAway":"home","score":"{{{e.hs}}}","team":{"displayName":"{{{e.home}}} FC","shortDisplayName":"{{{e.home}}}"}},
           {"homeAway":"away","score":"{{{e.aw}}}","team":{"displayName":"{{{e.away}}} FC","shortDisplayName":"{{{e.away}}}"}}]}]}
        """)) + "]}";

    [Fact]
    public void Calendar_days_become_numbered_monday_to_sunday_rounds()
    {
        var dates = EspnCompetitionParser.ParseCalendar(Calendar);
        Assert.Equal(4 + 1, dates.Count);

        var weeks = EspnCompetitionService.Weeks(dates);
        Assert.Equal(["1", "2", "3", "4"], weeks.Select(w => w.Round.Id));
        Assert.Equal(4, weeks.Count);
        Assert.Equal("5 Dec", weeks[0].Round.Name);
        Assert.Equal("12–13 Dec", weeks[1].Round.Name);
        Assert.Equal("30 Dec", weeks[3].Round.Name);
        Assert.Equal("30 Nov – 2 Dec", EspnCompetitionService.Describe(new(2026, 11, 30), new(2026, 12, 2)));
    }

    [Fact]
    public void A_day_maps_status_scores_and_an_id_that_cant_clash_with_football_data()
    {
        var matches = EspnCompetitionParser.ParseDay(Day(
            ("401880705", "2026-12-12T12:30Z", "post", "STATUS_FULL_TIME", "Burton Albion", "Reading", "2", "1"),
            ("401880706", "2026-12-12T15:00Z", "in", "STATUS_SECOND_HALF", "Stockport", "Luton", "0", "0"),
            ("401880707", "2026-12-13T15:00Z", "pre", "STATUS_SCHEDULED", "Wigan", "Bolton", "0", "0"),
            ("401880708", "2026-12-13T15:00Z", "pre", "STATUS_POSTPONED", "Leyton", "Wrexham", "0", "0"),
            ("401880709", "2026-12-13T15:00Z", "in", "STATUS_HALFTIME", "Bristol", "Barnsley", "1", "1")), R);

        Assert.Equal(1_401_880_705, matches[0].Id);
        Assert.All(matches, m => Assert.True(m.Id > 1_000_000_000));
        Assert.Equal(("3", "12–14 Dec", "FINISHED", "Burton Albion", "Reading", 2, 1),
            (matches[0].Round, matches[0].RoundName, matches[0].Status, matches[0].HomeTeam, matches[0].AwayTeam,
                matches[0].HomeScore, matches[0].AwayScore));
        Assert.Equal(new DateTime(2026, 12, 12, 12, 30, 0, DateTimeKind.Utc), matches[0].KickoffUtc);
        Assert.Equal(["FINISHED", "IN_PLAY", "TIMED", "POSTPONED", "PAUSED"], matches.Select(m => m.Status));
        // Matches yet to be played have no score, not 0-0
        Assert.Null(matches[2].HomeScore);
        Assert.Null(matches[3].AwayScore);
        Assert.Equal(0, matches[1].HomeScore);
    }

    private const string Standings = """
        {"children":[{"name":"League One","standings":{"entries":[
          {"team":{"displayName":"Oxford United","shortDisplayName":"Oxford"},"stats":[
            {"name":"gamesPlayed","value":18.0},{"name":"wins","value":10.0},{"name":"ties","value":4.0},{"name":"losses","value":4.0},
            {"name":"pointDifferential","value":7.0},{"name":"points","value":34.0},{"name":"pointsFor","value":30.0},{"name":"rank","value":2.0}]},
          {"team":{"displayName":"Huddersfield Town","shortDisplayName":"Huddersfield"},"stats":[
            {"name":"gamesPlayed","value":18.0},{"name":"wins","value":12.0},{"name":"ties","value":2.0},{"name":"losses","value":4.0},
            {"name":"pointDifferential","value":18.0},{"name":"points","value":38.0},{"name":"pointsFor","value":33.0},{"name":"rank","value":1.0}]}
        ]}}]}
        """;

    [Fact]
    public void A_table_follows_ESPNs_rank_and_has_the_columns_of_the_other_tables()
    {
        var table = EspnCompetitionParser.ParseTable(Standings);

        Assert.Equal(new TableRow_("Huddersfield Town", "Huddersfield", 1, 18, 12, 2, 4, 18, 38), Flat(table[0]));
        Assert.Equal("Oxford United", table[1].Team);
        Assert.Equal(2, table[1].Position);
    }

    [Fact]
    public void Conferences_are_merged_into_one_table_by_points()
    {
        static string Group(string team, int points, int gd) => $$$"""
            {"standings":{"entries":[{"team":{"displayName":"{{{team}}}"},"stats":[{"name":"points","value":{{{points}}}},{"name":"pointDifferential","value":{{{gd}}}},{"name":"rank","value":1}]}]}}
            """;
        var table = EspnCompetitionParser.ParseTable($$"""{"children":[{{Group("East", 60, 10)}},{{Group("West", 61, 2)}}]}""");

        Assert.Equal(["West", "East"], table.Select(r => r.Team));
        Assert.Equal([1, 2], table.Select(r => r.Position));
    }

    [Fact]
    public void Badges_use_the_first_logo_and_both_names()
    {
        var badges = EspnCompetitionParser.ParseBadges("""
            {"sports":[{"leagues":[{"teams":[
              {"team":{"displayName":"AFC Wimbledon","shortDisplayName":"Wimbledon","logos":[{"href":"https://a.espncdn.com/3802.png"}]}},
              {"team":{"displayName":"No Logo FC"}}]}]}]}
            """);

        var badge = Assert.Single(badges);
        Assert.Equal(("AFC Wimbledon", "Wimbledon", "https://a.espncdn.com/3802.png"), (badge.Team, badge.ShortName, badge.Url));
    }

    private sealed class FakeEspn(Func<DateOnly, string> day) : IEspnLeagues
    {
        public readonly List<string> Asked = [];

        private string Ask(string what)
        {
            Asked.Add(what);
            return "";
        }

        public Task<string> GetCalendarJsonAsync(string slug, CancellationToken ct) { Ask("calendar " + slug); return Task.FromResult(slug == "eng.fa" ? CupCalendarJson : Calendar); }
        public Task<string> GetDayJsonAsync(string slug, DateOnly d, CancellationToken ct) { Ask($"day {slug} {d:yyyyMMdd}"); return Task.FromResult(day(d)); }
        public Task<string> GetSeasonJsonAsync(string slug, int year, CancellationToken ct) { Ask($"season {slug} {year}"); return Task.FromResult(CupSeason); }
        public Task<string> GetLeadersJsonAsync(string slug, CancellationToken ct) => Task.FromResult(Leaders);
        public Task<string> GetStandingsJsonAsync(string slug, CancellationToken ct) => Task.FromResult(Standings);
        public Task<string> GetTeamsJsonAsync(string slug, CancellationToken ct) => Task.FromResult("{}");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task A_round_reads_only_its_own_days_and_remembers_them()
    {
        var espn = new FakeEspn(d => d.Day == 12
            ? Day(("1", "2026-12-12T12:30Z", "post", "STATUS_FULL_TIME", "A", "B", "1", "0"))
            : Day(("2", "2026-12-13T15:00Z", "pre", "STATUS_SCHEDULED", "C", "D", "0", "0")));
        var clock = new Clock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var service = new EspnCompetitionService(espn, clock);
        var league = EspnCatalog.Find("L1")!;

        // Nothing asked for: the next week with matches in it
        var current = await service.GetRoundAsync(league, null, default);
        Assert.Equal("2", current.Round);
        Assert.Equal(4, current.Rounds.Count);
        Assert.Equal(["A", "C"], current.Matches.Select(m => m.HomeTeam));
        Assert.Equal(["day eng.3 20261212", "day eng.3 20261213"], espn.Asked.Where(a => a.StartsWith("day")).Order());

        await service.GetRoundAsync(league, "2", default);
        Assert.Equal(2, espn.Asked.Count(a => a.StartsWith("day")));
        Assert.Single(espn.Asked, a => a.StartsWith("calendar"));

        // Weeks later the first day is final and is kept for hours; the day ESPN still calls unplayed is looked at again soon
        clock.Now = clock.Now.AddDays(10);
        await service.GetRoundAsync(league, "2", default);
        Assert.Equal(4, espn.Asked.Count(a => a.StartsWith("day")));
        clock.Now = clock.Now.AddHours(1);
        await service.GetRoundAsync(league, "2", default);
        Assert.Equal(5, espn.Asked.Count(a => a.StartsWith("day")));
    }

    [Fact]
    public async Task An_unknown_round_is_empty_and_after_the_season_the_last_round_shows()
    {
        var service = new EspnCompetitionService(new FakeEspn(_ => Day()), new Clock(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero)));
        var league = EspnCatalog.Find("L1")!;

        Assert.Equal("4", (await service.GetRoundAsync(league, null, default)).Round);
        var none = await service.GetRoundAsync(league, "99", default);
        Assert.Equal("99", none.Round);
        Assert.Empty(none.Matches);
    }

    private const string CupCalendarJson = """
        {"leagues":[{"season":{"year":2026},"calendar":[{"label":"English FA Cup","entries":[
          {"label":"Second Round","value":"2","startDate":"2026-12-01T08:00Z"},
          {"label":"First Round","value":"1","startDate":"2026-11-01T07:00Z"},
          {"label":"Third Round","value":"3","startDate":"2027-01-03T08:00Z"}]}]}]}
        """;

    private static readonly string CupSeason = Day(
        ("1", "2026-11-07T12:30Z", "post", "STATUS_FULL_TIME", "Wycombe", "Accrington", "2", "0"),
        ("2", "2026-12-05T15:00Z", "pre", "STATUS_SCHEDULED", "Leeds", "Bristol", "0", "0"),
        ("3", "2027-01-09T15:00Z", "pre", "STATUS_SCHEDULED", "Arsenal", "Lincoln", "0", "0"));

    [Fact]
    public void A_cups_rounds_come_from_its_own_calendar_in_order()
    {
        var calendar = EspnCompetitionParser.ParseCupCalendar(CupCalendarJson);
        Assert.Equal(2026, calendar.Year);
        Assert.Equal([("1", "First Round"), ("2", "Second Round"), ("3", "Third Round")],
            calendar.Rounds.Select(r => (r.Round.Id, r.Round.Name)));

        var matches = EspnCompetitionParser.ParseCupSeason(CupSeason, calendar);
        Assert.Equal(["First Round", "Second Round", "Third Round"], matches.Select(m => m.RoundName));
    }

    [Fact]
    public async Task A_cup_is_one_request_and_has_no_table()
    {
        var espn = new FakeEspn(_ => Day());
        var service = new EspnCompetitionService(espn, new Clock(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)));
        var cup = EspnCatalog.Find("FAC")!;

        var round = await service.GetRoundAsync(cup, null, default);
        Assert.Equal("2", round.Round);
        Assert.Equal(["1", "2", "3"], round.Rounds.Select(r => r.Id));
        Assert.Equal("Leeds", Assert.Single(round.Matches).HomeTeam);
        Assert.Equal("Wycombe", (await service.GetRoundAsync(cup, "1", default)).Matches[0].HomeTeam);
        Assert.Single(espn.Asked, a => a.StartsWith("season eng.fa 2026"));

        Assert.Contains(EspnCatalog.Everything, c => c is { Code: "FAC", Country: "England", HasTable: false });
        Assert.Contains(EspnCatalog.Everything, c => c is { Code: "L1", HasTable: true });
        Assert.Contains(EspnCatalog.Everything, c => c is { Code: "PL", HasTable: true });
    }

    private const string Leaders = """
        {"stats":[
          {"name":"goalsLeaders","leaders":[
            {"athlete":{"id":"212351","displayName":"Aaron Collins","headshot":{"href":"https://a.espncdn.com/i/headshots/soccer/players/full/212351.png"},
              "team":{"displayName":"Milton Keynes Dons"},
              "statistics":[{"name":"appearances","value":18.0},{"name":"totalGoals","value":15.0},{"name":"goalAssists","value":4.0}]}}]},
          {"name":"assistsLeaders","leaders":[
            {"athlete":{"id":"401428","displayName":"Kyreece Lisbie","team":{"displayName":"Colchester"},
              "statistics":[{"name":"appearances","value":17.0},{"name":"totalGoals","value":6.0},{"name":"goalAssists","value":7.0}]}},
            {"athlete":{"id":"212351","displayName":"Aaron Collins","team":{"displayName":"Milton Keynes Dons"},
              "statistics":[{"name":"totalGoals","value":15.0}]}}]}]}
        """;

    [Fact]
    public void Players_merge_the_scorer_and_assist_lists_and_photos_are_off_unless_asked_for()
    {
        var off = EspnCompetitionParser.ParsePlayers(Leaders, photos: false);
        Assert.Equal(["Aaron Collins", "Kyreece Lisbie"], off.Select(p => p.Name));
        var top = off[0];
        Assert.Equal((212351, "Milton Keynes Dons", 15, 4, 18, null), (top.Id, top.TeamName, top.Goals, top.Assists, top.PlayedMatches, top.Photo));
        Assert.Null(top.Penalties);
        Assert.Null(top.Position);

        var on = EspnCompetitionParser.ParsePlayers(Leaders, photos: true);
        Assert.Equal("https://a.espncdn.com/i/headshots/soccer/players/full/212351.png", on[0].Photo!.Url);
        Assert.Null(on[1].Photo);
    }

    [Fact]
    public async Task The_service_serves_players_for_an_espn_code()
    {
        var service = new EspnCompetitionService(new FakeEspn(_ => Day()), TimeProvider.System);
        var players = await service.GetCompetitionPlayersAsync("L1", default);
        Assert.Equal(2, players.Count);
    }

    [Fact]
    public void The_competition_list_has_every_league_with_its_country_and_unique_codes()
    {
        var all = EspnCatalog.Everything;

        Assert.Equal(all.Count, all.Select(c => c.Code).Distinct().Count());
        Assert.Equal(["PL", "ELC", "L1", "L2", "NL", "FAC", "EFLC"], all.Where(c => c.Country == "England").Select(c => c.Code));
        Assert.Contains(all, c => c is { Code: "BL2", Country: "Germany", Name: "2. Bundesliga" });
        // Codes can't be mistaken for football-data.org's, which pick which service answers
        Assert.All(EspnCatalog.All, c => Assert.DoesNotContain(c.Code, CompetitionList.Codes));
        Assert.All(EspnCatalog.All, c => Assert.DoesNotContain(c.Code, PremLeague.Api.Football.BadgeCache.Competitions));
    }

    private record TableRow_(string Team, string Short, int Position, int Played, int Won, int Drawn, int Lost, int Gd, int Points);

    private static TableRow_ Flat(PremLeague.Api.Football.TableRow r) =>
        new(r.Team, r.ShortName, r.Position, r.Played, r.Won, r.Drawn, r.Lost, r.GoalDifference, r.Points);
}
