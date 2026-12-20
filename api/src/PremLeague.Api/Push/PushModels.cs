using Microsoft.EntityFrameworkCore;

namespace PremLeague.Api.Push;

/// <summary>A browser's Web Push subscription and what its owner wants to hear about. No account is involved.</summary>
public class PushSubscription
{
    public Guid Id { get; set; }
    /// <summary>The push service's address for this browser. Unique: subscribing again updates the row.</summary>
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    /// <summary>Favourite team names as the API writes them ("Arsenal FC"), one per line.</summary>
    public string Teams { get; set; } = "";
    /// <summary>Codes of the leagues the followed clubs play in ("PD"), one per line. The Premier League is always covered.</summary>
    public string Leagues { get; set; } = "";
    /// <summary>Single matches asked about, whoever is playing ("PD:12345"), one per line.</summary>
    public string Matches { get; set; } = "";
    public bool Kickoff { get; set; } = true;
    public bool Goal { get; set; } = true;
    public bool FullTime { get; set; } = true;
    public bool Lineups { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public IReadOnlyList<string> TeamList => Lines(Teams);
    public IReadOnlyList<string> LeagueList => Lines(Leagues);
    public IReadOnlyList<string> MatchList => Lines(Matches);

    private static string[] Lines(string value) => value.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public bool Wants(string eventKind) => eventKind switch
    {
        PushEvents.Kickoff => Kickoff,
        PushEvents.Goal => Goal,
        PushEvents.FullTime => FullTime,
        PushEvents.Lineups => Lineups,
        _ => false,
    };

    public bool Follows(params string[] teams) =>
        TeamList.Any(t => teams.Contains(t, StringComparer.OrdinalIgnoreCase));

    public static string MatchKey(string competition, int matchId) => $"{competition}:{matchId}";

    /// <summary>
    /// Whether this match is one to tell them about: chosen on its own, or a followed club playing in one of
    /// their leagues. Clubs elsewhere with the same name don't count.
    /// </summary>
    public bool Cares(PushMatch match) =>
        MatchList.Contains(MatchKey(match.Competition, match.Id))
        || (match.Competition == "PL" || LeagueList.Contains(match.Competition)) && Follows(match.HomeTeam, match.AwayTeam);
}

/// <summary>
/// What has already been sent (or deliberately skipped) for a match, so a restart or deploy never sends it twice.
/// </summary>
public class SentNotification
{
    public long Id { get; set; }
    public required string Competition { get; set; }
    /// <summary>0 for the per-competition "first run done" marker.</summary>
    public int MatchId { get; set; }
    public required string Event { get; set; }
    /// <summary>The score at the time ("2-1"), empty for kick-off.</summary>
    public string Score { get; set; } = "";
    public DateTime SentUtc { get; set; }
}

public static class PushEvents
{
    public const string Kickoff = "kickoff";
    public const string Goal = "goal";
    public const string FullTime = "fullTime";
    public const string Lineups = "lineups";
    /// <summary>Marks that a competition's existing matches were recorded silently after deploy.</summary>
    public const string Seeded = "seeded";
}

public static class PushModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        var subscription = modelBuilder.Entity<PushSubscription>();
        subscription.Property(s => s.Endpoint).HasMaxLength(PushLimits.MaxEndpoint);
        subscription.Property(s => s.P256dh).HasMaxLength(128);
        subscription.Property(s => s.Auth).HasMaxLength(64);
        subscription.Property(s => s.Teams).HasMaxLength(PushLimits.MaxTeams * (PushLimits.MaxTeamName + 1));
        subscription.Property(s => s.Leagues).HasMaxLength(PushLimits.MaxLeagues * 11);
        subscription.Property(s => s.Matches).HasMaxLength(PushLimits.MaxMatches * 24);
        subscription.HasIndex(s => s.Endpoint).IsUnique();

        var sent = modelBuilder.Entity<SentNotification>();
        sent.Property(s => s.Competition).HasMaxLength(10);
        sent.Property(s => s.Event).HasMaxLength(20);
        sent.Property(s => s.Score).HasMaxLength(20);
        sent.HasIndex(s => new { s.Competition, s.MatchId, s.Event, s.Score }).IsUnique();
    }
}
