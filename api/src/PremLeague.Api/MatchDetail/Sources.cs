using System.Net;

namespace PremLeague.Api.MatchDetail;

/// <summary>Raw JSON from football-data.org's /v4/matches/{id}. Null means it has no such match.</summary>
public interface IFootballDataMatches
{
    Task<string?> GetMatchJsonAsync(int id, CancellationToken ct);
}

/// <summary>Raw JSON from ESPN's unofficial public site API. Null means nothing was found.</summary>
public interface IEspnMatches
{
    /// <summary>The day's matches in a league, from <paramref name="from"/> to <paramref name="to"/> inclusive.</summary>
    Task<string?> GetScoreboardJsonAsync(string league, DateOnly from, DateOnly to, CancellationToken ct);

    Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct);
}

/// <summary>The other side of the football-data.org reading failed: out of requests, or no access to this match.</summary>
public class MatchSourceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public class FootballDataMatchClient(HttpClient http, RateGate gate) : IFootballDataMatches
{
    public async Task<string?> GetMatchJsonAsync(int id, CancellationToken ct)
    {
        // football-data.org allows 10 requests a minute across the whole API, and fixtures sync shares it
        if (!gate.TryTake())
            throw new MatchSourceUnavailableException("Out of football-data.org requests for now.");

        using var response = await http.GetAsync($"matches/{id}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new MatchSourceUnavailableException($"football-data.org answered {(int)response.StatusCode}.");

        return await response.Content.ReadAsStringAsync(ct);
    }
}

/// <summary>
/// ESPN's site API needs no key but isn't published, so its shape can change without warning. Anything
/// that goes wrong here just means the parts only ESPN has are left out.
/// </summary>
public class EspnClient(HttpClient http) : IEspnMatches
{
    public Task<string?> GetScoreboardJsonAsync(string league, DateOnly from, DateOnly to, CancellationToken ct) =>
        GetAsync($"{league}/scoreboard?limit=100&dates={from:yyyyMMdd}-{to:yyyyMMdd}", ct);

    public Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct) =>
        GetAsync($"{league}/summary?event={Uri.EscapeDataString(eventId)}", ct);

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(url, ct);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>A sliding window: at most <paramref name="limit"/> requests in any <paramref name="window"/>.</summary>
public class RateGate(TimeProvider clock, int limit = 6, TimeSpan? window = null)
{
    private readonly Queue<DateTimeOffset> _taken = new();
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(1);

    public bool TryTake()
    {
        lock (_taken)
        {
            var now = clock.GetUtcNow();
            while (_taken.Count > 0 && now - _taken.Peek() >= _window)
                _taken.Dequeue();
            if (_taken.Count >= limit)
                return false;

            _taken.Enqueue(now);
            return true;
        }
    }
}
