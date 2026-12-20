namespace PremLeague.Api.Data;

/// <summary>What an account keeps so it follows the player to another device: clubs and alert choices.</summary>
public class UserSettings
{
    public string UserId { get; set; } = "";
    public string Json { get; set; } = "{}";
    public DateTime UpdatedUtc { get; set; }
}
