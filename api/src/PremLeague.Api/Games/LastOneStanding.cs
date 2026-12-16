using PremLeague.Api.Data;

namespace PremLeague.Api.Games;

public enum PickResult { Pending, Won, Drew, Lost, Void }

/// <summary>A gameweek as the game sees it: the matches that count, and when picks close.</summary>
public record GameWeek(int Number, DateTime DeadlineUtc, bool Locked, IReadOnlyList<Match> Matches)
{
    public Match? MatchFor(string team) => Matches.FirstOrDefault(m => m.HomeTeam == team || m.AwayTeam == team);

    public PickResult ResultFor(string team)
    {
        // Postponed or moved to another week, so no longer one of this week's matches
        if (MatchFor(team) is not { } match)
            return PickResult.Void;
        if (match.Status is not ("FINISHED" or "AWARDED") || match.HomeScore is not { } home || match.AwayScore is not { } away)
            return PickResult.Pending;
        if (home == away)
            return PickResult.Drew;
        return home > away == (match.HomeTeam == team) ? PickResult.Won : PickResult.Lost;
    }
}

public record RoundWin(int Round, int Gameweek, string UserId);

/// <summary>The round being played.</summary>
public class Round(int number, int startGameweek, IEnumerable<string> entrants)
{
    public int Number { get; } = number;
    public int StartGameweek { get; } = startGameweek;
    public HashSet<string> Entrants { get; } = [.. entrants];
    public HashSet<string> Alive { get; } = [.. entrants];
    /// <summary>The gameweek each eliminated player went out in.</summary>
    public Dictionary<string, int> Out { get; } = [];
}

/// <summary>
/// The rules of one league's Last one standing:
/// pick a team each week, and only a win keeps you in; no team twice in a round;
/// the last one in wins, and a new round starts the next week.
/// </summary>
public class LastOneStanding
{
    public const int PlayersNeeded = 2;
    /// <summary>A round nobody has picked in for this many gameweeks is dropped, so a new one can start.</summary>
    public const int AbandonedAfter = 3;
    // A match this far from the rest of its gameweek has been rearranged
    private static readonly TimeSpan MovedAfter = TimeSpan.FromDays(4);

    private readonly ILookup<string, LastOneStandingPick> _picks;
    private readonly int _teams;

    public IReadOnlyList<GameWeek> Weeks { get; }
    /// <summary>Null between rounds: the next week with enough picks starts one.</summary>
    public Round? Current { get; private set; }
    public List<RoundWin> Wins { get; } = [];

    /// <summary>The week picks are being taken for. Null once the season is over.</summary>
    public GameWeek? Open => Weeks.FirstOrDefault(w => !w.Locked);

    public LastOneStanding(IReadOnlyList<Match> matches, IReadOnlyList<LastOneStandingPick> picks, DateTime nowUtc)
    {
        _picks = picks.ToLookup(p => p.UserId);
        _teams = matches.Select(m => m.HomeTeam).Concat(matches.Select(m => m.AwayTeam)).Distinct().Count();
        Weeks = BuildWeeks(matches, nowUtc);
        Play(picks);
    }

    private static List<GameWeek> BuildWeeks(IReadOnlyList<Match> matches, DateTime nowUtc) => matches
        .GroupBy(m => m.Gameweek)
        .OrderBy(g => g.Key)
        .Select(g =>
        {
            var kickoffs = g.Select(m => m.KickoffUtc).Order().ToList();
            var typical = kickoffs[kickoffs.Count / 2];
            var counting = g
                .Where(m => m.Status is not ("POSTPONED" or "CANCELLED") && (m.KickoffUtc - typical).Duration() <= MovedAfter)
                .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
                .ToList();
            if (counting.Count == 0)
                return null;

            var deadline = counting[0].KickoffUtc;
            // The status check covers matches that start early
            var locked = nowUtc >= deadline || counting.Any(m => m.Status is not ("SCHEDULED" or "TIMED"));
            return new GameWeek(g.Key, deadline, locked, counting);
        })
        .OfType<GameWeek>()
        .ToList();

    private void Play(IReadOnlyList<LastOneStandingPick> picks)
    {
        var byWeek = picks.ToLookup(p => p.Gameweek);
        var quiet = 0;

        foreach (var week in Weeks.TakeWhile(w => w.Locked))
        {
            var thisWeek = byWeek[week.Number].ToDictionary(p => p.UserId, p => p.Team);

            if (Current is null)
            {
                if (thisWeek.Count < PlayersNeeded)
                    continue;
                Current = new Round(Wins.Count + 1, week.Number, thisWeek.Keys);
                quiet = 0;
            }

            var results = Current.Alive.ToDictionary(id => id,
                id => thisWeek.TryGetValue(id, out var team) ? week.ResultFor(team) : (PickResult?)null);

            // Nothing is decided until every result is in
            if (results.ContainsValue(PickResult.Pending))
                break;

            quiet = results.Values.All(r => r is null) ? quiet + 1 : 0;
            if (quiet >= AbandonedAfter)
            {
                Current = null;
                continue;
            }

            var survivors = results.Where(r => r.Value is PickResult.Won or PickResult.Void).Select(r => r.Key).ToList();

            // Everyone left went out together, so they all stay in
            if (survivors.Count == 0)
                continue;

            foreach (var id in Current.Alive.Except(survivors).ToList())
            {
                Current.Alive.Remove(id);
                Current.Out[id] = week.Number;
            }

            if (survivors.Count == 1)
            {
                Wins.Add(new RoundWin(Current.Number, week.Number, survivors[0]));
                Current = null;
            }
        }
    }

    /// <summary>
    /// Teams this player can't pick for the given week. A postponed pick doesn't count, and someone who has
    /// used every team starts again.
    /// </summary>
    public IReadOnlySet<string> UsedBy(string userId, int gameweek)
    {
        var used = new HashSet<string>();
        if (Current is null)
            return used;

        var earlier = _picks[userId]
            .Where(p => p.Gameweek >= Current.StartGameweek && p.Gameweek < gameweek)
            .OrderBy(p => p.Gameweek);

        foreach (var pick in earlier)
        {
            if (Weeks.FirstOrDefault(w => w.Number == pick.Gameweek) is not { } week
                || week.ResultFor(pick.Team) == PickResult.Void)
                continue;

            used.Add(pick.Team);
            if (used.Count >= _teams)
                used.Clear();
        }

        return used;
    }
}
