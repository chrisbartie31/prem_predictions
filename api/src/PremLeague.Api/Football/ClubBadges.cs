using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace PremLeague.Api.Football;

/// <summary>A club's crest, with both names other endpoints might call the club.</summary>
public record ClubBadge(string Team, string ShortName, string Url);

public interface IBadgeSource
{
    Task<IReadOnlyList<ClubBadge>> GetBadgesAsync(string competition, CancellationToken ct);
}

/// <summary>Reads club crests from football-data.org (v4).</summary>
public class FootballDataBadgeClient(HttpClient http) : IBadgeSource
{
    public async Task<IReadOnlyList<ClubBadge>> GetBadgesAsync(string competition, CancellationToken ct)
    {
        var response = await http.GetFromJsonAsync<TeamsResponse>($"competitions/{competition}/teams", ct)
            ?? throw new InvalidOperationException("football-data.org returned an empty response.");

        return response.Teams
            .Where(t => t.Name is not null && !string.IsNullOrWhiteSpace(t.Crest))
            .Select(t => new ClubBadge(t.Name!, t.ShortName ?? t.Name!, t.Crest!))
            .ToList();
    }

    private record TeamsResponse(List<ApiTeam> Teams);
    private record ApiTeam(string? Name, string? ShortName, string? Crest);
}

/// <summary>Each competition's badges, read at most once a day.</summary>
public class BadgeCache(TimeProvider clock, ILogger<SnapshotCache<ClubBadge>> logger)
{
    /// <summary>football-data.org codes the free key reaches.</summary>
    public static readonly IReadOnlySet<string> Competitions = new HashSet<string>
        { "PL", "ELC", "PD", "BL1", "SA", "FL1", "DED", "PPL", "BSA", "CL" };

    private readonly ConcurrentDictionary<string, SnapshotCache<ClubBadge>> _caches = new();

    public Task<Snapshot<ClubBadge>?> GetAsync(string competition, IBadgeSource source, CancellationToken ct) =>
        _caches.GetOrAdd(competition, _ => new SnapshotCache<ClubBadge>(clock, logger, TimeSpan.FromDays(1)))
            .GetAsync(token => source.GetBadgesAsync(competition, token), ct);
}
