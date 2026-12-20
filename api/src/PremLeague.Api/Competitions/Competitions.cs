using System.Collections.Concurrent;
using PremLeague.Api.Football;

namespace PremLeague.Api.Competitions;

/// <summary>A match in a competition other than the one players predict. It is never stored.</summary>
public record CompetitionMatch(int Id, string Round, string RoundName, DateTime KickoffUtc, string Status,
    string HomeTeam, string AwayTeam, int? HomeScore, int? AwayScore, int? HomePenalties, int? AwayPenalties);

/// <summary>A matchday ("5") or a knockout stage ("LAST_16").</summary>
public record Round(string Id, string Name);

public record CompetitionRound(string? Round, IReadOnlyList<Round> Rounds, IReadOnlyList<CompetitionMatch> Matches);

public interface ICompetitionSource
{
    Task<IReadOnlyList<CompetitionMatch>> GetCompetitionMatchesAsync(string competition, CancellationToken ct);
    Task<IReadOnlyList<TableRow>> GetTableAsync(string competition, CancellationToken ct);
}

public static class CompetitionList
{
    /// <summary>
    /// football-data.org codes the free key reaches. The Premier League isn't here: it is stored
    /// for predictions and keeps its own endpoints.
    /// </summary>
    public static readonly IReadOnlySet<string> Codes =
        new HashSet<string> { "ELC", "PD", "BL1", "SA", "FL1", "DED", "PPL", "BSA", "CL" };
}

public static class Rounds
{
    /// <summary>
    /// One round of a season, in playing order. Without <paramref name="wanted"/> it is the round
    /// of the next match to be played (or being played now), or the last one once all are over.
    /// </summary>
    public static CompetitionRound Pick(IReadOnlyList<CompetitionMatch> matches, string? wanted, DateTime nowUtc)
    {
        var rounds = matches
            .GroupBy(m => m.Round)
            // Matchdays by number, then knockout stages in the order they start
            .OrderBy(g => int.TryParse(g.Key, out var day) ? day : int.MaxValue)
            .ThenBy(g => g.Min(m => m.KickoffUtc))
            .Select(g => new Round(g.Key, g.First().RoundName))
            .ToList();

        var cutoff = nowUtc.AddHours(-3);
        wanted ??= matches
                .Where(m => m.KickoffUtc >= cutoff && m.Status is not ("POSTPONED" or "CANCELLED"))
                .MinBy(m => m.KickoffUtc)?.Round
            ?? matches.MaxBy(m => m.KickoffUtc)?.Round;

        return new CompetitionRound(wanted, rounds, matches
            .Where(m => m.Round == wanted)
            .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
            .ToList());
    }
}

/// <summary>A <see cref="SnapshotCache{T}"/> per competition, so one can't crowd out another.</summary>
public class CompetitionCache<T>(TimeProvider clock, ILogger<SnapshotCache<T>> logger)
{
    // football-data.org allows 10 requests a minute. Nine competitions, each asked for matches and
    // table once in this time, stays well under that.
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, SnapshotCache<T>> _caches = new();

    public Task<Snapshot<T>?> GetAsync(string competition,
        Func<string, CancellationToken, Task<IReadOnlyList<T>>> fetch, CancellationToken ct, TimeSpan? maxAge = null) =>
        _caches.GetOrAdd(competition, _ => new SnapshotCache<T>(clock, logger, KeepFor))
            .GetAsync(token => fetch(competition, token), ct, maxAge);
}
