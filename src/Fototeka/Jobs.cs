using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Live state of a background job that the page follows in its progress window (core.js jobProgress): files and bytes
/// done, the file being copied, the end. Written by the job's thread and read by the page every 300 ms; the lists are
/// read and written under their own lock. A job adds its own fields in <see cref="AddTo"/>.
/// </summary>
public abstract class JobProgress
{
    public int Total, Processed;
    public long Bytes, TotalBytes;
    /// <summary>Bytes copied so far of the file being copied (0 between files): a big video moves the bar too.</summary>
    public long CurrentBytes;
    public volatile string? Current;
    public volatile bool Finished, Cancelled;
    public string? Error;
    public readonly List<FileOps.Failure> Failed = [];
    public readonly DateTime Started = DateTime.UtcNow;
    internal DateTime FinishedAt;

    public void Fail(string name, string message) { lock (Failed) Failed.Add(new(name, message)); }

    /// <summary>What the page gets (GET /api/job/{id}).</summary>
    public Dictionary<string, object?> Snapshot()
    {
        List<FileOps.Failure> failed;
        lock (Failed) failed = [.. Failed];
        var json = new Dictionary<string, object?>
        {
            ["total"] = Total, ["processed"] = Processed,
            ["bytes"] = Bytes, ["totalBytes"] = TotalBytes, ["currentBytes"] = CurrentBytes, ["current"] = Current,
            ["finished"] = Finished, ["cancelled"] = Cancelled, ["error"] = Error, ["failed"] = failed,
        };
        AddTo(json);
        return json;
    }

    /// <summary>The job's own fields for the page (e.g. how many were skipped), named as the page reads them.</summary>
    protected virtual void AddTo(Dictionary<string, object?> json) { }
}

/// <summary>
/// The background jobs started by the page: an album copy and copying / moving a selection. One list and one pair of
/// endpoints for the progress window and its "Przerwij". A finished job is kept for <see cref="KeepFinished"/>, so the
/// page can still read its result (its window may have been hidden with Esc), then dropped. Backups from devices keep
/// their own runs (DeviceManager): phases, the question about disk space and automatic starts don't fit here.
/// </summary>
public static class Jobs
{
    internal static readonly TimeSpan KeepFinished = TimeSpan.FromMinutes(30);

    sealed class Entry(JobProgress prog, CancellationTokenSource cts)
    {
        public readonly JobProgress Prog = prog;
        /// <summary>Null once the job has ended: its source is disposed then and "Przerwij" has nothing to stop.</summary>
        public CancellationTokenSource? Cts = cts;
    }

    static readonly Dictionary<string, Entry> All = new();

    /// <summary>
    /// Runs <paramref name="work"/> on a pool thread and returns the job's id. OperationCanceledException marks the job
    /// cancelled; any other exception ends it with its message (logged as <paramref name="what"/>). <paramref name="done"/>
    /// runs after the work, before the job counts as finished (e.g. to let the next file operation in at once).
    /// </summary>
    public static string Start(JobProgress prog, string what, Action<CancellationToken> work, Action? done = null)
    {
        var cts = new CancellationTokenSource();
        var entry = new Entry(prog, cts);
        var id = Guid.NewGuid().ToString("N")[..12];
        lock (All)
        {
            Sweep(DateTime.UtcNow);
            All[id] = entry;
        }
        _ = Task.Run(() =>
        {
            try { work(cts.Token); }
            catch (OperationCanceledException) { prog.Cancelled = true; }
            catch (Exception ex) { prog.Error = ex.Message; FileOps.LogQuiet(what, ex); }
            finally
            {
                prog.Current = null;
                prog.CurrentBytes = 0;
                try { done?.Invoke(); }
                catch (Exception ex) { FileOps.LogQuiet(what, ex); }
                lock (All)
                {
                    entry.Cts = null; // from now on Cancel doesn't touch it
                    prog.FinishedAt = DateTime.UtcNow;
                }
                cts.Dispose();
                prog.Finished = true;
            }
        });
        return id;
    }

    public static JobProgress? Get(string id)
    {
        lock (All)
        {
            Sweep(DateTime.UtcNow);
            return All.TryGetValue(id, out var e) ? e.Prog : null;
        }
    }

    /// <summary>Asks a running job to stop (between files or inside a copy); false when there is none or it has ended.</summary>
    public static bool Cancel(string id)
    {
        lock (All)
        {
            if (!All.TryGetValue(id, out var e) || e.Cts == null) return false;
            e.Cts.Cancel();
            return true;
        }
    }

    /// <summary>Some job is copying or moving files now: no update install meanwhile.</summary>
    public static bool AnyRunning { get { lock (All) return All.Values.Any(j => j.Cts != null); } }

    /// <summary>The program closes: stops the running jobs and waits (at most <paramref name="wait"/>) until they have
    /// ended, so none is cut off inside a file and leaves its temporary copy behind.</summary>
    public static void StopAll(TimeSpan wait)
    {
        lock (All) foreach (var j in All.Values) j.Cts?.Cancel();
        var until = DateTime.UtcNow + wait;
        while (AnyRunning && DateTime.UtcNow < until) Thread.Sleep(20);
    }

    /// <summary>Drops the jobs that ended more than <see cref="KeepFinished"/> before <paramref name="now"/>.</summary>
    internal static void Sweep(DateTime now)
    {
        lock (All)
        {
            var old = All.Where(j => j.Value.Cts == null && now - j.Value.Prog.FinishedAt > KeepFinished).Select(j => j.Key).ToList();
            foreach (var id in old) All.Remove(id);
        }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/job/{id}", (string id) => Get(id) is { } p ? Results.Json(p.Snapshot()) : Results.NotFound());

        app.MapPost("/api/job/{id}/cancel", (string id) =>
        {
            Cancel(id);
            return Results.Json(new { ok = true });
        });
    }
}
