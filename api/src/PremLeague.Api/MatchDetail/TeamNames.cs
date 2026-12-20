using System.Globalization;
using System.Text;

namespace PremLeague.Api.MatchDetail;

/// <summary>Matches a club across services that spell it differently ("Brighton & Hove Albion FC" and "Brighton &amp; Hove Albion").</summary>
public static class TeamNames
{
    // Words that only say what kind of club it is
    private static readonly HashSet<string> Filler = new()
    {
        "fc", "afc", "cf", "ac", "as", "sc", "fk", "sv", "ssc", "us", "ud", "rc", "rcd", "cd", "ca", "club", "de", "da", "do",
        "the", "calcio", "sad", "bv", "vfb", "vfl", "tsg", "fsv", "1", "of", "and", "1899", "1846", "04", "05",
    };

    // The same word written differently
    private static readonly Dictionary<string, string> Spelling = new()
    {
        ["munchen"] = "munich", ["internazionale"] = "inter", ["koln"] = "cologne", ["wolverhampton"] = "wolves",
        ["saint"] = "st", ["germain"] = "germain", ["nottm"] = "nottingham", ["utd"] = "united", ["man"] = "manchester",
        ["spurs"] = "tottenham", ["barca"] = "barcelona", ["atleti"] = "atletico", ["gladbach"] = "monchengladbach", ["borussia"] = "borussia",
    };

    public static string[] Tokens(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return [];

        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : c == '&' ? ' ' : ' ');
        }

        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => Spelling.GetValueOrDefault(t, t))
            .Where(t => !Filler.Contains(t))
            .ToArray();
    }

    /// <summary>True when every word of the shorter name is in the longer ("Inter" in "Inter Milan").</summary>
    public static bool Same(string? a, string? b)
    {
        var x = Tokens(a);
        var y = Tokens(b);
        if (x.Length == 0 || y.Length == 0)
            return false;

        var (small, large) = x.Length <= y.Length ? (x, y) : (y, x);
        return small.All(large.Contains);
    }

    public static bool Same(IEnumerable<string?> a, IEnumerable<string?> b)
    {
        var right = b.ToList();
        return a.Any(x => right.Any(y => Same(x, y)));
    }
}
