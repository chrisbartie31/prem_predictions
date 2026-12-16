namespace PremLeague.Api.Data;

/// <summary>
/// The team one player backed in one league for one gameweek. Rounds, who is still in and who won are
/// all worked out from these and the results, so there is no game state to keep in step.
/// </summary>
public class LastOneStandingPick
{
    public int LeagueId { get; set; }
    public required string UserId { get; set; }
    public int Gameweek { get; set; }
    public required string Team { get; set; }

    public League? League { get; set; }
    public AppUser? User { get; set; }
}
