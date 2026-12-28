namespace Fototeka;

/// <summary>
/// The user's own data (favourites, "Inne", folders, smart albums) that could not be saved: a full disk, a drive pulled
/// out, no right to write. The change stays in memory, saving is tried again until it works, and the page says so
/// (library.js: unsavedBar). Without this a change could be lost on closing, with only a line in the log.
/// </summary>
public static class SaveWatch
{
    /// <param name="reason">full | denied | other (the page has the texts)</param>
    /// <param name="drive">"D:" of the data folder</param>
    public sealed record Problem(string Reason, string Drive);

    static readonly object Lock = new();
    static readonly Dictionary<string, (Problem Why, Func<bool> Retry)> Waiting = new(StringComparer.OrdinalIgnoreCase);
    static Timer? _timer;

    /// <summary>What is not saved now; null = everything is on the disk.</summary>
    public static Problem? Now { get { lock (Lock) return Waiting.Count == 0 ? null : Waiting.Values.First().Why; } }

    /// <summary>The state changed: a new problem, or null when all is saved. Called from any thread.</summary>
    public static event Action<Problem?>? Changed;

    /// <summary>Tries again by itself (the program; tests call <see cref="RetryNow"/>).</summary>
    public static void Start(TimeSpan every) => _timer ??= new Timer(_ => { if (Now != null) RetryNow(); }, null, every, every);

    /// <param name="retry">saves the current content; true = it is on the disk</param>
    public static void Failed(string file, Exception ex, Func<bool> retry)
    {
        var why = new Problem(ReasonOf(ex), (Path.GetPathRoot(Path.GetFullPath(file)) ?? "").TrimEnd('\\'));
        bool changed;
        lock (Lock)
        {
            var before = Waiting.Count == 0 ? null : Waiting.Values.First().Why;
            Waiting[file] = (why, retry);
            changed = before != Waiting.Values.First().Why;
        }
        if (changed) Changed?.Invoke(Now);
    }

    public static void Saved(string file)
    {
        lock (Lock) if (!Waiting.Remove(file) || Waiting.Count > 0) return;
        FileOps.Log("zapis znowu działa: wszystkie zmiany są na dysku");
        Changed?.Invoke(null);
    }

    /// <summary>One more try for everything not saved; what is still wrong, or null.</summary>
    public static Problem? RetryNow()
    {
        List<Func<bool>> all;
        lock (Lock) all = Waiting.Values.Select(w => w.Retry).ToList(); // called outside the lock: they lock their own data
        foreach (var retry in all) retry(); // all of them: one file held by another program must not keep the rest unsaved
        return Now;
    }

    /// <summary>For tests: forgets what other tests left unsaved.</summary>
    internal static void Reset() { lock (Lock) Waiting.Clear(); }

    internal static string ReasonOf(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "denied",
        IOException when (ex.HResult & 0xFFFF) is 112 or 39 => "full", // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        _ => "other",
    };
}
