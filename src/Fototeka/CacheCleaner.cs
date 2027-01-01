namespace Fototeka;

/// <summary>
/// Files the program made itself and can make again: thumbnails, previews (HEIC, big tiles, clips of motion photos) and
/// street map tiles. After a full scan the ones not used for 30 days go; Settings show their size and can remove all.
/// Only ever touches the three folders below, never a photo or the user's own lists.
/// </summary>
public static class CacheCleaner
{
    static readonly TimeSpan Unused = TimeSpan.FromDays(30);
    /// <summary>A tile is asked for again when it is 30 days old (Tiles.cs), so an older one was not looked at since.</summary>
    static readonly TimeSpan OldTile = TimeSpan.FromDays(60);
    static readonly TimeSpan Every = TimeSpan.FromDays(1);

    // files of a folder that was replaced by a link are somebody else's
    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    static readonly object Gate = new();

    public sealed record Sizes(long Thumbs, long Previews, long Map);

    static IEnumerable<FileInfo> Files(string dir)
    {
        var d = new DirectoryInfo(dir);
        return d.Exists ? d.EnumerateFiles("*", Deep) : [];
    }

    /// <summary>thumbs\ab\KEY.jpg is a thumbnail, KEY_2560.jpg and KEY_t1080.jpg are previews.</summary>
    static bool IsPreview(FileInfo f) => f.Name.Contains('_');

    public static Sizes Measure(Library library)
    {
        long thumbs = 0, previews = 0;
        foreach (var f in Files(library.ThumbDir)) { if (IsPreview(f)) previews += f.Length; else thumbs += f.Length; }
        previews += Files(library.MotionDir).Sum(f => f.Length);
        return new Sizes(thumbs, previews, Files(library.TileDir).Sum(f => f.Length));
    }

    /// <summary>Settings → Wyczyść: everything. Files in use at this moment stay.</summary>
    public static void Clear(Library library)
    {
        lock (Gate)
            foreach (var dir in new[] { library.ThumbDir, library.MotionDir, library.TileDir })
                foreach (var f in Files(dir).ToList()) Delete(f);
    }

    /// <summary>After a scan, at most once a day.</summary>
    public static void CleanIfDue(Library library)
    {
        var mark = Path.Combine(library.DataDir, "cache-cleaned");
        try
        {
            if (File.Exists(mark) && DateTime.UtcNow - File.GetLastWriteTimeUtc(mark) is var ago && ago >= TimeSpan.Zero && ago < Every) return;
            if (Clean(library, DateTime.UtcNow) is not { } gone) return;
            File.WriteAllText(mark, "");
            if (gone > 0) FileOps.Log($"pamięć podręczna: usunięto {gone} nieużywanych plików");
        }
        catch (Exception ex) { FileOps.LogQuiet("sprzątanie pamięci podręcznej", ex); }
    }

    /// <summary>
    /// Removes what was not used for a long time; returns how many files, or null when it is not the time for it.
    /// A thumbnail goes only when its photo is no longer in the library: making all of them again would take long. With a
    /// folder missing (an unplugged drive, perhaps for months: "Zostaw na stałe") nothing can be said about its photos, so
    /// all thumbnails stay and only unused previews and map tiles go. With an empty library nothing goes.
    /// </summary>
    internal static int? Clean(Library library, DateTime now)
    {
        if (library.Scanning) return null;
        bool complete = library.LastScanComplete;
        var keys = library.All.Select(Library.CacheKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (complete && keys.Count == 0) return null;
        int gone = 0;
        lock (Gate)
        {
            foreach (var f in Files(library.ThumbDir))
                if (now - f.LastWriteTimeUtc > Unused && (IsPreview(f) || complete && !keys.Contains(Path.GetFileNameWithoutExtension(f.Name))) && Delete(f)) gone++;
            foreach (var f in Files(library.MotionDir))
                if (now - f.LastWriteTimeUtc > Unused && Delete(f)) gone++;
            foreach (var f in Files(library.TileDir))
                if (now - f.LastWriteTimeUtc > OldTile && Delete(f)) gone++;
        }
        return gone;
    }

    /// <summary>A preview was shown again: its date says when it was last used (Windows' own "last access" is often off).</summary>
    public static void Used(string file)
    {
        try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Every) File.SetLastWriteTimeUtc(file, DateTime.UtcNow); }
        catch (Exception ex) { FileOps.LogQuiet("data użycia podglądu", ex); }
    }

    static bool Delete(FileInfo f)
    {
        try { f.Delete(); return true; }
        catch { return false; } // shown right now: next time
    }
}
