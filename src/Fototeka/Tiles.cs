using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Map tiles go through the local server and are kept on disk (DataDir\tiles\z\x\y.png), so a tile is
/// downloaded from OpenStreetMap once and then shows instantly — also offline and after a restart.
/// </summary>
public static class Tiles
{
    const string Upstream = "https://tile.openstreetmap.org";
    static readonly TimeSpan FreshFor = TimeSpan.FromDays(30);

    static readonly HttpClient Http = CreateClient();
    static readonly ConcurrentDictionary<string, Task<byte[]?>> InFlight = new();

    static HttpClient CreateClient()
    {
        // HTTP/2: all tiles of a view over one connection at once (OSM supports it); HTTP/1.1 fallback with 6 connections
        var h = new SocketsHttpHandler { MaxConnectionsPerServer = 6, EnableMultipleHttp2Connections = true, AutomaticDecompression = DecompressionMethods.All };
        var c = new HttpClient(h)
        {
            Timeout = TimeSpan.FromSeconds(20),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        // OSM tile policy: identify the application, its version and where to find out more
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"KindtoolsFototeka/{AppInfo.Version} (+https://kindtools-app.github.io)");
        return c;
    }

    public static void Map(IEndpointRouteBuilder app, string dir)
    {
        app.MapGet("/api/tile/{z:int}/{x:int}/{y:int}", async (int z, int x, int y, HttpContext ctx) =>
        {
            if (z < 0 || z > 19) return Results.NotFound();
            long n = 1L << z;
            if (x < 0 || y < 0 || x >= n || y >= n) return Results.NotFound();
            var file = Path.Combine(dir, z.ToString(), x.ToString(), y + ".png");
            const string Week = "private, max-age=604800";

            var info = new FileInfo(file);
            if (info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc < FreshFor)
            {
                ctx.Response.Headers.CacheControl = Week;
                return Results.File(file, "image/png");
            }

            var key = $"{z}/{x}/{y}";
            var task = InFlight.GetOrAdd(key, _ => Fetch(key, file));
            byte[]? data;
            try { data = await task; }
            finally { InFlight.TryRemove(key, out _); }

            if (data != null) { ctx.Response.Headers.CacheControl = Week; return Results.Bytes(data, "image/png"); }
            // offline: an old tile is better than none, but ask again soon; a failure must not be remembered by the page
            if (info.Exists) { ctx.Response.Headers.CacheControl = "private, max-age=3600"; return Results.File(file, "image/png"); }
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.StatusCode(502);
        });
    }

    static async Task<byte[]?> Fetch(string key, string file)
    {
        try
        {
            var data = await Http.GetByteArrayAsync($"{Upstream}/{key}.png");
            // a hotel / airport Wi-Fi login page also answers 200: only a real picture is kept (for 30 days) and shown
            if (!IsImage(data)) return null;
            FileOps.WriteAtomic(file, data, durable: false);
            return data;
        }
        catch { return null; }
    }

    /// <summary>PNG or JPEG signature.</summary>
    internal static bool IsImage(byte[] d) =>
        d.Length > 8 && (d.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })
                         || d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF);
}
