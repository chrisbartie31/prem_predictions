using System.Text.Json;

namespace PremLeague.Api.MatchDetail;

/// <summary>What football-data.org says about a match. The free tier gives the scoreline and, for most matches, goals, cards and substitutions.</summary>
public record FootballDataMatch(int Id, string CompetitionCode, string Status, DateTime KickoffUtc,
    string HomeTeam, string AwayTeam, string?[] HomeNames, string?[] AwayNames, int? HomeScore, int? AwayScore,
    IReadOnlyList<MatchEvent> Events, MatchLineups? Lineups, IReadOnlyList<StatRow> Stats);

public static class FootballDataParser
{
    public static FootballDataMatch? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        if (root.Get("id").Int() is not { } id || root.Get("utcDate").Str() is not { } date)
            return null;

        var home = root.Get("homeTeam");
        var away = root.Get("awayTeam");
        var homeId = home.Get("id").Str();
        var awayId = away.Get("id").Str();
        string SideOf(JsonElement? team) => team.Get("id").Str() is { } t && t == awayId && t != homeId ? "away" : "home";

        var events = new List<MatchEvent>();
        foreach (var g in root.Get("goals").Items())
        {
            if (g.Get("scorer").Get("name").Str() is not { } scorer)
                continue;
            var type = g.Get("type").Str() switch { "OWN" or "OWN_GOAL" => "ownGoal", "PENALTY" => "penaltyGoal", _ => "goal" };
            events.Add(Event(type, SideOf(g.Get("team")), g.Get("minute").Int(), g.Get("injuryTime").Int(), scorer,
                assist: g.Get("assist").Get("name").Str()));
        }

        foreach (var b in root.Get("bookings").Items())
        {
            if (b.Get("player").Get("name").Str() is not { } player)
                continue;
            var type = b.Get("card").Str() switch { "RED" => "redCard", "YELLOW_RED" => "secondYellow", _ => "yellowCard" };
            events.Add(Event(type, SideOf(b.Get("team")), b.Get("minute").Int(), b.Get("injuryTime").Int(), player));
        }

        foreach (var s in root.Get("substitutions").Items())
        {
            if (s.Get("playerIn").Get("name").Str() is not { } on)
                continue;
            events.Add(Event("substitution", SideOf(s.Get("team")), s.Get("minute").Int(), s.Get("injuryTime").Int(), on,
                off: s.Get("playerOut").Get("name").Str()));
        }

        var lineups = new MatchLineups(Lineup(home), Lineup(away));
        return new FootballDataMatch(id, root.Get("competition").Get("code").Str() ?? "",
            root.Get("status").Str() ?? "", DateTime.Parse(date, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
            home.Get("name").Str() ?? "", away.Get("name").Str() ?? "",
            [home.Get("name").Str(), home.Get("shortName").Str(), home.Get("tla").Str()],
            [away.Get("name").Str(), away.Get("shortName").Str(), away.Get("tla").Str()],
            root.Path("score", "fullTime", "home").Int(), root.Path("score", "fullTime", "away").Int(),
            Ordered(events), lineups.Home is null && lineups.Away is null ? null : lineups, Stats(home, away));
    }

    public static List<MatchEvent> Ordered(IEnumerable<MatchEvent> events) =>
        events.Select((e, i) => (e, i)).OrderBy(x => x.e.Minute).ThenBy(x => x.e.Extra ?? 0).ThenBy(x => x.i)
            .Select(x => x.e).ToList();

    private static MatchEvent Event(string type, string side, int? minute, int? extra, string player,
        string? assist = null, string? off = null)
    {
        var m = minute ?? 0;
        var x = extra is > 0 ? extra : null;
        return new MatchEvent(type, side, m, x, x is null ? $"{m}'" : $"{m}'+{x}'", player, assist, off);
    }

    private static Lineup? Lineup(JsonElement? team)
    {
        var starters = team.Get("lineup").Items().Select(Player).OfType<LineupPlayer>().ToList();
        if (starters.Count == 0)
            return null;

        return new Lineup(team.Get("formation").Str(), team.Get("coach").Get("name").Str(), starters,
            team.Get("bench").Items().Select(Player).OfType<LineupPlayer>().ToList());
    }

    private static LineupPlayer? Player(JsonElement p) =>
        p.Get("name").Str() is { } name
            ? new LineupPlayer(name, p.Get("shirtNumber").Int(), Positions.Group(p.Get("position").Str()), p.Get("position").Str())
            : null;

    private static IReadOnlyList<StatRow> Stats(JsonElement? home, JsonElement? away)
    {
        var h = home.Get("statistics");
        var a = away.Get("statistics");
        var rows = new List<StatRow>();
        void Add(string key, string label, params string[] names)
        {
            foreach (var n in names)
                if (h.Get(n).Num() is { } x && a.Get(n).Num() is { } y)
                {
                    rows.Add(new StatRow(key, label, x, y));
                    return;
                }
        }

        Add("possession", "Possession", "ball_possession");
        Add("shots", "Shots", "shots");
        Add("shotsOnTarget", "Shots on target", "shots_on_goal");
        Add("corners", "Corners", "corner_kicks");
        Add("fouls", "Fouls", "fouls");
        Add("offsides", "Offsides", "offsides");
        Add("yellowCards", "Yellow cards", "yellow_cards");
        Add("redCards", "Red cards", "red_cards");
        Add("saves", "Saves", "saves");
        return rows;
    }
}

public static class Positions
{
    /// <summary>GK, DF, MF or FW from whatever a service calls the position, or null for a substitute or unknown.</summary>
    public static string? Group(string? name)
    {
        var p = name?.ToLowerInvariant() ?? "";
        if (p.Contains("goalkeeper") || p == "g" || p == "gk") return "GK";
        if (p.Contains("midfield")) return "MF";
        if (p.Contains("defen") || p.Contains("back") || p.Contains("sweeper")) return "DF";
        if (p.Contains("forward") || p.Contains("wing") || p.Contains("offence") || p.Contains("striker") || p.Contains("attack")) return "FW";
        return null;
    }
}
