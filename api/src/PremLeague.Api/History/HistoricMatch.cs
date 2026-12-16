namespace PremLeague.Api.History;

/// <summary>A finished match. <paramref name="Season"/> is the year the season started.</summary>
public record HistoricMatch(int Season, DateOnly Date, string Home, string Away, int HomeGoals, int AwayGoals);

public static class Seasons
{
    public const int First = 1992; // the Premier League's first season

    /// <summary>The year the current season started. Seasons turn over in the summer.</summary>
    public static int Current(DateTimeOffset now) => now.Month >= 7 ? now.Year : now.Year - 1;

    public static string Label(int season) => $"{season}-{(season + 1) % 100:00}";
}

public static class TeamNames
{
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["Bradford"] = "Bradford City",
        ["Coventry"] = "Coventry City",
        ["Derby"] = "Derby County",
        ["Leeds"] = "Leeds United",
        ["Leicester"] = "Leicester City",
        ["Newcastle Utd"] = "Newcastle United",
        ["Sheffield Wed"] = "Sheffield Wednesday",
        ["Tottenham"] = "Tottenham Hotspur",
        ["West Ham"] = "West Ham United",
    };

    /// <summary>One spelling per club, since sources and seasons disagree ("Arsenal", "Arsenal FC").</summary>
    public static string Normalise(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.StartsWith("AFC ")) trimmed = trimmed[4..];
        if (trimmed.EndsWith(" FC")) trimmed = trimmed[..^3];
        if (trimmed.EndsWith(" AFC")) trimmed = trimmed[..^4];
        return Aliases.GetValueOrDefault(trimmed, trimmed);
    }
}
