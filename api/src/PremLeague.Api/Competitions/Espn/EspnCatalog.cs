namespace PremLeague.Api.Competitions.Espn;

/// <summary>A competition read from ESPN. <paramref name="Top"/> and <paramref name="Down"/> are how many places at each end of the table count (promotion or European, relegation).</summary>
public record EspnCompetition(string Code, string Slug, string Country, string Name, int Top, int Down, bool Cup = false);

/// <summary>What the app shows in its league picker: <c>GET /api/competitions</c>.</summary>
/// <param name="HasTable">False for cups: they have rounds and matches but no league table.</param>
public record CompetitionInfo(string Code, string Country, string Name, int Top, int Down, bool HasTable = true);

public static class EspnCatalog
{
    /// <summary>
    /// Competitions ESPN has a working scoreboard for. Not here: 3. Liga, Liga Portugal 2, Serie C, Primera
    /// Federación, Ligue 3 / National, Challenger Pro League, J2, 1. Lig and Poland (ESPN has no feed), Scottish
    /// Leagues One and Two, Tweede Divisie and the Swiss Super League (ESPN's data is a season behind), and
    /// Argentina, Colombia and Uruguay (zones and play-off phases, not one table).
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

        // Second batch: more divisions...
        new("NL", "eng.5", "England", "National League", 1, 4),
        new("SCO2", "sco.2", "Scotland", "Championship", 1, 1),
        new("MEX2", "mex.2", "Mexico", "Liga de Expansión MX", 8, 0),
        new("USL", "usa.usl.1", "USA", "USL Championship", 8, 0),
        new("USL1", "usa.usl.l1", "USA", "USL League One", 8, 0),
        new("BSB", "bra.2", "Brazil", "Brazil Série B", 4, 4),
        // ...more countries...
        new("KSA1", "ksa.1", "Saudi Arabia", "Saudi Pro League", 3, 3),
        new("AUS1", "aus.1", "Australia", "A-League", 6, 0),
        new("AUT1", "aut.1", "Austria", "Bundesliga", 3, 1),
        new("DEN1", "den.1", "Denmark", "Superliga", 3, 2),
        new("SWE1", "swe.1", "Sweden", "Allsvenskan", 3, 2),
        new("NOR1", "nor.1", "Norway", "Eliteserien", 3, 2),
        new("GRE1", "gre.1", "Greece", "Super League", 4, 2),
        new("CHI1", "chi.1", "Chile", "Primera División", 4, 2),

        // ...and the domestic cups. A cup has rounds and matches but no table.
        new("FAC", "eng.fa", "England", "FA Cup", 0, 0, Cup: true),
        new("EFLC", "eng.league_cup", "England", "EFL Cup", 0, 0, Cup: true),
        new("SCC", "sco.tennents", "Scotland", "Scottish Cup", 0, 0, Cup: true),
        new("DFB", "ger.dfb_pokal", "Germany", "DFB-Pokal", 0, 0, Cup: true),
        new("CDR", "esp.copa_del_rey", "Spain", "Copa del Rey", 0, 0, Cup: true),
        new("CIT", "ita.coppa_italia", "Italy", "Coppa Italia", 0, 0, Cup: true),
        new("CDF", "fra.coupe_de_france", "France", "Coupe de France", 0, 0, Cup: true),
        new("KNVB", "ned.cup", "Netherlands", "KNVB Cup", 0, 0, Cup: true),
        new("TAP", "por.taca.portugal", "Portugal", "Taça de Portugal", 0, 0, Cup: true),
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
        FootballData.Concat(All.Select(c => new CompetitionInfo(c.Code, c.Country, c.Name, c.Top, c.Down, !c.Cup)))
            .GroupBy(c => c.Country) // keeps countries in the order they first appear, and a country's leagues in order
            .SelectMany(g => g)
            .ToList();
}
