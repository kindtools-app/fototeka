using System.Text.Json;

namespace Fototeka;

/// <summary>
/// The views behind the albums ✦ (<see cref="PhotoAlbums"/>): kind, favourites, search, filters, period, folders, map area.
/// Such an album always shows the photos matching its view now — nothing is copied. The view itself is interpreted by the
/// page (smart.js); the server only keeps the list in smart-albums.json.
/// </summary>
public static class SmartAlbums
{
    public sealed record Album(string Id, string Name, JsonElement View);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The saved list (a file that can't be read is never replaced by an empty list, see JsonStore).</summary>
    public static JsonStore<List<Album>> Open(string dataDir) => new(Path.Combine(dataDir, "smart-albums.json"),
        () => [],
        json => JsonSerializer.Deserialize<List<Album>>(json, Json),
        list => JsonSerializer.SerializeToUtf8Bytes(list, Json));
}
