using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Diagnostics for "the page stopped updating": every request in progress is tracked, and one still running after
/// 20 s is written to fototeka.log (once) with its path — a hung request that blocks the browser's few connections
/// then shows up by name. Errors from the page itself (script errors, failed requests) are logged here too.
/// Long-by-nature requests (folder pickers waiting for the user, video streaming) are not reported.
/// </summary>
public static class RequestWatch
{
    sealed class Entry { public required string What; public DateTime Start; public bool Logged; }

    static readonly ConcurrentDictionary<long, Entry> Active = new();
    static long _next;
    static Timer? _timer;
    public sealed record ClientLog(string? Message);

    public static void Use(WebApplication app)
    {
        _timer ??= new Timer(_ => Check(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api/pick", StringComparison.Ordinal) || path.StartsWith("/api/view", StringComparison.Ordinal) || path.StartsWith("/api/motion", StringComparison.Ordinal)) { await next(); return; }
            var id = Interlocked.Increment(ref _next);
            Active[id] = new Entry { What = $"{ctx.Request.Method} {LogPath(path)} (host {ctx.Request.Host.Host})", Start = DateTime.UtcNow };
            try { await next(); }
            finally
            {
                if (Active.TryRemove(id, out var e) && e.Logged)
                    FileOps.Log($"zapytanie zakończone po {(DateTime.UtcNow - e.Start).TotalSeconds:0} s: {e.What}");
            }
        });
    }

    /// <summary>The path as it may stand in the log, which people attach to bug reports: never the query (search text,
    /// folder paths, this run's key), and of a map tile only that it is one (its numbers say where the photos were taken).</summary>
    internal static string LogPath(string path) =>
        path.StartsWith("/api/tile/", StringComparison.OrdinalIgnoreCase) ? "/api/tile" : path;

    /// <summary>A message from the page without the key of this run (it is part of the picture addresses).</summary>
    internal static string LogMessage(string message)
    {
        var m = System.Text.RegularExpressions.Regex.Replace(message, @"([?&]k=)[^&\s:)]+", "$1…");
        return m.Length > 600 ? m[..600] : m;
    }

    static void Check()
    {
        foreach (var e in Active.Values)
            if (!e.Logged && DateTime.UtcNow - e.Start > TimeSpan.FromSeconds(20))
            {
                e.Logged = true;
                FileOps.Log($"zapytanie trwa ponad 20 s: {e.What} (w toku: {Active.Count})");
            }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/clientlog", (ClientLog req) =>
        {
            FileOps.Log("strona: " + LogMessage(req.Message ?? ""));
            return Results.Json(new { ok = true });
        });
    }
}
