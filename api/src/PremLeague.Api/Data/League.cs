namespace PremLeague.Api.Data;

public class League
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string JoinCode { get; set; }
    public List<LeagueMember> Members { get; set; } = [];
}

public class LeagueMember
{
    public int LeagueId { get; set; }
    public required string UserId { get; set; }

    public League? League { get; set; }
    public AppUser? User { get; set; }
}
