using System.Globalization;
using System.Text.Json;
using PremLeague.Api.Football;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Api.Competitions.Espn;

/// <summary>Reads ESPN's scoreboard, standings and teams into the shapes the other competitions use.</summary>
public static class EspnCompetitionParser
{
    /// <summary>ESPN's event ids start well above football-data.org's match ids; adding this keeps them apart for good.</summary>
    public const int IdOffset = 1_000_000_000;

    /// <summary>Every date the season has matches on, from the scoreboard's calendar.</summary>
    public static IReadOnlyList<DateOnly> ParseCalendar(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var dates = new SortedSet<DateOnly>();
        foreach (var entry in root.Path("leagues").Items().FirstOrDefault().Get("calendar").Items())
        {
            // "2026-08-15T07:00Z", or an object with a startDate
            var text = entry.ValueKind == JsonValueKind.String ? entry.GetString() : ((JsonElement?)entry).Get("startDate").Str();
            if (text is { Length: >= 10 } && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
                dates.Add(date);
        }

        return dates.ToList();
    }

    /// <summary>A cup's rounds in order, each with the days it runs over, and the year its season is filed under.</summary>
    public record CupCalendar(int? Year, IReadOnlyList<CupRound> Rounds);

    public record CupRound(Round Round, DateTime StartUtc);

    public static CupCalendar ParseCupCalendar(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var league = root.Path("leagues").Items().FirstOrDefault();
        var starts = new List<(string Label, DateTime Start)>();
        foreach (var entry in league.Get("calendar").Items().FirstOrDefault().Get("entries").Items())
        {
            JsonElement? e = entry;
            if (e.Get("label").Str() is { } label
                && DateTime.TryParse(e.Get("startDate").Str(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                starts.Add((label, start));
        }

        // Numbered in the order the rounds are played
        var rounds = starts.OrderBy(r => r.Start)
            .Select((r, i) => new CupRound(new Round($"{i + 1}", r.Label), r.Start)).ToList();
        return new CupCalendar(league.Path("season", "year").Int(), rounds);
    }

    /// <summary>A whole cup season in one reading. A match is in the last round that had started by its kickoff.</summary>
    public static IReadOnlyList<CompetitionMatch> ParseCupSeason(string json, CupCalendar calendar)
    {
        if (calendar.Rounds.Count == 0)
            return [];

        var all = new List<CompetitionMatch>();
        foreach (var match in ParseDay(json, new Round("", "")))
        {
            var round = calendar.Rounds.LastOrDefault(r => r.StartUtc <= match.KickoffUtc) ?? calendar.Rounds[0];
            all.Add(match with { Round = round.Round.Id, RoundName = round.Round.Name });
        }

        return all;
    }

    /// <summary>The matches on one day's scoreboard, put in the given round.</summary>
    public static IReadOnlyList<CompetitionMatch> ParseDay(string json, Round round)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var matches = new List<CompetitionMatch>();
        foreach (var ev in root.Get("events").Items())
        {
            JsonElement? e = ev;
            var comp = e.Path("competitions").Items().FirstOrDefault();
            var competitors = comp.Get("competitors").Items().ToList();
            var home = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "home");
            var away = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "away");
            if (e.Get("id").Int() is not { } id || id >= int.MaxValue - IdOffset
                || e.Get("date").Str() is not { } date
                || !DateTime.TryParse(date, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var kickoff)
                || home.ValueKind == JsonValueKind.Undefined || away.ValueKind == JsonValueKind.Undefined
                || TeamName(home) is not { } homeName || TeamName(away) is not { } awayName)
                continue;

            var status = StatusOf(e.Path("status", "type"));
            var started = status is not ("TIMED" or "POSTPONED" or "CANCELLED");
            matches.Add(new CompetitionMatch(IdOffset + id, round.Id, round.Name, kickoff, status, homeName, awayName,
                started ? ((JsonElement?)home).Get("score").Int() : null, started ? ((JsonElement?)away).Get("score").Int() : null,
                started ? ((JsonElement?)home).Get("shootoutScore").Int() : null, started ? ((JsonElement?)away).Get("shootoutScore").Int() : null));
        }

        return matches;
    }


    /// <summary>What the top of an ESPN match summary says about the match itself.</summary>
    public record MatchHeader(string LeagueSlug, string Status, DateTime KickoffUtc, string HomeTeam, string AwayTeam,
        int? HomeScore, int? AwayScore);

    public static MatchHeader? ParseMatchHeader(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var header = root.Get("header");
        var comp = header.Path("competitions").Items().FirstOrDefault();
        var competitors = comp.Get("competitors").Items().ToList();
        var home = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "home");
        var away = competitors.FirstOrDefault(c => c.Get("homeAway").Str() == "away");
        if (header.Path("league", "slug").Str() is not { } slug || comp.Get("date").Str() is not { } date
            || !DateTime.TryParse(date, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var kickoff)
            || home.ValueKind == JsonValueKind.Undefined || away.ValueKind == JsonValueKind.Undefined
            || TeamName(home) is not { } homeName || TeamName(away) is not { } awayName)
            return null;

        var status = StatusOf(((JsonElement?)comp).Path("status", "type"));
        var started = status is not ("TIMED" or "POSTPONED" or "CANCELLED");
        return new MatchHeader(slug, status, kickoff, homeName, awayName,
            started ? ((JsonElement?)home).Get("score").Int() : null, started ? ((JsonElement?)away).Get("score").Int() : null);
    }

