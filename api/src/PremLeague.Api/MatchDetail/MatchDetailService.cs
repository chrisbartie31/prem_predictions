using System.Collections.Concurrent;
using System.Text.Json;
using PremLeague.Api.Competitions.Espn;

namespace PremLeague.Api.MatchDetail;

public enum DetailOutcome { Found, NotFound, Unavailable }

public record DetailResult(DetailOutcome Outcome, MatchDetail? Detail = null);

/// <summary>
/// Builds a match's summary, lineups and statistics. football-data.org is asked first (one request, and it
/// also says who played and when); whatever its free tier leaves out is filled in from ESPN. Results are
/// kept in memory: a minute while a match is on, hours once it is over.
/// </summary>
public class MatchDetailService(IFootballDataMatches footballData, IEspnMatches espn, TimeProvider clock,
    ILogger<MatchDetailService> logger)
{
    public static readonly TimeSpan LiveFor = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FinishedFor = TimeSpan.FromHours(6);
    public static readonly TimeSpan IncompleteFor = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan UpcomingFor = TimeSpan.FromMinutes(5);

    private sealed record Entry(DetailResult Result, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<int, Entry> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<DetailResult> GetAsync(int id, CancellationToken ct)
    {
        if (_cache.TryGetValue(id, out var hit) && hit.Expires > clock.GetUtcNow())
            return hit.Result;

        await _gate.WaitAsync(ct);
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
            _gate.Release();
        }
    }

    private async Task<(DetailResult, TimeSpan)> BuildAsync(int id, CancellationToken ct)
    {
        // ESPN's own matches (the ESPN competitions) are never in football-data.org
        if (id >= EspnCompetitionParser.IdOffset)
            return await BuildEspnAsync(id, ct);

        var json = await footballData.GetMatchJsonAsync(id, ct);
        if (json is null)
            return (new DetailResult(DetailOutcome.NotFound), UpcomingFor);

        var fd = FootballDataParser.Parse(json) ?? throw new JsonException("Unexpected football-data.org match.");
        var started = fd.Status is "IN_PLAY" or "PAUSED" or "LIVE" or "FINISHED" or "AWARDED" or "EXTRA_TIME" or "PENALTY_SHOOTOUT";

        var events = fd.Events.Count > 0 ? fd.Events : null;
        var lineups = fd.Lineups;
        var stats = fd.Stats.Count > 0 ? fd.Stats : null;
        var sources = new List<string> { "football-data.org" };

        // Goals are what a summary can't do without: if the scoreline says more than the goals listed, ESPN's list is better
        var goalsKnown = fd.Events.Count(e => e.Type is "goal" or "penaltyGoal" or "ownGoal");
        var goalsExpected = (fd.HomeScore ?? 0) + (fd.AwayScore ?? 0);
        var needsEspn = started && (goalsKnown != goalsExpected || events is null || lineups is null || stats is null);

        EspnSummary? extra = null;
        if (needsEspn && EspnParser.Leagues.TryGetValue(fd.CompetitionCode, out var league))
            extra = await TryEspnAsync(league, fd, ct);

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
        var detail = new MatchDetail(fd.Id, fd.CompetitionCode, fd.Status, fd.KickoffUtc, fd.HomeTeam, fd.AwayTeam,
            fd.HomeScore, fd.AwayScore, events, lineups, stats, sources);

        var keepFor = fd.Status is "IN_PLAY" or "PAUSED" or "LIVE" or "EXTRA_TIME" or "PENALTY_SHOOTOUT" ? LiveFor
            : started ? (complete ? FinishedFor : IncompleteFor)
            : UpcomingFor;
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
        var events = summary is { Events.Count: > 0 } ? summary.Events : null;
        var stats = summary is { Stats.Count: > 0 } ? summary.Stats : null;
        var detail = new MatchDetail(id, competition.Code, header.Status, header.KickoffUtc, header.HomeTeam, header.AwayTeam,
            header.HomeScore, header.AwayScore, events, summary?.Lineups, stats, ["espn"]);

        var started = header.Status is "IN_PLAY" or "PAUSED" or "FINISHED" or "AWARDED";
        var keepFor = header.Status is "IN_PLAY" or "PAUSED" ? LiveFor
            : started ? (events is not null && summary?.Lineups is not null && stats is not null ? FinishedFor : IncompleteFor)
            : UpcomingFor;
        return (new DetailResult(DetailOutcome.Found, detail), keepFor);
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
