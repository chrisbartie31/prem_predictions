namespace PremLeague.Api.Data;

public class Match
{
    /// <summary>The football-data.org match id, so re-imports update instead of duplicating.</summary>
    public int Id { get; set; }
    public int Gameweek { get; set; }
    public DateTime KickoffUtc { get; set; }
    public required string Status { get; set; }
    public required string HomeTeam { get; set; }
    public required string AwayTeam { get; set; }
    public int? HomeScore { get; set; }
    public int? AwayScore { get; set; }
}
