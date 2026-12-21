namespace Fototeka;

/// <summary>
/// Limits for the heavy background work (decoding HEIC/RAW for thumbnails, VLC frame grabs), so browsing a large
/// folder for the first time does not take the whole CPU: at most half of the cores, below-normal priority.
/// </summary>
public static class Work
{
    public static readonly int Slots = Math.Max(2, Environment.ProcessorCount / 2);

    /// <summary>Thumbnails (many at once while scrolling).</summary>
    public static readonly SemaphoreSlim Gate = new(Slots);

    /// <summary>Video thumbnails (Windows Shell, else a VLC frame grab of up to ~20 s): separate, so a folder of
    /// HEVC videos cannot hold up the photo thumbnails.</summary>
    public static readonly SemaphoreSlim VideoGate = new(4);

    /// <summary>Big-tile thumbnails (1080 px): several are on screen at once. Not more than 4: a 50 Mpx photo takes
    /// hundreds of MB while it is decoded.</summary>
    public static readonly SemaphoreSlim BigTileGate = new(Math.Min(4, Slots));

    /// <summary>Full-size previews the user is waiting for: separate, so they don't queue behind thumbnails.</summary>
    public static readonly SemaphoreSlim ViewGate = new(2);

    /// <summary>Runs CPU-heavy work on a pool thread at below-normal priority (the UI and other programs come first).</summary>
    public static Task<T> Low<T>(Func<T> f) => Task.Run(() => LowPriority(f));

    /// <summary>Runs <paramref name="f"/> on the current thread at below-normal priority, then gives the thread its
    /// previous priority back (pool threads are shared: one must never be left lowered).</summary>
    public static T LowPriority<T>(Func<T> f)
    {
        var t = Thread.CurrentThread;
        var old = t.Priority;
        t.Priority = ThreadPriority.BelowNormal;
        try { return f(); }
        finally { t.Priority = old; }
    }

    public static void LowPriority(Action a) => LowPriority(() => { a(); return 0; });
}
