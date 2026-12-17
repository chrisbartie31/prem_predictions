namespace PremLeague.Api.Competitions.Espn;

/// <summary>A competition read from ESPN. <paramref name="Top"/> and <paramref name="Down"/> are how many places at each end of the table count (promotion or European, relegation).</summary>
public record EspnCompetition(string Code, string Slug, string Country, string Name, int Top, int Down);

/// <summary>What the app shows in its league picker: <c>GET /api/competitions</c>.</summary>
public record CompetitionInfo(string Code, string Country, string Name, int Top, int Down);

public static class EspnCatalog
{
    /// <summary>
    /// Competitions ESPN has a working scoreboard and table for. ger.3 (3. Liga) and por.2 (Liga Portugal 2)
    /// aren't on ESPN at all, and Argentina's table is two separate zones plus play-offs, so none of them is here.
    /// </summary>
    public static readonly IReadOnlyList<EspnCompetition> All =
    [
        new("L1", "eng.3", "England", "League One", 2, 4),
        new("L2", "eng.4", "England", "League Two", 3, 2),
        new("ESP2", "esp.2", "Spain", "Segunda División", 2, 4),
        new("BL2", "ger.2", "Germany", "2. Bundesliga", 2, 3),
        new("SB", "ita.2", "Italy", "Serie B", 2, 3),
        new("FR2", "fra.2", "France", "Ligue 2", 2, 3),
        new("NED2", "ned.2", "Netherlands", "Eerste Divisie", 2, 0),
        new("SCO1", "sco.1", "Scotland", "Premiership", 2, 1),
        new("BEL1", "bel.1", "Belgium", "Pro League", 4, 0),
        new("TUR1", "tur.1", "Turkey", "Süper Lig", 4, 3),
        new("MLS", "usa.1", "USA", "MLS", 0, 0),
        new("MEX1", "mex.1", "Mexico", "Liga MX", 8, 0),
        new("JPN1", "jpn.1", "Japan", "J1 League", 3, 3),
    ];

    public static EspnCompetition? Find(string? code) =>
        All.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>The football-data.org competitions, as the app has always listed them.</summary>
    private static readonly CompetitionInfo[] FootballData =
    [
        new("PL", "England", "Premier League", 4, 3),
        new("ELC", "England", "Championship", 2, 3),
        new("PD", "Spain", "La Liga", 4, 3),
        new("BL1", "Germany", "Bundesliga", 4, 3),
        new("SA", "Italy", "Serie A", 4, 3),
        new("FL1", "France", "Ligue 1", 4, 3),
        new("DED", "Netherlands", "Eredivisie", 3, 3),
        new("PPL", "Portugal", "Primeira Liga", 3, 3),
        new("BSA", "Brazil", "Brazil Série A", 4, 4),
        // In the league phase the top eight go straight through and the bottom twelve go out
        new("CL", "Europe", "Champions League", 8, 12),
    ];

    /// <summary>Every competition, best-known leagues first and each country's divisions together.</summary>
    public static IReadOnlyList<CompetitionInfo> Everything { get; } =
        FootballData.Concat(All.Select(c => new CompetitionInfo(c.Code, c.Country, c.Name, c.Top, c.Down)))
            .GroupBy(c => c.Country) // keeps countries in the order they first appear, and a country's leagues in order
            .SelectMany(g => g)
            .ToList();
}
