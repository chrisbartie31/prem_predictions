using System.Text.Json;

namespace PremLeague.Api.Football;

/// <summary>A player's picture. Show the author and licence with it when there is one.</summary>
/// <param name="Page">The picture's page on Wikimedia Commons, which has the full terms.</param>
public record PlayerPhoto(string Url, int Width, int Height,
    string? Author = null, string? License = null, string? Page = null);

/// <summary>
/// Pictures by the feed's player code. The configuration value PlayerPhotos picks where they come from:
/// "official" for the Premier League's own (not licensed to us), "wikimedia" for the freely licensed
/// ones in player-photos.json (rebuilt by scripts/update-player-photos.mjs), anything else for none.
/// </summary>
public class PlayerPhotos(Func<int, PlayerPhoto?> find)
{
    public PlayerPhoto? Find(int code) => find(code);

    public static PlayerPhotos Load(string source) => source.ToLowerInvariant() switch
    {
        // Some players have no photo at this address, and apps show their initials when it fails to load
        "official" => new(code => new PlayerPhoto(
            $"https://resources.premierleague.com/premierleague25/photos/players/110x140/{code}.png", 110, 140)),
        "wikimedia" => new(FromFile().GetValueOrDefault),
        _ => new(_ => null),
    };

    private static Dictionary<int, PlayerPhoto> FromFile()
    {
        using var json = typeof(PlayerPhotos).Assembly.GetManifestResourceStream("player-photos.json")
            ?? throw new InvalidOperationException("player-photos.json was left out of the build.");
        return JsonSerializer.Deserialize<Dictionary<int, PlayerPhoto>>(json, JsonSerializerOptions.Web)!;
    }
}
