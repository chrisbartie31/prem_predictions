namespace PremLeague.Api.MatchDetail;

/// <summary>Everything known about one match. Parts no source could supply are left out of the JSON.</summary>
public record MatchDetail(
    int Id,
    string Competition,
    string Status,
    DateTime KickoffUtc,
    string HomeTeam,
    string AwayTeam,
    int? HomeScore,
    int? AwayScore,
    IReadOnlyList<MatchEvent>? Events,
    MatchLineups? Lineups,
    IReadOnlyList<StatRow>? Stats,
    IReadOnlyList<string> Sources);

/// <summary>
/// One thing that happened, in time order. <paramref name="Type"/> is goal, penaltyGoal, ownGoal,
/// yellowCard, secondYellow, redCard or substitution. <paramref name="Side"/> is "home" or "away" (for a goal,
/// the side it counts for). A substitution has the player coming on in <paramref name="Player"/>
/// and the one going off in <paramref name="PlayerOff"/>.
/// </summary>
public record MatchEvent(string Type, string Side, int Minute, int? Extra, string Clock, string Player,
    string? Assist = null, string? PlayerOff = null);

public record MatchLineups(Lineup? Home, Lineup? Away);

public record Lineup(string? Formation, string? Coach, IReadOnlyList<LineupPlayer> Starters,
    IReadOnlyList<LineupPlayer> Substitutes);

/// <summary>Position is GK, DF, MF or FW when it can be told.</summary>
public record LineupPlayer(string Name, int? ShirtNumber, string? Position, string? PositionDetail = null,
    bool? SubbedOn = null, bool? SubbedOff = null);

/// <summary>A statistic for both sides, e.g. possession 54 to 46. Values are plain numbers.</summary>
public record StatRow(string Key, string Label, double Home, double Away);
