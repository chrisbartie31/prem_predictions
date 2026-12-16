namespace PremLeague.Api.Data;

public class Prediction
{
    public required string UserId { get; set; }
    public int MatchId { get; set; }
    public int HomeGoals { get; set; }
    public int AwayGoals { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public AppUser? User { get; set; }
    public Match? Match { get; set; }
}
