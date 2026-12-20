using System.Collections.Concurrent;
using System.Globalization;
using PremLeague.Api.Football;

namespace PremLeague.Api.Competitions.Espn;

/// <summary>
/// Serves ESPN's leagues in the same shapes as football-data.org's. ESPN has no matchdays, so a round is the
/// Monday-to-Sunday week the calendar puts matches in, and a round's matches are read a day at a time
/// when asked for and then kept: briefly while the day is on or to come, for hours once it is over.
/// </summary>
public class EspnCompetitionService(IEspnLeagues espn, TimeProvider clock, bool photos = false) : IBadgeSource, ICompetitionPlayerSource
{
    public static readonly TimeSpan CalendarFor = TimeSpan.FromHours(6);
    public static readonly TimeSpan LiveFor = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan TodayFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan UpcomingFor = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan FinishedFor = TimeSpan.FromHours(12);

    private readonly TtlCache<IReadOnlyList<DateOnly>> _calendars = new(clock);
    private readonly TtlCache<IReadOnlyList<CompetitionMatch>> _days = new(clock);
    private readonly TtlCache<EspnCompetitionParser.CupCalendar> _cupCalendars = new(clock);
    private readonly TtlCache<IReadOnlyList<CompetitionMatch>> _cups = new(clock);

    /// <summary>A week of matches, with its place among all the season's weeks.</summary>
    public record Week(Round Round, IReadOnlyList<DateOnly> Days);