    /// <summary>
    /// Top scorers and assist makers from the league's statistics page, merged by player. ESPN lists the
    /// top 50 of each, so a player is there if they are in either. It has no position or penalty count.
    /// </summary>
    public static IReadOnlyList<CompetitionPlayer> ParsePlayers(string json, bool photos)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var found = new Dictionary<int, CompetitionPlayer>();
        foreach (var category in root.Get("stats").Items())
            foreach (var leader in category.Get("leaders").Items())
            {
                JsonElement? athlete = ((JsonElement?)leader).Get("athlete");
                if (athlete.Get("id").Int() is not { } id || athlete.Get("displayName").Str() is not { } name || found.ContainsKey(id)
                    || athlete.Path("team", "displayName").Str() is not { } team)
                    continue;

                var stats = athlete.Get("statistics").Items()
                    .Where(s => s.Get("name").Str() is not null && s.Get("value").Num() is not null)
                    .GroupBy(s => s.Get("name").Str()!)
                    .ToDictionary(g => g.Key, g => (int)g.First().Get("value").Num()!.Value);
                PlayerPhoto? photo = photos && athlete.Path("headshot", "href").Str() is { } url
                    ? new PlayerPhoto(url, 600, 436) : null;

                found[id] = new CompetitionPlayer(id, name, name, team, team, null, null, null, null,
                    stats.GetValueOrDefault("totalGoals"), stats.GetValueOrDefault("goalAssists"),
                    null, null, null, null, null, null, null, null, null,
                    stats.TryGetValue("appearances", out var played) ? played : null, photo);
            }

        return found.Values
            .OrderByDescending(p => p.Goals).ThenByDescending(p => p.Assists)
            .ThenBy(p => p.PlayedMatches).ThenBy(p => p.Name)
            .ToList();
    }

    /// <summary>ESPN's status as football-data.org words it.</summary>
    public static string StatusOf(JsonElement? type)
    {
        var name = type.Get("name").Str() ?? "";
        return name switch
        {
            "STATUS_POSTPONED" => "POSTPONED",
            "STATUS_CANCELED" or "STATUS_CANCELLED" or "STATUS_ABANDONED" => "CANCELLED",
            "STATUS_SUSPENDED" => "SUSPENDED",
            "STATUS_HALFTIME" or "STATUS_END_OF_REGULATION" or "STATUS_END_OF_EXTRATIME" => "PAUSED",
            "STATUS_FORFEIT" => "AWARDED",
            _ => type.Get("state").Str() switch
            {
                "in" => "IN_PLAY",
                "post" => "FINISHED",
                _ => "TIMED",
            },
        };
    }

    private static string? TeamName(JsonElement competitor) =>
        competitor.Path("team", "shortDisplayName").Str() ?? competitor.Path("team", "displayName").Str();

    /// <summary>One table; ESPN's own order for a single group, points-then-goal-difference across several (MLS's two conferences).</summary>
    public static IReadOnlyList<TableRow> ParseTable(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var groups = root.Get("children").Items().ToList();
        var entries = groups.SelectMany(g => ((JsonElement?)g).Path("standings", "entries").Items()).ToList();
        if (entries.Count == 0)
            entries = root.Path("standings", "entries").Items().ToList();

        var rows = new List<(int Rank, int GoalsFor, TableRow Row)>();
        foreach (var entry in entries)
        {
            JsonElement? e = entry;
            if (e.Path("team", "displayName").Str() is not { } team)
                continue;

            var stats = e.Get("stats").Items()
                .Where(s => s.Get("name").Str() is not null && s.Get("value").Num() is not null)
                .GroupBy(s => s.Get("name").Str()!)
                .ToDictionary(g => g.Key, g => (int)Math.Round(g.First().Get("value").Num()!.Value));
            int Stat(string name) => stats.GetValueOrDefault(name);

            rows.Add((stats.GetValueOrDefault("rank", int.MaxValue), Stat("pointsFor"),
                new TableRow(0, team, e.Path("team", "shortDisplayName").Str() ?? team, Stat("gamesPlayed"), Stat("wins"),
                    Stat("ties"), Stat("losses"), Stat("pointDifferential"), Stat("points"))));
        }

        var ordered = groups.Count > 1
            ? rows.OrderByDescending(r => r.Row.Points).ThenByDescending(r => r.Row.GoalDifference).ThenByDescending(r => r.GoalsFor)
            : rows.OrderBy(r => r.Rank).ThenByDescending(r => r.Row.Points).ThenByDescending(r => r.Row.GoalDifference);
        return ordered.Select((r, i) => r.Row with { Position = i + 1 }).ToList();
    }

    public static IReadOnlyList<ClubBadge> ParseBadges(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement? root = doc.RootElement;
        var teams = root.Path("sports").Items().FirstOrDefault().Path("leagues").Items().FirstOrDefault().Get("teams").Items();
        var badges = new List<ClubBadge>();
        foreach (var t in teams)
        {
            var team = ((JsonElement?)t).Get("team");
            var logo = team.Get("logos").Items().Select(l => ((JsonElement?)l).Get("href").Str()).FirstOrDefault(h => !string.IsNullOrWhiteSpace(h))
                ?? team.Get("logo").Str();
            if (team.Get("displayName").Str() is { } name && !string.IsNullOrWhiteSpace(logo))
                badges.Add(new ClubBadge(name, team.Get("shortDisplayName").Str() ?? name, logo));
        }

        return badges;
    }
}
