namespace PremLeague.Api.Push;

public static class PushLimits
{
    public const int MaxEndpoint = 1000;
    public const int MaxTeams = 30;
    public const int MaxTeamName = 60;
    public const int MaxLeagues = 20;
    public const int MaxMatches = 50;
    public const int MaxSubscriptions = 5000;
    public const int MaxBodyBytes = 8 * 1024;
}

/// <summary>VAPID settings: <c>Push:PublicKey</c>, <c>Push:PrivateKey</c> and <c>Push:Subject</c> (mailto: or https URL).</summary>
public record PushOptions(string? PublicKey, string? PrivateKey, string? Subject, bool AllowAnyHost, int MaxSubscribesPerIpPerHour)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey) && ValidSubject(Subject);

    public static bool ValidSubject(string? subject) =>
        !string.IsNullOrWhiteSpace(subject)
        && (subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && subject.Length > "mailto:".Length
            || Uri.TryCreate(subject, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    public static PushOptions From(IConfiguration config) => new(
        config["Push:PublicKey"]?.Trim(), config["Push:PrivateKey"]?.Trim(), config["Push:Subject"]?.Trim(),
        config.GetValue("Push:AllowAnyHost", false),
        config.GetValue("Push:MaxSubscribesPerIpPerHour", 30));
}
