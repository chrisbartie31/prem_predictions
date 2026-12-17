using System.Text.Json;
using System.Text.RegularExpressions;

namespace PremLeague.Api.MatchDetail;

/// <summary>A match on ESPN's scoreboard.</summary>
public record EspnEvent(string Id, DateTime KickoffUtc, string[] HomeNames, string[] AwayNames);

/// <summary>What ESPN's match summary holds, with home and away already told apart.</summary>
public record EspnSummary(IReadOnlyList<MatchEvent> Events, MatchLineups? Lineups, IReadOnlyList<StatRow> Stats);

public static partial class EspnParser
{
    /// <summary>ESPN's league names for football-data.org's competition codes.</summary>
    public static readonly IReadOnlyDictionary<string, string> Leagues = new Dictionary<string, string>
    {
        ["PL"] = "eng.1", ["ELC"] = "eng.2", ["PD"] = "esp.1", ["BL1"] = "ger.1", ["SA"] = "ita.1", ["FL1"] = "fra.1",
        ["DED"] = "ned.1", ["PPL"] = "por.1", ["BSA"] = "bra.1", ["CL"] = "uefa.champions",
    };

    public static IReadOnlyList<EspnEvent> ParseScoreboard(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var found = new List<EspnEvent>();
        foreach (var e in root.Get("events").Items())
        {
            JsonElement? ev = e;
            var competitors = ev.Path("competitions").Items().FirstOrDefault().Get("competitors").Items().ToList();
            var home = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "home");
            var away = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "away");
            if (ev.Get("id").Str() is not { } id || ev.Get("date").Str() is not { } date
                || home.ValueKind == JsonValueKind.Undefined || away.ValueKind == JsonValueKind.Undefined
                || !DateTime.TryParse(date, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                continue;

            found.Add(new EspnEvent(id, when, Names(home), Names(away)));
        }

        return found;
    }

    private static string[] Names(JsonElement competitor) =>
        new[] { competitor.Path("team", "displayName").Str(), competitor.Path("team", "shortDisplayName").Str(),
                competitor.Path("team", "name").Str(), competitor.Path("team", "location").Str() }
        .OfType<string>().Distinct().ToArray();

    /// <summary>The ESPN match for these two clubs, close to this kickoff.</summary>
    public static EspnEvent? Find(IReadOnlyList<EspnEvent> events, DateTime kickoffUtc, IEnumerable<string?> home, IEnumerable<string?> away) =>
        events
            .Where(e => Math.Abs((e.KickoffUtc - kickoffUtc).TotalHours) <= 36)
            .Where(e => TeamNames.Same(e.HomeNames, home) && TeamNames.Same(e.AwayNames, away))
            .OrderBy(e => Math.Abs((e.KickoffUtc - kickoffUtc).TotalMinutes))
            .FirstOrDefault();

    public static EspnSummary? ParseSummary(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;

        // Which of ESPN's team ids is home
        string? homeId = null;
        foreach (var c in root.Path("header", "competitions").Items().FirstOrDefault().Get("competitors").Items())
            if (c.Get("homeAway").Str() == "home")
                homeId = c.Get("id").Str() ?? c.Path("team", "id").Str();
        if (homeId is null)
            return null;

        string SideOf(JsonElement? team) => team.Get("id").Str() == homeId ? "home" : "away";

        var events = new List<MatchEvent>();
        foreach (var e in root.Get("keyEvents").Items())
        {
            var kind = e.Path("type", "type").Str() ?? "";
            var who = e.Get("participants").Items().Select(p => p.Path("athlete", "displayName").Str()).ToList();
            var type = kind switch
            {
                "own-goal" => "ownGoal",
                "penalty---scored" => "penaltyGoal",
                _ when kind.StartsWith("goal") => "goal",
                "yellow-card" => "yellowCard",
                "red-card" => "redCard",
                "yellow-red-card" or "second-yellow-card" => "secondYellow",
                "substitution" => "substitution",
                _ => null,
            };
            if (type is null || who.FirstOrDefault() is not { } player)
                continue;

            var (minute, extra, clock) = ParseClock(e.Path("clock", "displayValue").Str());
            events.Add(new MatchEvent(type, SideOf(e.Get("team")), minute, extra, clock, player,
                Assist: type is "goal" or "penaltyGoal" ? who.ElementAtOrDefault(1) : null,
                PlayerOff: type == "substitution" ? who.ElementAtOrDefault(1) : null));
        }

        Lineup? homeLineup = null, awayLineup = null;
        foreach (var r in root.Get("rosters").Items())
        {
            var lineup = ParseRoster(r);
            if (r.Get("homeAway").Str() == "home") homeLineup = lineup;
            else awayLineup = lineup;
        }

        return new EspnSummary(FootballDataParser.Ordered(events),
            homeLineup is null && awayLineup is null ? null : new MatchLineups(homeLineup, awayLineup),
            ParseStats(root, homeId));
    }

