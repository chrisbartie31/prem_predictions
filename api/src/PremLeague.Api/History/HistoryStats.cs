using PremLeague.Api.Football;

namespace PremLeague.Api.History;

public record PastTable(int Season, IReadOnlyList<TableRow> Rows, IReadOnlyList<string> Notes);

public record HeadToHead(int Since, int Played, int FirstWins, int Draws, int SecondWins,
    IReadOnlyList<HistoricMatch> Recent);

public static class HistoryStats
{
    // Results alone don't show these, so they are listed by hand
    private static readonly (int Season, string Team, int Points)[] Deductions =
    [
        (1996, "Middlesbrough", 3),
        (2009, "Portsmouth", 9),
        (2023, "Everton", 8),
        (2023, "Nottingham Forest", 4),
    ];

    /// <summary>The final table: points, then goal difference, then goals scored.</summary>
    public static PastTable Table(IEnumerable<HistoricMatch> matches, int season)
    {
        var sides = matches
            .Where(m => m.Season == season)
            .SelectMany(m => new[]
            {
                (Team: m.Home, For: m.HomeGoals, Against: m.AwayGoals),
                (Team: m.Away, For: m.AwayGoals, Against: m.HomeGoals),
            });
        var deducted = Deductions.Where(d => d.Season == season).ToDictionary(d => d.Team, d => d.Points);

        var rows = sides
            .GroupBy(s => s.Team)
            .Select(g => new
            {
                Team = g.Key,
                Played = g.Count(),
                Won = g.Count(s => s.For > s.Against),
                Drawn = g.Count(s => s.For == s.Against),
                Lost = g.Count(s => s.For < s.Against),
                Scored = g.Sum(s => s.For),
                Difference = g.Sum(s => s.For - s.Against),
                Points = g.Sum(s => s.For > s.Against ? 3 : s.For == s.Against ? 1 : 0)
                    - deducted.GetValueOrDefault(g.Key),
            })
            .OrderByDescending(t => t.Points).ThenByDescending(t => t.Difference)
            .ThenByDescending(t => t.Scored).ThenBy(t => t.Team)
            .Select((t, i) => new TableRow(i + 1, t.Team, t.Team, t.Played, t.Won, t.Drawn, t.Lost,
                t.Difference, t.Points))
            .ToList();

        var notes = deducted.Where(d => rows.Any(r => r.Team == d.Key)).Select(d => $"{d.Key} had {d.Value} points taken off.").ToList();
        return new PastTable(season, rows, notes);
    }

    /// <summary>How two clubs have got on against each other, with the latest meetings first.</summary>
    public static HeadToHead Between(IEnumerable<HistoricMatch> matches, string first, string second, int recent = 10)
    {
        first = TeamNames.Normalise(first);
        second = TeamNames.Normalise(second);

        var meetings = matches
            .Where(m => (m.Home == first && m.Away == second) || (m.Home == second && m.Away == first))
            .OrderByDescending(m => m.Date)
            .ToList();
        var firstWins = meetings.Count(m => Winner(m) == first);
        var secondWins = meetings.Count(m => Winner(m) == second);

        return new HeadToHead(Seasons.First, meetings.Count, firstWins,
            meetings.Count - firstWins - secondWins, secondWins, meetings.Take(recent).ToList());
    }

    private static string? Winner(HistoricMatch m) =>
        m.HomeGoals > m.AwayGoals ? m.Home : m.AwayGoals > m.HomeGoals ? m.Away : null;
}
