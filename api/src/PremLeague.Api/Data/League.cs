namespace PremLeague.Api.Data;

public class League
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string JoinCode { get; set; }
    /// <summary>The member who can delete the league. Null only if it was never recorded.</summary>
    public string? OwnerId { get; set; }
    public List<LeagueMember> Members { get; set; } = [];
}

public class LeagueMember
{
    public int LeagueId { get; set; }
    public required string UserId { get; set; }
    /// <summary>When they joined. Null for memberships from before it was recorded, which count as the longest standing.</summary>
    public DateTime? JoinedUtc { get; set; }

    public League? League { get; set; }
    public AppUser? User { get; set; }
}
