namespace PremLeague.Api.Push;

public record SubscribeRequest(string? Endpoint, PushKeys? Keys, List<string>? Teams, PushEventChoices? Events,
    List<string>? Leagues = null, List<PushMatchChoice>? Matches = null);
public record PushMatchChoice(string? Competition, int Id);
public record PushKeys(string? P256dh, string? Auth);
public record PushEventChoices(bool? Kickoff, bool? Goal, bool? FullTime, bool? Lineups = null);
public record UnsubscribeRequest(string? Endpoint);

public static class PushValidation
{
    // The push services browsers use. Anything else is refused so this can't be pointed at other servers.
    private static readonly string[] KnownHosts =
    [
        "fcm.googleapis.com",                // Chrome, Edge, Android, Samsung
        "push.services.mozilla.com",         // Firefox
        "push.apple.com",                    // Safari, iPhone Home Screen apps (web.push.apple.com)
        "notify.windows.com",                // older Edge / Windows
    ];

    /// <summary>Null when fine, otherwise what is wrong.</summary>
    public static string? Check(SubscribeRequest r, bool allowAnyHost, out List<string> teams,
        out List<string> leagues, out List<string> matches)
    {
        teams = [];
        leagues = [];
        matches = [];
        if (r.Endpoint is not { Length: > 0 } endpoint) return "endpoint is required.";
        if (endpoint.Length > PushLimits.MaxEndpoint) return "endpoint is too long.";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "endpoint must be an https URL.";
        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
            return "endpoint isn't a push service address.";
        if (!allowAnyHost && !IsKnownHost(uri.IdnHost))
            return "endpoint isn't from a known push service.";
        if (allowAnyHost && (uri.HostNameType != UriHostNameType.Dns || uri.IdnHost is "localhost" || !uri.IdnHost.Contains('.')))
            return "endpoint isn't a push service address.";

        if (!Decodes(r.Keys?.P256dh, 65, 0x04)) return "keys.p256dh must be a base64url P-256 public key.";
        if (!Decodes(r.Keys?.Auth, 16, null)) return "keys.auth must be 16 base64url bytes.";

        if (r.Teams is { } list)
        {
            if (list.Count > PushLimits.MaxTeams) return $"At most {PushLimits.MaxTeams} teams.";
            foreach (var name in list.Select(t => t?.Trim() ?? ""))
            {
                if (name.Length == 0 || name.Length > PushLimits.MaxTeamName || name.Any(char.IsControl))
                    return "Team names must be 1-60 characters.";
                if (!teams.Contains(name, StringComparer.OrdinalIgnoreCase)) teams.Add(name);
            }
        }
        if (r.Leagues is { } codes)
        {
            if (codes.Count > PushLimits.MaxLeagues) return $"At most {PushLimits.MaxLeagues} leagues.";
            if (!codes.All(PushCompetitions.IsKnown)) return "Unknown league.";
            leagues = codes.Distinct().ToList();
        }
        if (r.Matches is { } chosen)
        {
            if (chosen.Count > PushLimits.MaxMatches) return $"At most {PushLimits.MaxMatches} matches.";
            if (!chosen.All(m => m is { Id: > 0 } && PushCompetitions.IsKnown(m.Competition))) return "Unknown match.";
            matches = chosen.Select(m => PushSubscription.MatchKey(m.Competition!, m.Id)).Distinct().ToList();
        }
        return null;
    }

    private static bool IsKnownHost(string host) =>
        KnownHosts.Any(k => host == k || host.EndsWith("." + k, StringComparison.OrdinalIgnoreCase));

    private static bool Decodes(string? value, int length, byte? first)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128) return false;
        var s = value.Replace('-', '+').Replace('_', '/').TrimEnd('=');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        var bytes = new byte[length + 3];
        if (!Convert.TryFromBase64String(s, bytes, out var written) || written != length) return false;
        return first is null || bytes[0] == first;
    }
}

/// <summary>Stops one address from creating subscriptions in bulk. Kept in memory: a restart simply resets it.</summary>
public class PushRateLimiter(TimeProvider clock, PushOptions options)
{
    private readonly Dictionary<string, Queue<DateTimeOffset>> _hits = new();
    private readonly object _lock = new();

    public bool Allow(string client)
    {
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            foreach (var stale in _hits.Where(h => h.Value.Count == 0 || now - h.Value.Peek() > TimeSpan.FromHours(1))
                         .Select(h => h.Key).ToList())
                _hits.Remove(stale);

            if (!_hits.TryGetValue(client, out var queue))
                _hits[client] = queue = new Queue<DateTimeOffset>();
            if (queue.Count >= options.MaxSubscribesPerIpPerHour) return false;
            queue.Enqueue(now);
            return true;
        }
    }

    /// <summary>
    /// Render puts the caller's address last in X-Forwarded-For; earlier entries come from the client and
    /// can be made up, so they are ignored.
    /// </summary>
    public static string ClientOf(HttpContext http) =>
        http.Request.Headers["X-Forwarded-For"].ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault()
        ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
