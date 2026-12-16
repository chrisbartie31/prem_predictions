using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Games;

/// <summary>Holds no email or user id, because the whole league sees it.</summary>
public record GameView(RoundView? Round, WinnerView? LastWinner, PickView? Pick, IReadOnlyList<PlayerView> Players);
public record RoundView(int Number, int StartGameweek);
public record WinnerView(string Name, bool IsYou, int Round, int Gameweek);
/// <summary>The week open for picks. Blocked is "out" or "waiting" when this player can't pick.</summary>
public record PickView(int Gameweek, DateTime DeadlineUtc, string? Team, string? Blocked, IReadOnlyList<TeamOption> Options);
public record TeamOption(string Team, string Opponent, bool Home, DateTime KickoffUtc, bool Used);
/// <summary>Status is "in", "out" or "waiting". Picks are only those whose deadline has passed.</summary>
public record PlayerView(string Name, bool IsYou, int RoundsWon, string Status, int? OutGameweek, IReadOnlyList<PastPick> Picks);
public record PastPick(int Gameweek, string Team, string Result);

public enum PickSaveResult { Saved, Closed, Out, Waiting, UnknownTeam, TeamUsed }

public class LastOneStandingService(LeagueDbContext db, TimeProvider clock)
{
    public const string Out = "out", Waiting = "waiting", In = "in";

    /// <summary>The league's game as one member sees it. Check membership before calling.</summary>
    public async Task<GameView> ViewAsync(int leagueId, string viewerId, CancellationToken ct = default)
    {
        var (game, picks) = await LoadAsync(leagueId, ct);

        // Past winners may have left the league, so their names are looked up too
        var winners = game.Wins.Select(w => w.UserId).ToList();
        var people = await db.Users
            .Where(u => u.DisplayName != null)
            .Where(u => winners.Contains(u.Id) || db.LeagueMembers.Any(m => m.LeagueId == leagueId && m.UserId == u.Id))
            .Select(u => new
            {
                u.Id,
                Name = u.DisplayName!,
                Member = db.LeagueMembers.Any(m => m.LeagueId == leagueId && m.UserId == u.Id),
            })
            .ToListAsync(ct);

        var players = people
            .Where(p => p.Member)
            .Select(p => new PlayerView(
                p.Name,
                p.Id == viewerId,
                game.Wins.Count(w => w.UserId == p.Id),
                StatusOf(game, p.Id),
                game.Current is { } round && round.Out.TryGetValue(p.Id, out var week) ? week : null,
                PastPicks(game, picks, p.Id)))
            .OrderByDescending(p => p.RoundsWon)
            .ThenBy(p => p.Status switch { In => 0, Out => 1, _ => 2 })
            .ThenByDescending(p => p.OutGameweek)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lastWinner = game.Wins.LastOrDefault() is { } win
            && people.FirstOrDefault(p => p.Id == win.UserId) is { } winner
                ? new WinnerView(winner.Name, winner.Id == viewerId, win.Round, win.Gameweek)
                : null;

        return new GameView(
            game.Current is { } current ? new RoundView(current.Number, current.StartGameweek) : null,
            lastWinner,
            PickFor(game, picks, viewerId),
            players);
    }

    /// <summary>
    /// Saves or changes this week's pick. The gameweek is the one the player was looking at, so a pick made
    /// as the deadline passes is refused rather than moved to the following week.
    /// </summary>
    public async Task<PickSaveResult> PickAsync(int leagueId, string userId, int gameweek, string team,
        CancellationToken ct = default)
    {
        var (game, _) = await LoadAsync(leagueId, ct);

        if (game.Open is not { } open || open.Number != gameweek)
            return PickSaveResult.Closed;
        if (BlockedFrom(game, userId) is { } blocked)
            return blocked == Out ? PickSaveResult.Out : PickSaveResult.Waiting;
        if (open.MatchFor(team) is null)
            return PickSaveResult.UnknownTeam;
        if (game.UsedBy(userId, gameweek).Contains(team))
            return PickSaveResult.TeamUsed;

        var pick = await db.LastOneStandingPicks.FindAsync([leagueId, userId, gameweek], ct);
        if (pick is null)
            db.LastOneStandingPicks.Add(new LastOneStandingPick
                { LeagueId = leagueId, UserId = userId, Gameweek = gameweek, Team = team });
        else
            pick.Team = team;

        await db.SaveChangesAsync(ct);
        return PickSaveResult.Saved;
    }

    private async Task<(LastOneStanding, List<LastOneStandingPick>)> LoadAsync(int leagueId, CancellationToken ct)
    {
        var matches = await db.Matches.AsNoTracking().ToListAsync(ct);
        var picks = await db.LastOneStandingPicks.AsNoTracking().Where(p => p.LeagueId == leagueId).ToListAsync(ct);
        return (new LastOneStanding(matches, picks, clock.GetUtcNow().UtcDateTime), picks);
    }

    private static string StatusOf(LastOneStanding game, string userId) =>
        game.Current is not { } round ? Waiting
        : round.Alive.Contains(userId) ? In
        : round.Out.ContainsKey(userId) ? Out
        : Waiting;

    /// <summary>Why this player can't pick while a round is on, or null if they can.</summary>
    private static string? BlockedFrom(LastOneStanding game, string userId)
    {
        var status = StatusOf(game, userId);
        return game.Current is null || status == In ? null : status;
    }

    private static PickView? PickFor(LastOneStanding game, List<LastOneStandingPick> picks, string viewerId)
    {
        if (game.Open is not { } week)
            return null;

        var used = game.UsedBy(viewerId, week.Number);
        var options = week.Matches
            .SelectMany(m => new[]
            {
                new TeamOption(m.HomeTeam, m.AwayTeam, true, m.KickoffUtc, used.Contains(m.HomeTeam)),
                new TeamOption(m.AwayTeam, m.HomeTeam, false, m.KickoffUtc, used.Contains(m.AwayTeam)),
            })
            .OrderBy(o => o.Team, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PickView(
            week.Number,
            week.DeadlineUtc,
            picks.FirstOrDefault(p => p.UserId == viewerId && p.Gameweek == week.Number)?.Team,
            BlockedFrom(game, viewerId),
            options);
    }

    private static List<PastPick> PastPicks(LastOneStanding game, List<LastOneStandingPick> picks, string userId)
    {
        if (game.Current is not { } round || !round.Entrants.Contains(userId))
            return [];

        // Nothing after the week a player went out: those picks no longer count
        var last = round.Out.TryGetValue(userId, out var week) ? week : int.MaxValue;

        return picks
            .Where(p => p.UserId == userId && p.Gameweek >= round.StartGameweek && p.Gameweek <= last)
            .Join(game.Weeks.Where(w => w.Locked), p => p.Gameweek, w => w.Number,
                (p, w) => new PastPick(p.Gameweek, p.Team, w.ResultFor(p.Team).ToString().ToLowerInvariant()))
            .OrderBy(p => p.Gameweek)
            .ToList();
    }
}
