using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Smart albums: a saved view (kind, favourites, search, filters, period, map area) that always shows the photos
/// matching it now — nothing is copied. The view itself is interpreted by the page (smart.js); the server only keeps
/// the list in smart-albums.json.
/// </summary>
public static class SmartAlbums
{
    public sealed record Album(string Id, string Name, JsonElement View);
    public sealed record SaveRequest(string? Name, JsonElement? View);
    public sealed record DeleteRequest(string? Id);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The saved list (a file that can't be read is never replaced by an empty list, see JsonStore).</summary>
    public static JsonStore<List<Album>> Open(string dataDir) => new(Path.Combine(dataDir, "smart-albums.json"),
        () => [],
        json => JsonSerializer.Deserialize<List<Album>>(json, Json),
        list => JsonSerializer.SerializeToUtf8Bytes(list, Json));

    public static void Map(IEndpointRouteBuilder app, string dataDir)
    {
        var store = Open(dataDir);

        app.MapGet("/api/smart", () =>
        {
            store.TryReload(); // held by another program at start: maybe free by now
            return Results.Json(store.Read(l => l.ToList()), Json);
        });

        // add, or replace the album with the same name
        app.MapPost("/api/smart", (SaveRequest req) =>
        {
            var name = req.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 80) return Api.Error(T("Podaj nazwę albumu (do 80 znaków)."));
            if (req.View is not { ValueKind: JsonValueKind.Object } view || view.GetRawText().Length > 4000)
                return Api.Error(T("Nieprawidłowy widok."));
            IResult? result = null;
            store.Update(list =>
            {
                var old = list.FindIndex(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
                if (old < 0 && list.Count >= 200) { result = Api.Error(T("Za dużo albumów.")); return false; }
                var album = new Album(old >= 0 ? list[old].Id : Guid.NewGuid().ToString("N")[..10], name, view.Clone());
                if (old >= 0) list[old] = album; else list.Add(album);
                result = Results.Json(album, Json);
                return true;
            });
            return result!;
        });

        app.MapPost("/api/smart/delete", (DeleteRequest req) =>
        {
            store.Update(list => list.RemoveAll(a => a.Id == req.Id) > 0);
            return Results.Json(new { ok = true });
        });
    }
}
