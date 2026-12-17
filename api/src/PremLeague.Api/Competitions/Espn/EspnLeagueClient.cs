using System.Net;

namespace PremLeague.Api.Competitions.Espn;

/// <summary>Raw JSON from ESPN's unofficial site API. Anything but a good answer throws, so it isn't cached.</summary>
public interface IEspnLeagues
{
    /// <summary>The scoreboard for no date in particular: its calendar lists every day the season has matches.</summary>
    Task<string> GetCalendarJsonAsync(string slug, CancellationToken ct);

    /// <summary>One day's matches. ESPN refuses a range of dates, so it is one day at a time.</summary>
    Task<string> GetDayJsonAsync(string slug, DateOnly day, CancellationToken ct);

    /// <summary>Every match of a season in one reading: ESPN takes a year as the date, and lists a cup's whole run this way.</summary>
    Task<string> GetSeasonJsonAsync(string slug, int year, CancellationToken ct);

    Task<string> GetStandingsJsonAsync(string slug, CancellationToken ct);
    Task<string> GetTeamsJsonAsync(string slug, CancellationToken ct);

    /// <summary>The league's statistics page: its top goal scorers and assist makers.</summary>
    Task<string> GetLeadersJsonAsync(string slug, CancellationToken ct);
}

public class EspnUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public class EspnLeagueClient(HttpClient http) : IEspnLeagues
{
    // Be polite: a round is a few days, and every league asks at the same few places
    private static readonly SemaphoreSlim Politeness = new(3);

    public Task<string> GetCalendarJsonAsync(string slug, CancellationToken ct) => GetAsync($"{slug}/scoreboard", ct);

    public Task<string> GetDayJsonAsync(string slug, DateOnly day, CancellationToken ct) =>
        GetAsync($"{slug}/scoreboard?limit=100&dates={day:yyyyMMdd}", ct);

    public Task<string> GetSeasonJsonAsync(string slug, int year, CancellationToken ct) =>
        GetAsync($"{slug}/scoreboard?limit=1000&dates={year}", ct);

    // Standings live under /apis/v2 rather than /apis/site/v2
    public Task<string> GetStandingsJsonAsync(string slug, CancellationToken ct) =>
        GetAsync($"https://site.api.espn.com/apis/v2/sports/soccer/{slug}/standings", ct);

    public Task<string> GetLeadersJsonAsync(string slug, CancellationToken ct) => GetAsync($"{slug}/statistics", ct);

    public Task<string> GetTeamsJsonAsync(string slug, CancellationToken ct) => GetAsync($"{slug}/teams?limit=100", ct);

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        await Politeness.WaitAsync(ct);
        try
        {
            using var response = await http.GetAsync(url, ct);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new EspnUnavailableException($"ESPN answered {(int)response.StatusCode} for {url}.");

            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new EspnUnavailableException("ESPN could not be reached.", ex);
        }
        finally
        {
            Politeness.Release();
        }
    }
}