    public async Task<CompetitionRound> GetRoundAsync(EspnCompetition competition, string? wanted, CancellationToken ct)
    {
        if (competition.Cup)
            return await GetCupRoundAsync(competition, wanted, ct);

        var weeks = await GetWeeksAsync(competition, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        // The week with the next match to be played (today's counts), or the last once the season is over
        wanted ??= (weeks.FirstOrDefault(w => w.Days[^1] >= today) ?? weeks.LastOrDefault())?.Round.Id;
        var week = weeks.FirstOrDefault(w => w.Round.Id == wanted);
        var rounds = weeks.Select(w => w.Round).ToList();
        if (week is null)
            return new CompetitionRound(wanted, rounds, []);

        var days = await Task.WhenAll(week.Days.Select(day => GetDayAsync(competition, day, week.Round, today, ct)));
        var matches = days.SelectMany(d => d)
            .GroupBy(m => m.Id).Select(g => g.First())
            .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
            .ToList();
        return new CompetitionRound(wanted, rounds, matches);
    }

    /// <summary>A cup's whole season is one request (its rounds are ESPN's own), so a round is picked from that.</summary>
    private async Task<CompetitionRound> GetCupRoundAsync(EspnCompetition competition, string? wanted, CancellationToken ct)
    {
        var calendar = await _cupCalendars.GetAsync(competition.Slug, async () =>
            EspnCompetitionParser.ParseCupCalendar(await espn.GetCalendarJsonAsync(competition.Slug, ct)), _ => CalendarFor);
        if (calendar.Year is not { } year)
            return new CompetitionRound(wanted, [], []);

        var matches = await _cups.GetAsync(competition.Slug, async () =>
            EspnCompetitionParser.ParseCupSeason(await espn.GetSeasonJsonAsync(competition.Slug, year, ct), calendar),
            all => all.Any(m => m.Status is "IN_PLAY" or "PAUSED") ? LiveFor : UntilKickoff(all, TodayFor));
        return Rounds.Pick(matches, wanted, clock.GetUtcNow().UtcDateTime);
    }

    public async Task<IReadOnlyList<TableRow>> GetTableAsync(string code, CancellationToken ct) =>
        EspnCompetitionParser.ParseTable(await espn.GetStandingsJsonAsync(Require(code).Slug, ct));

    /// <summary>Top scorers and assist makers. Photos are only sent when switched on (see EspnPhotos in the configuration).</summary>
    public async Task<IReadOnlyList<CompetitionPlayer>> GetCompetitionPlayersAsync(string code, CancellationToken ct) =>
        EspnCompetitionParser.ParsePlayers(await espn.GetLeadersJsonAsync(Require(code).Slug, ct), photos);

    public async Task<IReadOnlyList<ClubBadge>> GetBadgesAsync(string code, CancellationToken ct) =>
        EspnCompetitionParser.ParseBadges(await espn.GetTeamsJsonAsync(Require(code).Slug, ct));

    private static EspnCompetition Require(string code) =>
        EspnCatalog.Find(code) ?? throw new ArgumentException($"{code} isn't an ESPN competition.", nameof(code));

    private async Task<IReadOnlyList<Week>> GetWeeksAsync(EspnCompetition competition, CancellationToken ct)
    {
        var dates = await _calendars.GetAsync(competition.Slug, async () =>
            EspnCompetitionParser.ParseCalendar(await espn.GetCalendarJsonAsync(competition.Slug, ct)), _ => CalendarFor);
        return Weeks(dates);
    }

    /// <summary>The calendar's days grouped into Monday-to-Sunday weeks, numbered from 1 in order.</summary>
    public static IReadOnlyList<Week> Weeks(IReadOnlyList<DateOnly> dates) =>
        dates.Distinct().OrderBy(d => d)
            .GroupBy(d => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)))
            .OrderBy(g => g.Key)
            .Select((g, i) => new Week(new Round($"{i + 1}", Describe(g.Min(), g.Max())), g.ToList()))
            .ToList();

    /// <summary>"17 Dec", "12–14 Dec" or "30 Nov – 2 Dec".</summary>
    public static string Describe(DateOnly first, DateOnly last)
    {
        string Day(DateOnly d, string format) => d.ToString(format, CultureInfo.InvariantCulture);
        return first == last ? Day(first, "d MMM")
            : first.Month == last.Month ? $"{first.Day}–{Day(last, "d MMM")}"
            : $"{Day(first, "d MMM")} – {Day(last, "d MMM")}";
    }

    private Task<IReadOnlyList<CompetitionMatch>> GetDayAsync(EspnCompetition competition, DateOnly day, Round round,
        DateOnly today, CancellationToken ct) =>
        _days.GetAsync($"{competition.Slug}|{day:yyyyMMdd}|{round.Id}", async () =>
            EspnCompetitionParser.ParseDay(await espn.GetDayJsonAsync(competition.Slug, day, ct), round),
            matches =>
                matches.Any(m => m.Status is "IN_PLAY" or "PAUSED") ? LiveFor
                : day > today ? UntilKickoff(matches, UpcomingFor)
                : day >= today.AddDays(-1) || matches.Any(m => m.Status is "TIMED" or "SUSPENDED") ? UntilKickoff(matches, TodayFor)
                : FinishedFor);

    /// <summary>No longer than until the next kickoff, and briefly while one that is due hasn't started.</summary>
    private TimeSpan UntilKickoff(IReadOnlyList<CompetitionMatch> matches, TimeSpan atMost)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = matches.Where(m => m.Status == "TIMED" && m.KickoffUtc > now.AddHours(-3))
            .Select(m => (DateTime?)m.KickoffUtc).Min();
        if (due is not { } kickoff) return atMost;
        var wait = kickoff - now;
        return wait <= LiveFor ? LiveFor : wait < atMost ? wait : atMost;
    }

    /// <summary>Single flight per key, with a copy kept until it is out of date, and the old one if ESPN fails meanwhile.</summary>
    private sealed class TtlCache<T>(TimeProvider clock)
    {
        private sealed record Entry(T Value, DateTimeOffset Expires);

        private readonly ConcurrentDictionary<string, Entry> _entries = new();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

        public async Task<T> GetAsync(string key, Func<Task<T>> fetch, Func<T, TimeSpan> keepFor)
        {
            if (_entries.TryGetValue(key, out var hit) && hit.Expires > clock.GetUtcNow())
                return hit.Value;

            var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            // While someone else refreshes this, the copy already held will do
            if (!await gate.WaitAsync(0))
            {
                if (hit is not null)
                    return hit.Value;
                await gate.WaitAsync();
            }

            try
            {
                if (_entries.TryGetValue(key, out hit) && hit.Expires > clock.GetUtcNow())
                    return hit.Value;

                try
                {
                    var value = await fetch();
                    _entries[key] = new Entry(value, clock.GetUtcNow() + keepFor(value));
                    return value;
                }
                catch (Exception) when (hit is not null)
                {
                    // An out-of-date copy is better than none; look again in a minute
                    _entries[key] = hit with { Expires = clock.GetUtcNow() + TimeSpan.FromMinutes(1) };
                    return hit.Value;
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }
}
