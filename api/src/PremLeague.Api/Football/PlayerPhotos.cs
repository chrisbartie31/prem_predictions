using System.Text.Json;

namespace PremLeague.Api.Football;

/// <summary>A freely licensed picture from Wikimedia Commons. Show the author and licence with it.</summary>
/// <param name="Page">The picture's page on Commons, which has the full terms.</param>
public record PlayerPhoto(string Url, int Width, int Height, string Author, string License, string Page);

/// <summary>
/// Pictures by the feed's player code, from player-photos.json (rebuilt by scripts/update-player-photos.mjs).
/// Set the configuration value PlayerPhotos to false to send none.
/// </summary>
public class PlayerPhotos(IReadOnlyDictionary<int, PlayerPhoto> byCode)
{
    public PlayerPhoto? Find(int code) => byCode.GetValueOrDefault(code);

    public static PlayerPhotos Load(bool enabled)
    {
        if (!enabled) return new PlayerPhotos(new Dictionary<int, PlayerPhoto>());

        using var json = typeof(PlayerPhotos).Assembly.GetManifestResourceStream("player-photos.json")
            ?? throw new InvalidOperationException("player-photos.json was left out of the build.");
        return new PlayerPhotos(JsonSerializer.Deserialize<Dictionary<int, PlayerPhoto>>(json, JsonSerializerOptions.Web)!);
    }
}
