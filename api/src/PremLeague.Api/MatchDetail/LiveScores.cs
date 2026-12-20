using System.Collections.Concurrent;
using PremLeague.Api.Competitions;
using PremLeague.Api.Competitions.Espn;
using PremLeague.Api.Data;

namespace PremLeague.Api.MatchDetail;

/// <summary>A match under way, or just over, as ESPN has it.</summary>
public record LiveScore(string Status, int? HomeScore, int? AwayScore, int? HomePenalties, int? AwayPenalties);

/// <summary>
/// football-data.org's free tier sends scores late, so while one of its matches should be on, the status and
/// score are taken from ESPN's scoreboard. Only what is served and notified changes: nothing is stored, and
/// once football-data.org says a match is over, its word stands. One request covers a league's whole day.
/// </summary>
public class LiveScores(IEspnMatches espn, TimeProvider clock, ILogger<LiveScores> logger)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestMatch = TimeSpan.FromHours(4);

    private sealed record Board(IReadOnlyList<EspnEvent> Events, IReadOnlyDictionary<string, CompetitionMatch> Matches);
    private sealed record Entry(Task<Board?> Board, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<(string, DateOnly), Entry> _boards = new();

    /// <summary>Whether ESPN is worth asking: kickoff has come, not long ago, and football-data.org hasn't finished it.</summary>
    public bool Covers(string competition, string status, DateTime kickoffUtc)
    {
        var age = clock.GetUtcNow().UtcDateTime - kickoffUtc;
        return status is not ("FINISHED" or "AWARDED") && age >= TimeSpan.Zero && age < LongestMatch
            && EspnParser.Leagues.ContainsKey(competition);
    }

    /// <summary>ESPN's status and score for the match, or null if it doesn't have it under way or over.</summary>
    public async Task<LiveScore?> FindAsync(string competition, DateTime kickoffUtc, IReadOnlyList<string?> home,
        IReadOnlyList<string?> away, CancellationToken ct)
    {
        var league = EspnParser.Leagues[competition];
        var day = DateOnly.FromDateTime(kickoffUtc);
        // ESPN files a late kick-off under its local date, which can be the day before
        foreach (var date in new[] { day, day.AddDays(-1) })
        {
            if (await BoardAsync(league, date, ct) is not { } board)
                continue;
            var found = EspnParser.Find(board.Events, kickoffUtc, home, away) ?? ByOneName(board.Events, kickoffUtc, home, away);
            if (found is null || !board.Matches.TryGetValue(found.Id, out var match))
                continue;

            return match.Status is "IN_PLAY" or "PAUSED" or "FINISHED"
                ? new LiveScore(match.Status, match.HomeScore, match.AwayScore, match.HomePenalties, match.AwayPenalties)
                : null;
        }

        return null;
    }

    /// <summary>
    /// Nicknames ("Atleti") don't match by words. A club plays one match at a time, so one matching name
    /// and the same kickoff is enough, as long as only one match fits.
    /// </summary>
    private static EspnEvent? ByOneName(IReadOnlyList<EspnEvent> events, DateTime kickoffUtc,
        IReadOnlyList<string?> home, IReadOnlyList<string?> away)
    {
        var fits = events
            .Where(e => Math.Abs((e.KickoffUtc - kickoffUtc).TotalMinutes) <= 5)
            .Where(e => TeamNames.Same(e.HomeNames, home) || TeamNames.Same(e.AwayNames, away))
            .Take(2).ToList();
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>Puts the live score on stored Premier League matches. They must not be tracked for saving.</summary>
    public async Task ApplyAsync(IEnumerable<Match> matches, CancellationToken ct)
    {
        foreach (var m in matches.Where(m => Covers("PL", m.Status, m.KickoffUtc)))
            if (await FindAsync("PL", m.KickoffUtc, [m.HomeTeam], [m.AwayTeam], ct) is { } live)
            {
                m.Status = live.Status;
                m.HomeScore = live.HomeScore;
                m.AwayScore = live.AwayScore;
            }
    }

    /// <summary>The same matches, with the live score on those under way. The originals are left alone.</summary>
    public async Task<IReadOnlyList<CompetitionMatch>> ApplyAsync(string competition,
        IReadOnlyList<CompetitionMatch> matches, CancellationToken ct)
    {
        var updated = new List<CompetitionMatch>(matches.Count);
        foreach (var m in matches)
            updated.Add(Covers(competition, m.Status, m.KickoffUtc)
                && await FindAsync(competition, m.KickoffUtc, [m.HomeTeam], [m.AwayTeam], ct) is { } live
                    ? m with
                    {
                        Status = live.Status, HomeScore = live.HomeScore, AwayScore = live.AwayScore,
                        HomePenalties = live.HomePenalties, AwayPenalties = live.AwayPenalties,
                    }
                    : m);
        return updated;
    }

    private Task<Board?> BoardAsync(string league, DateOnly day, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (_boards.TryGetValue((league, day), out var hit) && hit.Expires > now)
            return hit.Board.WaitAsync(ct);

        // Not the caller's token: others share this request, and the client has its own time limit
        var entry = _boards.AddOrUpdate((league, day), _ => new Entry(ReadAsync(league, day), now + KeepFor),
            (_, old) => old.Expires > now ? old : new Entry(ReadAsync(league, day), now + KeepFor));
        return entry.Board.WaitAsync(ct);
    }

    private async Task<Board?> ReadAsync(string league, DateOnly day)
    {
        try
        {
            if (await espn.GetScoreboardJsonAsync(league, day, CancellationToken.None) is not { } json)
                return null;

            return new Board(EspnParser.ParseScoreboard(json), EspnCompetitionParser.ParseDay(json, new Round("", ""))
                .GroupBy(m => $"{m.Id - EspnCompetitionParser.IdOffset}")
                .ToDictionary(g => g.Key, g => g.First()));
        }
        catch (Exception ex)
        {
            // Without ESPN the match keeps what football-data.org says
            logger.LogWarning(ex, "Could not read ESPN's scoreboard for {League}", league);
            return null;
        }
    }
}
