using System.Text.Json;

namespace PremLeague.Api.MatchDetail;

/// <summary>Forgiving reads of JSON from services whose shape we don't control: anything absent is null.</summary>
internal static class JsonRead
{
    public static JsonElement? Get(this JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v : null;

    public static JsonElement? Get(this JsonElement e, string name) => ((JsonElement?)e).Get(name);

    public static IEnumerable<JsonElement> Items(this JsonElement e) => ((JsonElement?)e).Items();

    public static IEnumerable<JsonElement> Items(this JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];

    public static string? Str(this JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString()
        : e is { ValueKind: JsonValueKind.Number } n ? n.ToString() : null;

    public static int? Int(this JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var i) ? i
        : e is { ValueKind: JsonValueKind.String } s && int.TryParse(s.GetString(), out var j) ? j : null;

    public static double? Num(this JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Number } n ? n.GetDouble()
        : e is { ValueKind: JsonValueKind.String } s && double.TryParse(s.GetString(),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    public static JsonElement? Path(this JsonElement e, params string[] names) => ((JsonElement?)e).Path(names);

    public static JsonElement? Path(this JsonElement? e, params string[] names)
    {
        foreach (var name in names)
            e = e.Get(name);
        return e;
    }
}
