using System.Collections.Concurrent;
using System.Text.Json;
using PremLeague.Api.Competitions.Espn;

namespace PremLeague.Api.MatchDetail;

public enum DetailOutcome { Found, NotFound, Unavailable }

public record DetailResult(DetailOutcome Outcome, MatchDetail? Detail = null);

/// <summary>
/// Builds a match's summary, lineups and statistics. football-data.org is asked first (one request, and it
/// also says who played and when); whatever its free tier leaves out is filled in from ESPN. Results are
/// kept in memory: half a minute while a match is on, hours once it is over.
/// </summary>
public class MatchDetailService(IFootballDataMatches footballData, IEspnMatches espn, TimeProvider clock,
    ILogger<MatchDetailService> logger, LiveScores? liveScores = null)
{
    public static readonly TimeSpan LiveFor = TimeSpan.FromSeconds(30);
    /// <summary>football-data.org allows few requests, so its part of a live match is asked for less often.</summary>
    public static readonly TimeSpan FootballDataFor = TimeSpan.FromMinutes(1);
    /// <summary>Teams are named about an hour before kickoff, so that is when lineups are looked for.</summary>
    public static readonly TimeSpan LineupsFrom = TimeSpan.FromMinutes(75);
    public static readonly TimeSpan FinishedFor = TimeSpan.FromHours(6);
    public static readonly TimeSpan IncompleteFor = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan UpcomingFor = TimeSpan.FromMinutes(5);

    private sealed record Entry(DetailResult Result, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<int, Entry> _cache = new();
    // One per match, so a slow feed for one match doesn't hold up every other match page
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<int, (string Json, DateTimeOffset Expires)> _liveFootballData = new();

    public async Task<DetailResult> GetAsync(int id, CancellationToken ct)
    {
        if (_cache.TryGetValue(id, out var hit) && hit.Expires > clock.GetUtcNow())
            return hit.Result;

        var gate = _gates.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        // While someone else refreshes this match, the copy from a moment ago will do
        if (!await gate.WaitAsync(0, ct))
        {
            if (hit is { Result.Outcome: DetailOutcome.Found })
                return hit.Result;
            await gate.WaitAsync(ct);
        }

        try
        {
            // Someone else may have just fetched it
            if (_cache.TryGetValue(id, out hit) && hit.Expires > clock.GetUtcNow())
                return hit.Result;

            try
            {
                var (result, keepFor) = await BuildAsync(id, ct);
                _cache[id] = new Entry(result, clock.GetUtcNow() + keepFor);
                return result;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && ex is MatchSourceUnavailableException or HttpRequestException or JsonException or TaskCanceledException)
            {
                logger.LogWarning(ex, "Could not read match {Id}", id);
                // An out-of-date copy is better than none
                return hit is { Result.Outcome: DetailOutcome.Found } ? hit.Result : new DetailResult(DetailOutcome.Unavailable);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(DetailResult, TimeSpan)> BuildAsync(int id, CancellationToken ct)
    {
        // ESPN's own matches (the ESPN competitions) are never in football-data.org
        if (id >= EspnCompetitionParser.IdOffset)
            return await BuildEspnAsync(id, ct);

        var json = _liveFootballData.TryGetValue(id, out var kept) && kept.Expires > clock.GetUtcNow()
            ? kept.Json
            : await footballData.GetMatchJsonAsync(id, ct);
        if (json is null)
            return (new DetailResult(DetailOutcome.NotFound), UpcomingFor);

        var fd = FootballDataParser.Parse(json) ?? throw new JsonException("Unexpected football-data.org match.");
        if ((IsLive(fd.Status) || fd.Status is "TIMED" or "SCHEDULED" && NearKickoff(fd.KickoffUtc))
            && !(kept.Expires > clock.GetUtcNow()))
            _liveFootballData[id] = (json, clock.GetUtcNow() + FootballDataFor);

        var (status, homeScore, awayScore) = (fd.Status, fd.HomeScore, fd.AwayScore);
        if (liveScores is not null && liveScores.Covers(fd.CompetitionCode, status, fd.KickoffUtc)
            && await liveScores.FindAsync(fd.CompetitionCode, fd.KickoffUtc, fd.HomeNames.ToList(), fd.AwayNames.ToList(), ct) is { } live)
            (status, homeScore, awayScore) = (live.Status, live.HomeScore, live.AwayScore);

        var started = IsLive(status) || status is "FINISHED" or "AWARDED";
        var lineupsDue = !started && status is "TIMED" or "SCHEDULED" && NearKickoff(fd.KickoffUtc);

        var events = fd.Events.Count > 0 ? fd.Events : null;
        var lineups = fd.Lineups;
        var stats = fd.Stats.Count > 0 ? fd.Stats : null;
        var sources = new List<string> { "football-data.org" };

        // Goals are what a summary can't do without: if the scoreline says more than the goals listed, ESPN's list is better
        var goalsKnown = fd.Events.Count(e => e.Type is "goal" or "penaltyGoal" or "ownGoal");
        var goalsExpected = (homeScore ?? 0) + (awayScore ?? 0);
        var needsEspn = started && (goalsKnown != goalsExpected || events is null || lineups is null || stats is null)
            || lineupsDue && lineups is null;

        EspnSummary? extra = null;
        if (needsEspn && EspnParser.Leagues.TryGetValue(fd.CompetitionCode, out var league))
            extra = await TryEspnAsync(league, fd, ct);

        // Before kickoff only the teams mean anything: ESPN's figures then are about other matches
        if (extra is not null && !started)
            extra = new EspnSummary([], Named(extra.Lineups), []);

        if (extra is not null)
        {
            var usedEspn = false;
            if (extra.Events.Count > 0 && (events is null || goalsKnown != goalsExpected))
            {
                events = extra.Events;
                usedEspn = true;
            }
            if (lineups is null && extra.Lineups is not null)
            {
                lineups = extra.Lineups;
                usedEspn = true;
            }
            if (stats is null && extra.Stats.Count > 0)
            {
                stats = extra.Stats;
                usedEspn = true;
            }
            if (usedEspn)
                sources.Add("espn");
        }

        // A finished 0-0 with no events isn't missing anything; otherwise nothing yet means try again soon
        var complete = events is not null && lineups is not null && stats is not null;
        var detail = new MatchDetail(fd.Id, fd.CompetitionCode, status, fd.KickoffUtc, fd.HomeTeam, fd.AwayTeam,
            homeScore, awayScore, events, lineups, stats, sources);

        var keepFor = IsLive(status) ? LiveFor
            : started ? (complete ? FinishedFor : IncompleteFor)
            : BeforeKickoff(fd.KickoffUtc, lineups is not null);
        return (new DetailResult(DetailOutcome.Found, detail), keepFor);
    }

    /// <summary>
    /// A match from an ESPN competition. Its id is ESPN's event id plus <see cref="EspnCompetitionParser.IdOffset"/>.
    /// ESPN's summary answers under any league name and says in its header which league the match is in, so
    /// no lookup from id to league is needed (and ids served before a restart keep working).
    /// </summary>
    private async Task<(DetailResult, TimeSpan)> BuildEspnAsync(int id, CancellationToken ct)
    {
        var json = await espn.GetSummaryJsonAsync(EspnCatalog.All[0].Slug, $"{id - EspnCompetitionParser.IdOffset}", ct);
        if (json is null || EspnCompetitionParser.ParseMatchHeader(json) is not { } header
            || EspnCatalog.All.FirstOrDefault(c => c.Slug == header.LeagueSlug) is not { } competition)
            return (new DetailResult(DetailOutcome.NotFound), UpcomingFor);

        var summary = EspnParser.ParseSummary(json);
        var started = header.Status is "IN_PLAY" or "PAUSED" or "FINISHED" or "AWARDED";
        if (summary is not null && !started)
            summary = new EspnSummary([], Named(summary.Lineups), []);
        var events = summary is { Events.Count: > 0 } ? summary.Events : null;
        var stats = summary is { Stats.Count: > 0 } ? summary.Stats : null;
        var detail = new MatchDetail(id, competition.Code, header.Status, header.KickoffUtc, header.HomeTeam, header.AwayTeam,
            header.HomeScore, header.AwayScore, events, summary?.Lineups, stats, ["espn"]);

        var keepFor = header.Status is "IN_PLAY" or "PAUSED" ? LiveFor
            : started ? (events is not null && summary?.Lineups is not null && stats is not null ? FinishedFor : IncompleteFor)
            : BeforeKickoff(header.KickoffUtc, summary?.Lineups is not null);
        return (new DetailResult(DetailOutcome.Found, detail), keepFor);
    }

    private static bool IsLive(string status) => status is "IN_PLAY" or "PAUSED" or "LIVE" or "EXTRA_TIME" or "PENALTY_SHOOTOUT";

    private bool NearKickoff(DateTime kickoffUtc) => (kickoffUtc - clock.GetUtcNow().UtcDateTime).Duration() <= LineupsFrom;

    /// <summary>Lineups with a starting eleven; a squad list on its own isn't a team sheet.</summary>
    private static MatchLineups? Named(MatchLineups? lineups)
    {
        var home = lineups?.Home is { Starters.Count: > 0 } h ? h : null;
        var away = lineups?.Away is { Starters.Count: > 0 } a ? a : null;
        return home is null && away is null ? null : new MatchLineups(home, away);
    }

    /// <summary>Looked at again soon around kickoff: half a minute once it is due, so the start isn't missed.</summary>
    private TimeSpan BeforeKickoff(DateTime kickoffUtc, bool hasLineups)
    {
        var until = kickoffUtc - clock.GetUtcNow().UtcDateTime;
        if (until <= LiveFor && until > -LineupsFrom)
            return LiveFor;

        var keep = !hasLineups && NearKickoff(kickoffUtc) ? TimeSpan.FromMinutes(2) : UpcomingFor;
        return until > LiveFor && until < keep ? until : keep;
    }

    private async Task<EspnSummary?> TryEspnAsync(string league, FootballDataMatch fd, CancellationToken ct)
    {
        try
        {
            // The kickoff day first; a late kick-off can sit on the next day (or the earlier one) in ESPN's local dates
            var day = DateOnly.FromDateTime(fd.KickoffUtc);
            EspnEvent? match = null;
            foreach (var d in new[] { day, day.AddDays(-1), day.AddDays(1) })
            {
                if (await espn.GetScoreboardJsonAsync(league, d, ct) is not { } board)
                    continue;
                match = EspnParser.Find(EspnParser.ParseScoreboard(board), fd.KickoffUtc, fd.HomeNames, fd.AwayNames);
                if (match is not null)
                    break;
            }

            if (match is null)
            {
                logger.LogInformation("No ESPN match for {Home} v {Away}", fd.HomeTeam, fd.AwayTeam);
                return null;
            }

            return await espn.GetSummaryJsonAsync(league, match.Id, ct) is { } summary
                ? EspnParser.ParseSummary(summary)
                : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // ESPN is a bonus: the match still has its football-data.org parts
            logger.LogWarning(ex, "ESPN could not be read for {Home} v {Away}", fd.HomeTeam, fd.AwayTeam);
            return null;
        }
    }
}
