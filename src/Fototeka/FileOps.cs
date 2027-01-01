using System.Runtime.InteropServices;

namespace Fototeka;

/// <summary>Moving duplicates aside and sending them to the Recycle Bin.</summary>
public static class FileOps
{
    public sealed record Failure(string Name, string Error);

    /// <summary>Settings files people may open. Shared: every new instance builds its own type cache again.</summary>
    internal static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// Writes a file so that readers only ever see the old or the complete new version: write to a uniquely named
    /// temporary file next to it, then replace. A failed write leaves no temporary file behind.
    /// The data is on the disk before the old file is replaced (a power cut right after would otherwise leave a file of
    /// zeros under the real name); <paramref name="durable"/> = false skips that for files that are simply made again
    /// (thumbnails, map tiles, motion clips).
    /// </summary>
    public static void WriteAtomic(string path, Action<Stream> write, bool durable = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp";
        try
        {
            using (var s = File.Create(tmp))
            {
                write(s);
                if (durable) s.Flush(flushToDisk: true);
            }
            // the target can be held for a moment (antivirus / indexer scanning it, a reader): retry before giving up
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(tmp, path, overwrite: true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 8) { Thread.Sleep(50 * attempt); }
            }
        }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch { }
            Log($"zapis {Path.GetFileName(path)} nie powiódł się: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    /// <summary>Folder of fototeka.log; set by the program at start (tests leave it empty, so they never write a log).</summary>
    public static string? LogDir { get; set; }

    /// <summary>Problems worth knowing about later (settings that did not save…), kept in DataDir\fototeka.log.</summary>
    public static void Log(string message)
    {
        if (LogDir == null) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}";
        // one writer at a time: two appends at once fail with "file in use" and a line is lost
        lock (LogLock)
        {
            try
            {
                var file = Path.Combine(LogDir, "fototeka.log");
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 512 * 1024) File.Move(file, file + ".old", true);
                File.AppendAllText(file, line);
            }
            catch { }
        }
    }

    static readonly object LogLock = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> QuietCounts = new();

    /// <summary>
    /// For failures that are handled (the program goes on without that piece) but worth seeing in the log when
    /// something does not work for a user. At most 3 lines per place and run, so a folder full of broken files
    /// cannot fill the log.
    /// </summary>
    public static void LogQuiet(string where, Exception ex)
    {
        int n = QuietCounts.AddOrUpdate(where, 1, (_, c) => c + 1);
        if (n <= 3) Log($"{where}: {ex.GetType().Name}: {ex.Message}");
        else if (n == 4) Log($"{where}: kolejne takie błędy pomijam w tym uruchomieniu");
    }

    public static void WriteAtomic(string path, byte[] data, bool durable = true) => WriteAtomic(path, s => s.Write(data), durable);

    /// <summary>
    /// Makes Windows write a finished file from its memory to the disk. For a move to another drive: the original may
    /// go only when the copy would survive a power cut or a pulled out drive. Throws when the disk does not take it.
    /// </summary>
    public static void FlushToDisk(string path)
    {
        var marks = File.GetAttributes(path);
        bool readOnly = (marks & FileAttributes.ReadOnly) != 0; // copies keep the mark; it would refuse the open below
        if (readOnly) File.SetAttributes(path, marks & ~FileAttributes.ReadOnly);
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            s.Flush(flushToDisk: true);
        }
        finally { if (readOnly) File.SetAttributes(path, marks); }
    }

    /// <summary>A small file's text, or null when it is not there. Held by another program (antivirus, backup) for a
    /// moment: tried again; the last error is thrown.</summary>
    public static string? ReadTextPatiently(string file, int attempts = 4)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.Exists(file) ? File.ReadAllText(file) : null; }
            catch (Exception ex) when (IsHeld(ex) && attempt < attempts) { Thread.Sleep(100 * attempt); }
        }
    }

    /// <summary>The file could not be opened or read (which may pass), as opposed to a damaged content.</summary>
    public static bool IsHeld(Exception ex) => ex is IOException or UnauthorizedAccessException;

    /// <summary>
    /// Copies a settings file that can't be read to &lt;name&gt;.bad-&lt;time&gt; (once per content), so it can be recovered
    /// by hand before anything is saved over it. Returns the copy, or null when it could not be made (e.g. still locked).
    /// </summary>
    public static string? KeepBadCopy(string file)
    {
        try
        {
            var dir = Path.GetDirectoryName(file)!;
            var name = Path.GetFileName(file);
            foreach (var old in Directory.EnumerateFiles(dir, name + ".bad-*"))
                if (SameContent(old, file)) return old;
            var copy = Path.Combine(dir, $"{name}.bad-{DateTime.Now:yyyyMMdd-HHmmss}");
            File.Copy(file, copy, overwrite: false);
            return copy;
        }
        catch { return null; }
    }

    /// <summary>
    /// Copies a file without ever leaving a half-written copy under the real name (e.g. when the disk fills up):
    /// the copy goes to a temporary name and is renamed only when complete; a failed copy is removed.
    /// </summary>
    public static void CopyComplete(string source, string dest)
    {
        var tmp = dest + "." + Guid.NewGuid().ToString("N")[..8] + ".fototeka.tmp";
        try
        {
            File.Copy(source, tmp);
            File.Move(tmp, dest);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// <see cref="CopyComplete(string, string)"/> that reports the bytes copied so far (a big video moves the progress bar)
    /// and can be cancelled inside a file. Like File.Copy, the copy keeps the original's modification date (photos
    /// without EXIF are sorted by it) and its read-only / hidden marks.
    /// </summary>
    public static void CopyComplete(string source, string dest, Action<long> progress, CancellationToken ct)
    {
        var tmp = dest + "." + Guid.NewGuid().ToString("N")[..8] + ".fototeka.tmp";
        try
        {
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (var to = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                var buffer = new byte[1 << 20];
                long done = 0;
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    to.Write(buffer, 0, n);
                    done += n;
                    progress(done);
                }
            }
            var info = new FileInfo(source);
            File.SetLastWriteTimeUtc(tmp, info.LastWriteTimeUtc);
            var marks = info.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden);
            if (marks != 0) File.SetAttributes(tmp, File.GetAttributes(tmp) | marks);
            File.Move(tmp, dest);
        }
        catch
        {
            try { if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); } } catch { }
            throw;
        }
    }

    /// <summary>Deletes a file for good, also a read-only one, which Windows refuses; one that stays keeps its mark.</summary>
    internal static void DeleteFile(string path)
    {
        var marks = File.GetAttributes(path);
        bool readOnly = (marks & FileAttributes.ReadOnly) != 0;
        if (readOnly) File.SetAttributes(path, marks & ~FileAttributes.ReadOnly);
        try { File.Delete(path); }
        catch when (readOnly)
        {
            try { File.SetAttributes(path, marks); } catch { }
            throw;
        }
    }

    /// <summary>Moves the file to &lt;root&gt;\duplicates\&lt;same relative folder&gt;\name, adding " (2)" etc. on name clashes.</summary>
    public static string MoveToDuplicates(string path, string root)
    {
        var rel = Path.GetRelativePath(root, Path.GetDirectoryName(path)!);
        var destDir = rel == "." ? Library.DupFolderFor(root) : Path.Combine(Library.DupFolderFor(root), rel);
        Directory.CreateDirectory(destDir);
        var dest = UniqueName(Path.Combine(destDir, Path.GetFileName(path)));
        File.Move(path, dest);
        return dest;
    }

    /// <summary>
    /// Undo of <see cref="MoveToDuplicates"/>: each file goes back from To to From. Never overwrites: a taken From,
    /// or a To that is gone, is a failure. Folders inside "duplicates" left empty are removed (only empty ones).
    /// </summary>
    public static (List<(string From, string To)> Back, List<Failure> Failed) MoveBack(IReadOnlyList<(string From, string To)> moves)
    {
        var back = new List<(string From, string To)>();
        var failed = new List<Failure>();
        foreach (var (from, to) in moves)
        {
            var name = Path.GetFileName(from);
            try
            {
                if (!File.Exists(to)) { failed.Add(new(name, T("pliku nie ma już w folderze „duplicates”"))); continue; }
                if (File.Exists(from)) { failed.Add(new(name, T("na starym miejscu jest już inny plik"))); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                File.Move(to, from);
                back.Add((from, to));
                RemoveEmptyDupDirs(Path.GetDirectoryName(to)!);
            }
            catch (Exception ex) { failed.Add(new(name, ex.Message)); }
        }
        return (back, failed);
    }

    /// <summary>Removes dir and its parents while they are empty, up to and including the "duplicates" folder itself.</summary>
    static void RemoveEmptyDupDirs(string dir)
    {
        try
        {
            for (var d = dir; d != null; d = Path.GetDirectoryName(d))
            {
                if (Directory.EnumerateFileSystemEntries(d).Any()) return;
                Directory.Delete(d);
                if (string.Equals(Path.GetFileName(d), Library.DupFolderName, StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        catch (Exception ex) { LogQuiet("porządki w „duplicates”", ex); }
    }

    /// <summary>"name.jpg", or "name (2).jpg", "name (3).jpg"… if taken.</summary>
    public static string UniqueName(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
    }

    /// <summary>True when both files have exactly the same bytes.</summary>
    public static bool SameContent(string a, string b, CancellationToken ct = default)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
        using var sa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var sb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var ba = new byte[1 << 16];
        var bb = new byte[1 << 16];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int ra = sa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false);
            int rb = sb.ReadAtLeast(bb, bb.Length, throwOnEndOfStream: false);
            if (ra != rb || !ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, rb))) return false;
            if (ra == 0) return true;
        }
    }

    /// <summary>The longest path the Windows Shell takes for the Recycle Bin (MAX_PATH without the closing zero).</summary>
    internal const int MaxBinPath = 259;

    /// <summary>
    /// Sends files to the Recycle Bin; returns the reason for every file that could not go there. One bad file must not
    /// keep the rest: a path too long for the Recycle Bin makes Windows refuse the whole list, so such files are left out
    /// (never deleted for good instead), and a list that failed is sent again file by file.
    /// </summary>
    public static Dictionary<string, string> RecycleEach(IReadOnlyList<string> paths, Action<IReadOnlyList<string>>? recycle = null)
    {
        recycle ??= Recycle;
        var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fit = new List<string>();
        foreach (var p in paths)
            if (p.Length > MaxBinPath) failed[p] = T("ścieżka jest za długa dla Kosza Windows (ponad {0} znaków)", MaxBinPath);
            else fit.Add(p);
        try { recycle(fit); return failed; }
        catch (RecycleAbortedException ex) { foreach (var p in fit) failed[p] = ex.Message; return failed; } // the user's "no": not asked again
        catch (Exception ex) when (fit.Count <= 1) { foreach (var p in fit) failed[p] = ex.Message; return failed; }
        catch (Exception ex) { Log($"Kosz: {ex.Message} — próbuję po jednym pliku ({fit.Count})"); }
        for (int i = 0; i < fit.Count; i++)
        {
            if (!File.Exists(fit[i])) continue; // already in the Recycle Bin
            try { recycle([fit[i]]); }
            catch (RecycleAbortedException ex) { foreach (var p in fit.Skip(i)) failed[p] = ex.Message; break; }
            catch (Exception ex) { failed[fit[i]] = ex.Message; }
        }
        return failed;
    }

    const int FirstPart = 20, SmallestPart = 5, BiggestPart = 200;

    /// <summary>
    /// Sends many files to the Recycle Bin in parts of about half a second, so the page can show how far it is and stop
    /// between them. Files on a drive without a Recycle Bin go at the end as one list: Windows asks there whether to
    /// delete them for good, and it must ask once, not for every part.
    /// </summary>
    /// <param name="gone">how many files of the part being deleted are gone so far (from another thread)</param>
    /// <param name="partDone">a part and the reasons for its files that could not go (see <see cref="RecycleEach"/>)</param>
    public static void RecycleInParts(IReadOnlyList<string> paths, Action<int> gone, Action<IReadOnlyList<string>, Dictionary<string, string>> partDone,
        CancellationToken ct, Action<IReadOnlyList<string>>? recycle = null, Func<string, bool>? hasBin = null)
    {
        recycle ??= Recycle;
        hasBin ??= HasRecycleBin;
        var bins = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Bin(string path)
        {
            var root = Path.GetPathRoot(path) ?? "";
            return bins.TryGetValue(root, out var has) ? has : bins[root] = hasBin(root);
        }
        string? refused = null; // the user's "no": the rest is not asked about again
        void Send(IReadOnlyList<string> part)
        {
            try { recycle(part); }
            catch (RecycleAbortedException ex) { refused = ex.Message; throw; }
        }
        void Part(IReadOnlyList<string> part)
        {
            Dictionary<string, string> why;
            using (new GoneWatch(part, gone)) why = RecycleEach(part, Send);
            partDone(part, why);
        }

        var inParts = paths.Where(Bin).ToList();
        var atOnce = paths.Where(p => !Bin(p)).ToList();
        for (int at = 0, size = FirstPart; at < inParts.Count && refused == null; )
        {
            if (ct.IsCancellationRequested) return;
            var part = inParts.GetRange(at, Math.Min(size, inParts.Count - at));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Part(part);
            at += part.Count;
            if (clock.ElapsedMilliseconds < 250) size = Math.Min(size * 2, BiggestPart);
            else if (clock.ElapsedMilliseconds > 800) size = Math.Max(size / 2, SmallestPart);
            if (refused != null) atOnce.InsertRange(0, inParts.Skip(at));
        }
        if (atOnce.Count == 0 || ct.IsCancellationRequested) return;
        if (refused != null) partDone(atOnce, atOnce.ToDictionary(p => p, _ => refused, StringComparer.OrdinalIgnoreCase));
        else Part(atOnce);
    }

    /// <summary>Counts how many files of a list being deleted are gone already (Windows takes them in order).</summary>
    sealed class GoneWatch : IDisposable
    {
        readonly Timer _timer;
        readonly object _lock = new();
        bool _over;
        int _n;

        public GoneWatch(IReadOnlyList<string> files, Action<int> gone) => _timer = new Timer(_ =>
        {
            if (!Monitor.TryEnter(_lock)) return; // the last look still runs
            try
            {
                if (_over) return;
                while (_n < files.Count && !File.Exists(files[_n])) _n++;
                gone(_n);
            }
            finally { Monitor.Exit(_lock); }
        }, null, 300, 300);

        public void Dispose()
        {
            _timer.Dispose();
            lock (_lock) _over = true;
        }
    }

    /// <summary>Does this drive keep deleted files in the Recycle Bin? False when it is not sure (network, USB stick, card,
    /// "Don't move files to the Recycle Bin" set for the drive or by a policy).</summary>
    internal static bool HasRecycleBin(string root)
    {
        try
        {
            if (new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            const string explorer = @"Software\Microsoft\Windows\CurrentVersion\";
            static bool On(Microsoft.Win32.RegistryKey hive, string key, string value)
            {
                using var k = hive.OpenSubKey(key);
                return k?.GetValue(value) is int and not 0;
            }
            const string policy = explorer + @"Policies\Explorer";
            if (On(Microsoft.Win32.Registry.CurrentUser, policy, "NoRecycleFiles") || On(Microsoft.Win32.Registry.LocalMachine, policy, "NoRecycleFiles")) return false;
            var name = new System.Text.StringBuilder(64); // \?\Volume{…}\
            if (!GetVolumeNameForVolumeMountPoint(root, name, name.Capacity)) return false;
            var volume = name.ToString();
            int from = volume.IndexOf('{'), to = volume.IndexOf('}');
            return from > 0 && to > from
                && !On(Microsoft.Win32.Registry.CurrentUser, explorer + @"Explorer\BitBucket\Volume\" + volume[from..(to + 1)], "NukeOnDelete");
        }
        catch (Exception ex) { LogQuiet("czy dysk ma Kosz", ex); return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int length);

    /// <summary>The user answered "no" to a question of Windows.</summary>
    public sealed class RecycleAbortedException(string message) : IOException(message);

    /// <summary>Sends files to the Recycle Bin (recoverable). Runs on an STA thread as the Shell expects.</summary>
    static void Recycle(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        Sta.Run(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join('\0', paths) + "\0\0",
                // WANTNUKEWARNING: if a file can't go to the Recycle Bin, Windows asks instead of deleting it for good
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            int rc = SHFileOperation(ref op);
            if (rc != 0) throw new IOException(T("Windows zwrócił kod błędu {0}.", $"0x{rc:X}"));
            if (op.fAnyOperationsAborted) throw new RecycleAbortedException(T("Operacja została przerwana."));
        });
    }

    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
