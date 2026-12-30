namespace Fototeka;

/// <summary>
/// Where Fototeka keeps its data (settings, favourites, thumbnails, map tiles, caches). Portable: the "Dane" folder next
/// to the exe, so nothing lands on C: when the program lives on another drive (C: was nearly full). Order:
/// 1. FOTOTEKA_DATA (a separate profile, e.g. for tests);
/// 2. &lt;exe folder&gt;\Dane, when files can be written there;
/// 3. %LOCALAPPDATA%\Fototeka (the old place), e.g. for an exe in Program Files.
/// The first start with "Dane" copies the old folder over (Migrate); the old folder is left for the user to delete.
/// </summary>
public static class DataLocation
{
    public const string FolderName = "Dane";
    const string Pending = ".migracja-w-toku"; // heavy folders still being copied (resumed at the next start)

    // Big folders that may be copied after the window opens: until a file arrives, it is simply made again.
    static readonly string[] Heavy = ["thumbs", "tiles", "motion"];
    // WebView2 holds the browser cache (hundreds of MB): only the page's saved view settings (localStorage) are kept.
    static readonly string WebStorage = Path.Combine("WebView2", "EBWebView", "Default", "Local Storage");

    public static string LegacyDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fototeka");

    public static string? ExeDir => Path.GetDirectoryName(Environment.ProcessPath); // AppContext.BaseDirectory is unreliable in single-file

    public static string Resolve(string? custom, string? exeDir, string legacy)
    {
        if (!string.IsNullOrEmpty(custom)) return Path.GetFullPath(custom);
        if (!string.IsNullOrEmpty(exeDir))
        {
            var portable = Path.Combine(exeDir, FolderName);
            if (Directory.Exists(portable) ? CanWrite(portable) : CanWrite(exeDir)) return portable;
        }
        return legacy;
    }

    /// <summary>A trial file can be created (and is removed again) in the folder.</summary>
    public static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".fototeka-test-" + Guid.NewGuid().ToString("N")[..8]);
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// First start with the portable folder: copies the old data folder into it. Settings, favourites, device setups
    /// and caches are copied before the program starts; thumbnails, map tiles and motion clips in the background
    /// (returned task). Never deletes or overwrites anything. Returns null when there is nothing to do.
    /// </summary>
    public static Task? Migrate(string legacy, string target)
    {
        var pending = Path.Combine(target, Pending);
        if (!File.Exists(pending))
        {
            if (Directory.Exists(target) || !Directory.Exists(legacy) || !Directory.EnumerateFileSystemEntries(legacy).Any()) return null;
            Directory.CreateDirectory(target);
            File.WriteAllText(pending, legacy);
            FileOps.Log($"przenoszenie danych: {legacy} → {target} (stary folder zostaje, można go usunąć samemu)");
        }
        else
        {
            // resumed: the marker names the old folder (an empty marker = closed right while writing it)
            var saved = File.ReadAllText(pending).Trim();
            if (saved.Length > 0) legacy = saved;
            FileOps.Log($"przenoszenie danych: dokończenie po przerwaniu ({legacy} → {target})");
        }
        // Settings, favourites, device setups and caches — also when resuming: the previous start may have been
        // interrupted while copying them. Files already in the new folder are never overwritten.
        CopySmall(legacy, target);

        return Task.Run(() => Work.LowPriority(() =>
        {
            var (files, failed) = (0, 0);
            try
            {
                foreach (var name in Heavy)
                {
                    var src = Path.Combine(legacy, name);
                    if (Directory.Exists(src)) CopyTree(src, Path.Combine(target, name), ref files, ref failed);
                }
                File.Delete(pending);
                FileOps.Log($"przenoszenie danych zakończone: miniatury i mapa ({files} plików, nieudane: {failed})");
            }
            catch (Exception ex) { FileOps.Log($"przenoszenie danych przerwane (dokończy się przy następnym starcie): {ex.Message}"); }
        }));
    }

    /// <summary>Everything except the heavy folders and the browser cache (only its saved page settings are copied).</summary>
    static void CopySmall(string legacy, string target)
    {
        if (!Directory.Exists(legacy)) return;
        var (files, failed) = (0, 0);
        foreach (var f in Directory.EnumerateFiles(legacy))
            if (!Path.GetFileName(f).Equals(Pending, StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(f).Equals(DataLock.FileName, StringComparison.OrdinalIgnoreCase))
                Copy(f, Path.Combine(target, Path.GetFileName(f)), ref files, ref failed);
        foreach (var d in Directory.EnumerateDirectories(legacy))
        {
            var name = Path.GetFileName(d);
            if (Heavy.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals("WebView2", StringComparison.OrdinalIgnoreCase)) continue;
            CopyTree(d, Path.Combine(target, name), ref files, ref failed);
        }
        var web = Path.Combine(legacy, WebStorage);
        if (Directory.Exists(web)) CopyTree(web, Path.Combine(target, WebStorage), ref files, ref failed);
        FileOps.Log($"przenoszenie danych: ustawienia i pamięć podręczna skopiowane ({files} plików, nieudane: {failed}); miniatury i mapa kopiują się w tle");
    }

    static void CopyTree(string src, string dest, ref int files, ref int failed)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dest, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Copy(f, to, ref files, ref failed);
        }
    }

    static void Copy(string from, string to, ref int files, ref int failed)
    {
        if (File.Exists(to)) return; // made meanwhile, or copied by an interrupted earlier run
        try { FileOps.CopyComplete(from, to); files++; }
        catch (Exception ex)
        {
            if (File.Exists(to)) return;
            if (++failed <= 5) FileOps.Log($"przenoszenie danych: {from}: {ex.Message}");
        }
    }

    /// <summary>
    /// Root of the drive the exe is on (e.g. "D:\") when that is not the Windows drive — default place for albums and
    /// device backups, so they don't fill C:. Null for an exe on the Windows drive.
    /// </summary>
    public static string? ExeDriveRoot()
    {
        var exe = ExeDir;
        if (string.IsNullOrEmpty(exe)) return null;
        var root = Path.GetPathRoot(exe);
        var sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || string.Equals(root, sys, StringComparison.OrdinalIgnoreCase) ? null : root;
    }
}
