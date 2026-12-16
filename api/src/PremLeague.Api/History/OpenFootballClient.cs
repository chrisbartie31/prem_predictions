using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace PremLeague.Api.History;

/// <summary>
/// Reads past results from openfootball (public domain, on GitHub). Seasons up to 2009-10 are
/// only published as text; later ones also as JSON.
/// </summary>
public partial class OpenFootballClient(HttpClient http)
{
    private const string Text = "openfootball/england/master/";
    private const string Json = "openfootball/football.json/master/";

    public async Task<IReadOnlyList<HistoricMatch>> GetSeasonAsync(int season, CancellationToken ct)
    {
        var label = Seasons.Label(season);

        if (season < 2010)
        {
            var folder = season < 2000 ? $"archive/1990s/{label}" : label;
            return ParseText(season, await http.GetStringAsync($"{Text}{folder}/1-premierleague.txt", ct));
        }

        var file = await http.GetFromJsonAsync<SeasonFile>($"{Json}{label}/en.1.json", ct)
            ?? throw new InvalidOperationException($"openfootball returned nothing for {label}.");

        return file.Matches
            .Where(m => m.Score?.Ft is { Length: 2 })
            .Select(m => new HistoricMatch(season, m.Date, TeamNames.Normalise(m.Team1),
                TeamNames.Normalise(m.Team2), m.Score!.Ft![0], m.Score.Ft[1]))
            .ToList();
    }

    /// <summary>
    /// Reads openfootball's text layout: a date line such as "Sat Aug 15", then one line per match,
    /// "15:00  Home  2-4 (1-0)  Away", with the time and half-time score optional.
    /// </summary>
    public static IReadOnlyList<HistoricMatch> ParseText(int season, string text)
    {
        var matches = new List<HistoricMatch>();
        var date = new DateOnly(season, 8, 1);

        foreach (var line in text.Split('\n'))
        {
            if (DateLine().Match(line.TrimEnd()) is { Success: true } day)
            {
                var month = Array.IndexOf(Months, day.Groups[1].Value) + 1;
                date = new DateOnly(month >= 7 ? season : season + 1, month, int.Parse(day.Groups[2].Value));
            }
            else if (MatchLine().Match(line.TrimEnd()) is { Success: true } m)
            {
                matches.Add(new HistoricMatch(season, date,
                    TeamNames.Normalise(m.Groups["home"].Value), TeamNames.Normalise(m.Groups["away"].Value),
                    int.Parse(m.Groups["hg"].Value), int.Parse(m.Groups["ag"].Value)));
            }
        }

        return matches;
    }

    private static readonly string[] Months =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    [GeneratedRegex(@"^(?:Mon|Tue|Wed|Thu|Fri|Sat|Sun) (Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d{1,2})\b")]
    private static partial Regex DateLine();

    [GeneratedRegex(@"^\s+(?:\d{1,2}[.:]\d\d\s+)?(?<home>\S.*?)\s{2,}(?<hg>\d+)-(?<ag>\d+)(?:\s+\(\d+-\d+\))?\s+(?<away>\S.*?)$")]
    private static partial Regex MatchLine();

    private record SeasonFile(List<FileMatch> Matches);
    private record FileMatch(DateOnly Date, string Team1, string Team2, FileScore? Score);
    private record FileScore(int[]? Ft);
}
