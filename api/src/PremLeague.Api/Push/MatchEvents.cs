using PremLeague.Api.MatchDetail;

namespace PremLeague.Api.Push;

/// <summary>A match as the notifier sees it, whatever competition it came from.</summary>
public record PushMatch(string Competition, int Id, DateTime KickoffUtc, string Status,
    string HomeTeam, string AwayTeam, int? HomeScore, int? AwayScore)
{
    public bool IsLive => Status is "IN_PLAY" or "PAUSED" or "EXTRA_TIME" or "PENALTY_SHOOTOUT";
    public bool IsFinished => Status == "FINISHED";
    public string Score => $"{HomeScore ?? 0}-{AwayScore ?? 0}";
    public int Goals => (HomeScore ?? 0) + (AwayScore ?? 0);
}

/// <summary>What <see cref="MatchEvents.Detect"/> found. Silent ones are only recorded, never sent.</summary>
public record DetectedEvent(string Event, string Score, bool Notify, string? ScoringTeam = null);

public static class MatchEvents
{
    /// <summary>A kick-off older than this is stale news: it is recorded without a notification.</summary>
    /// <summary>Stored as the kick-off's score when it was found too late to announce.</summary>
    public const string LateKickoff = "late";
    public static readonly TimeSpan KickoffFreshFor = TimeSpan.FromMinutes(30);
    /// <summary>Goals and the final whistle are only announced for matches this recent (covers extra time and delays).</summary>
    public static readonly TimeSpan MatchFreshFor = TimeSpan.FromHours(5);

    /// <summary>
    /// Compares a match with what has been recorded for it and says what is new. Pure, so the rules
    /// are easy to test: it never looks at the clock or the database itself.
    /// </summary>
    /// <summary>Whether it is close enough to kick-off for the line-ups to be out.</summary>
    public static bool LineupsDue(PushMatch m, DateTime nowUtc) =>
        m.Status is "TIMED" or "SCHEDULED" && m.KickoffUtc > nowUtc
        && m.KickoffUtc - nowUtc <= MatchDetailService.LineupsFrom;

    public static List<DetectedEvent> Detect(PushMatch m, IReadOnlyList<SentNotification> recorded, DateTime nowUtc,
        bool seeding = false)
    {
        var found = new List<DetectedEvent>();
        if (!m.IsLive && !m.IsFinished) return found;

        var age = nowUtc - m.KickoffUtc;
        var kickoffRow = recorded.FirstOrDefault(r => r.Event == PushEvents.Kickoff);
        var kickedOffBefore = kickoffRow is not null;
        // A kick-off recorded as "late" was never announced, so this match's goals aren't either
        var announcedKickoff = kickoffRow is not null && kickoffRow.Score != LateKickoff;

        if (!kickedOffBefore)
        {
            // A finished match we never saw start is old news; so is a kick-off found long after the fact
            var notify = m.IsLive && age <= KickoffFreshFor;
            // Matches already on when notifications first start are fine to follow from here on
            found.Add(new DetectedEvent(PushEvents.Kickoff, notify || seeding ? "" : LateKickoff, notify));
            announcedKickoff = notify || seeding;
        }

        if (m.IsLive && m.Goals > 0 && !recorded.Any(r => r.Event == PushEvents.Goal && r.Score == m.Score))
        {
            // Compare with the latest goal we know about (0-0 if none) to see who scored
            var previous = recorded.Where(r => r.Event == PushEvents.Goal).OrderByDescending(r => r.Id).FirstOrDefault()?.Score ?? "0-0";
            var (ph, pa) = Parse(previous);
            string? team = (m.HomeScore ?? 0) > ph && (m.AwayScore ?? 0) == pa ? m.HomeTeam
                : (m.AwayScore ?? 0) > pa && (m.HomeScore ?? 0) == ph ? m.AwayTeam : null;
            found.Add(new DetectedEvent(PushEvents.Goal, m.Score, announcedKickoff && age <= MatchFreshFor, team));
        }

        // football-data can flip to FINISHED before the score is in: wait for it rather than send "null-null"
        if (m.IsFinished && m.HomeScore is not null && m.AwayScore is not null
            && !recorded.Any(r => r.Event == PushEvents.FullTime))
            found.Add(new DetectedEvent(PushEvents.FullTime, m.Score, age <= MatchFreshFor));

        return found;
    }

    private static (int Home, int Away) Parse(string score) =>
        score.Split('-') is [var h, var a] && int.TryParse(h, out var home) && int.TryParse(a, out var away)
            ? (home, away) : (0, 0);

    /// <summary>"Arsenal FC" reads as "Arsenal" in a notification.</summary>
    public static string Short(string team) =>
        team.EndsWith(" FC", StringComparison.Ordinal) ? team[..^3] : team;

    public static (string Title, string Body) Describe(PushMatch m, DetectedEvent e)
    {
        var home = Short(m.HomeTeam);
        var away = Short(m.AwayTeam);
        var line = $"{home} {m.HomeScore ?? 0}-{m.AwayScore ?? 0} {away}";
        return e.Event switch
        {
            PushEvents.Kickoff => ("Kick-off", $"{home} v {away} has started"),
            PushEvents.Lineups => ("Line-ups are in", $"{home} v {away}"),
            PushEvents.Goal => (e.ScoringTeam is { } team ? $"Goal for {Short(team)}!" : "Goal!", line),
            _ => ("Full time", line),
        };
    }
}