    private static Lineup? ParseRoster(JsonElement r)
    {
        JsonElement? roster = r;
        var players = roster.Get("roster").Items()
            .Select(p => (p, name: p.Path("athlete", "displayName").Str()))
            .Where(x => x.name is not null)
            .Select(x => new
            {
                Starter = x.p.Get("starter") is { ValueKind: JsonValueKind.True },
                Place = x.p.Get("formationPlace").Int() ?? 0,
                Player = new LineupPlayer(x.name!, x.p.Get("jersey").Int(),
                    Positions.Group(x.p.Path("position", "displayName").Str()),
                    x.p.Path("position", "displayName").Str() is { } d && d != "Substitute" ? d : null,
                    x.p.Get("subbedIn") is { ValueKind: JsonValueKind.True } ? true : null,
                    x.p.Get("subbedOut") is { ValueKind: JsonValueKind.True } ? true : null),
            })
            .ToList();
        if (players.Count == 0)
            return null;

        // Goalkeeper first, then through the formation
        return new Lineup(roster.Get("formation").Str(), null,
            players.Where(p => p.Starter).OrderBy(p => p.Place).Select(p => p.Player).ToList(),
            players.Where(p => !p.Starter).Select(p => p.Player).ToList());
    }

    private static IReadOnlyList<StatRow> ParseStats(JsonElement? root, string homeId)
    {
        Dictionary<string, double> Of(bool home)
        {
            var team = root.Path("boxscore", "teams").Items()
                .FirstOrDefault(t => (t.Path("team", "id").Str() == homeId) == home);
            return ((JsonElement?)team).Get("statistics").Items()
                .Where(s => s.Get("name").Str() is not null && s.Get("displayValue").Num() is not null)
                .GroupBy(s => s.Get("name").Str()!)
                .ToDictionary(g => g.Key, g => g.First().Get("displayValue").Num()!.Value);
        }

        var h = Of(true);
        var a = Of(false);
        var rows = new List<StatRow>();
        void Add(string key, string label, string name)
        {
            if (h.TryGetValue(name, out var x) && a.TryGetValue(name, out var y))
                rows.Add(new StatRow(key, label, x, y));
        }

        Add("possession", "Possession", "possessionPct");
        Add("shots", "Shots", "totalShots");
        Add("shotsOnTarget", "Shots on target", "shotsOnTarget");
        Add("corners", "Corners", "wonCorners");
        Add("fouls", "Fouls", "foulsCommitted");
        Add("offsides", "Offsides", "offsides");
        Add("yellowCards", "Yellow cards", "yellowCards");
        Add("redCards", "Red cards", "redCards");
        Add("saves", "Saves", "saves");
        Add("passes", "Passes", "totalPasses");
        if (h.TryGetValue("accuratePasses", out var ha) && a.TryGetValue("accuratePasses", out var aa)
            && h.TryGetValue("totalPasses", out var ht) && a.TryGetValue("totalPasses", out var at) && ht > 0 && at > 0)
            rows.Add(new StatRow("passAccuracy", "Pass accuracy", Math.Round(100 * ha / ht, 1), Math.Round(100 * aa / at, 1)));
        return rows;
    }

    /// <summary>"45'+3'" is minute 45, 3 added.</summary>
    public static (int Minute, int? Extra, string Clock) ParseClock(string? clock)
    {
        var m = ClockPattern().Match(clock ?? "");
        if (!m.Success)
            return (0, null, clock ?? "");

        var extra = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : (int?)null;
        return (int.Parse(m.Groups[1].Value), extra, clock!);
    }

    [GeneratedRegex(@"^\s*(\d+)'?(?:\s*\+\s*(\d+)'?)?")]
    private static partial Regex ClockPattern();
}
