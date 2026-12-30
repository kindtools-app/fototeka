using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Fototeka;

/// <summary>A connected device the photos can be backed up from (drive letter or phone/camera over MTP).</summary>
public sealed record DeviceInfo(string Id, string Name, string Kind, string Root, string? Letter = null)
{
    public const string Drive = "drive", Phone = "phone";
    public bool IsDrive => Kind == Drive;
}

/// <summary>One photo/video on a device. <see cref="Rel"/> is its path inside the device (used for de-duplication).</summary>
public sealed record SourceFile(string Rel, string Name, long Size, DateTime Modified, string Handle);

/// <summary>Reads photos from one device. Implementations: <see cref="DriveSource"/> (drive letter), <see cref="MtpSource"/> (phone).</summary>
public interface IMediaSource
{
    /// <param name="scope">"dcim" = camera folders only, "all" = every photo/video on the device</param>
    IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct);
    void CopyTo(SourceFile file, string destPath, CancellationToken ct);
    void Delete(SourceFile file);

    /// <summary>Folder the device's files are in, when it is a normal folder (drive letter); null for a phone.</summary>
    string? LocalRoot => null;
}

public interface IDeviceProvider
{
    List<DeviceInfo> List();
    /// <param name="forMove">the job may delete files from the device ("Przenieś"); otherwise it only reads them</param>
    IMediaSource Open(DeviceInfo device, bool forMove);
}

/// <summary>Values of <see cref="BackupConfig.Mode"/> (as saved in devices.json).</summary>
public static class BackupMode
{
    public const string Copy = "copy", Move = "move";
    public static bool IsValid(string? m) => m is Copy or Move;
}

/// <summary>Values of <see cref="BackupConfig.Scope"/>: camera folders only, or every photo/video on the device.</summary>
public static class BackupScope
{
    public const string Dcim = "dcim", All = "all";
    public static bool IsValid(string? s) => s is Dcim or All;
}

/// <summary>Values of <see cref="BackupConfig.Layout"/>: yyyy\yyyy-MM, the device's own folders, or one folder.</summary>
public static class BackupLayout
{
    public const string Month = "month", Device = "device", Flat = "flat";
    public static bool IsValid(string? l) => l is Month or Device or Flat;
}

/// <summary>Values of <see cref="BackupProgress.Phase"/> (read by the page).</summary>
public static class BackupPhase
{
    public const string Scan = "scan", Copy = "copy", Done = "done", Error = "error", Cancelled = "cancelled";
    /// <summary>Waiting for the user: after the copy little space would be left on the destination's drive (<see cref="Backup.AskBelow"/>).</summary>
    public const string Ask = "ask";
}

/// <summary>Backup settings of one device (saved in devices.json).</summary>
public sealed class BackupConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = DeviceInfo.Drive;
    public bool Auto { get; set; }
    public string Mode { get; set; } = BackupMode.Copy;
    public string Dest { get; set; } = "";
    public string Scope { get; set; } = BackupScope.Dcim;
    public string Layout { get; set; } = BackupLayout.Month;
    public bool AddToLibrary { get; set; } = true;
    /// <summary>Remind (Reminder.cs) when the last backup of this device is older than the set number of days.</summary>
    public bool Remind { get; set; } = true;
    /// <summary>Last backup started, whatever came of it (<see cref="LastResult"/>).</summary>
    public string? LastRun { get; set; }
    public string? LastResult { get; set; }
    /// <summary>
    /// Last backup that went through the whole device (not one that failed, e.g. on a locked phone, was cancelled or
    /// left out files it could not copy, unless it was the first one): the reminder counts the days from it. "" = none yet. Null in devices.json saved before 8.12.2026, where
    /// <see cref="LastRun"/> stands for it.
    /// </summary>
    public string? LastOk { get; set; }

    /// <summary>When the device was last backed up in full (for the reminder), or null.</summary>
    [JsonIgnore] public string? LastBackup => LastOk == null ? LastRun : LastOk.Length > 0 ? LastOk : null;

    /// <summary>"Przenieś": files are deleted from the device after their copy is verified. The one place that decides it.</summary>
    [JsonIgnore] public bool IsMove => Mode == BackupMode.Move;

    /// <summary>A copy for a running job (later changes of the settings don't alter what it copies to).</summary>
    public BackupConfig Snapshot() => (BackupConfig)MemberwiseClone();

    /// <summary>
    /// The remembered devices (devices.json); a missing or empty file means none yet. A file that exists but can't be
    /// read (held by another program for a moment, damaged) gives an empty list too — with <paramref name="keepBadCopy"/>
    /// it is first copied aside as devices.json.bad-&lt;time&gt;, so the settings and dates of the last backups are not lost
    /// when the list is saved again.
    /// </summary>
    public static List<BackupConfig> LoadAll(string file, bool keepBadCopy) => LoadAll(file, keepBadCopy, out _);

    /// <param name="unsafeToSave">the file exists, can't be read and could not be copied aside either (e.g. another
    /// program holds it): saving over it now would lose it for good</param>
    public static List<BackupConfig> LoadAll(string file, bool keepBadCopy, out bool unsafeToSave)
    {
        unsafeToSave = false;
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                if (!File.Exists(file)) return [];
                var text = File.ReadAllText(file);
                return string.IsNullOrWhiteSpace(text) ? [] : System.Text.Json.JsonSerializer.Deserialize<List<BackupConfig>>(text) ?? [];
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < 3) Thread.Sleep(100 * attempt);
            }
        }
        var copy = keepBadCopy ? FileOps.KeepBadCopy(file) : null;
        unsafeToSave = copy == null;
        FileOps.Log($"{Path.GetFileName(file)} nie daje się odczytać ({last?.GetType().Name}: {last?.Message})" + (copy != null ? $"; kopia: {Path.GetFileName(copy)}" : ""));
        return [];
    }
}

/// <summary>Live state of a running backup (read by the UI while the job runs).</summary>
public sealed class BackupProgress
{
    public string Phase { get; set; } = BackupPhase.Scan;     // scan | copy | done | error | cancelled
    /// <summary>"backup", or "sort" when an existing backup folder is being sorted into months (Reorganize.cs; Copied = files moved).</summary>
    public string Kind { get; set; } = "backup";
    public int Total { get; set; }
    public int Done { get; set; }
    public int Copied { get; set; }
    public int Skipped { get; set; }
    public int Moved { get; set; }
    public long Bytes { get; set; }
    /// <summary>Time spent listing the device (without the copying done in between), and reading its files: for the log.</summary>
    public TimeSpan ListTime { get; set; }
    public TimeSpan ReadTime { get; set; }
    public long ReadBytes { get; set; }
    public string? Current { get; set; }
    /// <summary>Size of <see cref="Current"/> as the device reports it (-1: unknown).</summary>
    public long CurrentSize { get; set; } = -1;
    /// <summary>The temp file the current file is being read into: its length is how far the read has got.</summary>
    public volatile string? CurrentTemp;
    /// <summary>Bytes of the files to copy (new ones, known before copying) and of those already dealt with.</summary>
    public long TotalBytes { get; set; }
    public long DoneBytes { get; set; }

    /// <summary>How much of the current file is read so far (the temp file grows while a big video is copied).</summary>
    public long CurrentBytes()
    {
        try { return CurrentTemp is { } t && new FileInfo(t) is { Exists: true } fi ? fi.Length : 0; }
        catch { return 0; }
    }

    public string? Message { get; set; }
    public bool Auto { get; set; }
    /// <summary>Another try of an automatic backup that found the phone locked (no toasts for these).</summary>
    public bool Retry { get; set; }
    /// <summary>Ended because the phone is locked; tried again until it is unlocked or unplugged.</summary>
    public bool Waiting { get; set; }
    /// <summary>First errors (for the UI); <see cref="Failed"/> counts all of them.</summary>
    public List<string> Errors { get; } = [];
    public int Failed { get; private set; }

    /// <summary>The job is still scanning or copying.</summary>
    public bool IsActive => Phase is BackupPhase.Scan or BackupPhase.Copy or BackupPhase.Ask;

    /// <summary>The space check before copying (set before the job asks: <see cref="BackupPhase.Ask"/>).</summary>
    public Backup.SpaceCheck? Space { get; set; }

    /// <summary>Copy for the UI (the backup thread may be adding errors at the same time).</summary>
    public List<string> ErrorsSnapshot(int max) { lock (Errors) return Errors.Take(max).ToList(); }

    public void Fail(string message)
    {
        Failed++;
        lock (Errors) if (Errors.Count < 50) Errors.Add(message);
    }
    public string Started { get; } = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
}

public static partial class Backup
{
    public const string TempFolder = ".fototeka-tmp";

    // ---------------------------------------------------------------- free space on the destination's drive
    // Agreed with the user 11.12.2026: before copying, add up the new files and compare with the free space. When they do
    // not fit, nothing is copied and the message gives both sizes; when less than AskBelow would be left, ask first.
    // While copying, a file is not started when less than KeepFree would stay (other programs may fill the disk meanwhile).

    /// <summary>Ask the user first when less than this would stay free after the copy.</summary>
    public const long AskBelow = 2L << 30;
    /// <summary>Never fill the drive below this (also the margin of the "does it fit" check).</summary>
    public const long KeepFree = 256L << 20;

    /// <summary>The new files of a run: their size and the free space on the destination's drive.</summary>
    public sealed record SpaceCheck(string Drive, long Needed, long Free)
    {
        public long After => Free - Needed;
    }

    public enum SpaceVerdict { Enough, Ask, TooLittle }

    public static SpaceVerdict Judge(long needed, long free) =>
        needed <= 0 || free == long.MaxValue ? SpaceVerdict.Enough
        : needed > free - KeepFree ? SpaceVerdict.TooLittle
        : free - needed < AskBelow ? SpaceVerdict.Ask
        : SpaceVerdict.Enough;

    /// <summary>Free bytes for this user on the drive of <paramref name="path"/> (also a folder not made yet; long.MaxValue when unknown). Tests replace it.</summary>
    internal static Func<string, long> FreeSpace = DriveFree;
    internal static long RealFreeSpace(string path) => DriveFree(path);

    static long DriveFree(string path)
    {
        try
        {
            var d = Path.GetFullPath(path);
            while (!Directory.Exists(d))
            {
                var up = Path.GetDirectoryName(d);
                if (up == null) return long.MaxValue;
                d = up;
            }
            return GetDiskFreeSpaceEx(d, out var avail, out _, out _) ? (long)avail : long.MaxValue;
        }
        catch { return long.MaxValue; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool GetDiskFreeSpaceEx(string dir, out ulong freeForUser, out ulong total, out ulong totalFree);

    /// <summary>"D:" (or the share of a network path) for messages.</summary>
    public static string DriveName(string path)
    {
        try { return (Path.GetPathRoot(Path.GetFullPath(path)) ?? path).TrimEnd('\\'); }
        catch { return path; }
    }

    /// <summary>A size for messages: "3,1 GB", "850 MB".</summary>
    public static string SizeText(long b)
    {
        var c = CultureInfo.GetCultureInfo(I18n.Lang);
        return b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", c) + " GB" : Math.Max(0, b >> 20).ToString("0", c) + " MB";
    }

    /// <summary>The drive filled up: stops the whole run (the next files would fail the same way).</summary>
    public sealed class NoSpaceException(string message) : IOException(message);

    /// <summary>Windows reports a full disk (ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL).</summary>
    static bool IsDiskFull(Exception ex) => ex is NoSpaceException || (ex.HResult & 0xFFFF) is 0x70 or 0x27;

    static NoSpaceException RanOut(string dest) =>
        new(T("Zabrakło miejsca na dysku {0} (wolne {1}). Kopia zatrzymana: zwolnij miejsce i uruchom ją ponownie. Skopiowane pliki zostają.",
            DriveName(dest), SizeText(Math.Max(0, FreeSpace(dest)))));
    const int MaxFailuresInRow = 20;
    static readonly TimeSpan StaleTemp = TimeSpan.FromHours(1);
    static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(5);

    /// <summary>Key of a device file in the backup index: same path, size and date = already backed up.</summary>
    public static string Key(SourceFile f) => $"{f.Rel.ToLowerInvariant()}|{f.Size}|{f.Modified.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond}";

    /// <summary>
    /// <see cref="Key"/> without the first folder of the path. On a phone that folder is the storage, named by the phone in
    /// its own language ("Internal storage" / "Pamięć wewnętrzna"): when the name changes, its files are still known and
    /// not read again (once that cost ~20 minutes for a phone full of videos).
    /// </summary>
    internal static string KeyInStorage(string key)
    {
        int slash = key.IndexOf('\\'), bar = key.IndexOf('|');
        return slash >= 0 && (bar < 0 || slash < bar) ? key[(slash + 1)..] : key;
    }

    /// <summary>
    /// The entry of a file already backed up, or null. Memory cards (FAT32) keep local time without the time zone, so
    /// after the switch between summer and winter time Windows shows every file of the card exactly one hour older or
    /// newer: such a file is known too (same path, same size). Phones are not affected. fototeka#83.
    /// </summary>
    static string? Find(SourceFile f, bool card, Dictionary<string, string> index, Dictionary<string, string>? inStorage)
    {
        var key = Key(f);
        if (index.TryGetValue(key, out var done) || inStorage != null && inStorage.TryGetValue(KeyInStorage(key), out done)) return done;
        if (!card || f.Modified < DateTime.MinValue.AddYears(1)) return null;
        return index.TryGetValue(Key(f with { Modified = f.Modified.AddHours(1) }), out done)
            || index.TryGetValue(Key(f with { Modified = f.Modified.AddHours(-1) }), out done) ? done : null;
    }

    /// <summary>The copy of <paramref name="tmp"/> that is already in the folder under its own name or as "name (2)", "name (3)"…, or null.</summary>
    static string? SameThere(string tmp, string target)
    {
        var dir = Path.GetDirectoryName(target)!;
        string stem = Path.GetFileNameWithoutExtension(target), ext = Path.GetExtension(target);
        var p = target;
        for (int i = 2; File.Exists(p); p = Path.Combine(dir, $"{stem} ({i++}){ext}"))
            if (FileOps.SameContent(tmp, p)) return p;
        return null;
    }

    /// <summary>The index by <see cref="KeyInStorage"/>.</summary>
    static Dictionary<string, string> InStorage(Dictionary<string, string> index, string dest)
    {
        var d = new Dictionary<string, string>(index.Count);
        foreach (var (k, v) in index)
        {
            var key = KeyInStorage(k);
            // the same file under two storage names, backed up twice: keep the copy that is still there
            // (move mode deletes from the phone only when that copy exists)
            if (!d.TryAdd(key, v) && d[key] != v && !File.Exists(Path.Combine(dest, d[key]))) d[key] = v;
        }
        return d;
    }

    /// <summary>The path is the folder <paramref name="root"/> or inside it.</summary>
    public static bool IsInside(string path, string root)
    {
        // with one trailing separator (a drive root "D:\" already has it)
        static string Dir(string d) { var f = Path.GetFullPath(d); return f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar; }
        var p = Dir(path);
        var r = Dir(root);
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Copies (or moves) new photos from the device to <see cref="BackupConfig.Dest"/>.
    /// <paramref name="index"/> maps <see cref="Key"/> to the backed-up file (relative to Dest), so a second run copies nothing again,
    /// even if the files were renamed or sorted in the destination later.
    /// Nothing is overwritten. In move mode a file is deleted from the device only after its copy was verified, and only
    /// while <paramref name="stillMove"/> (the live setting) says so: switching to "copy" stops the deleting at once.
    /// </summary>
    /// <param name="confirmLowSpace">asks the user whether to copy when little space would be left (null: copy)</param>
    public static void Run(IMediaSource src, BackupConfig cfg, Dictionary<string, string> index, Action saveIndex, BackupProgress prog,
        CancellationToken ct, Func<bool>? stillMove = null, Func<SpaceCheck, bool>? confirmLowSpace = null)
    {
        // never back up onto the device itself: the copy would be lost with the card, and in move mode deleted with it
        if (src.LocalRoot is { } root && IsInside(cfg.Dest, root))
            throw new IOException(T("Folder kopii ({0}) jest na tym samym urządzeniu, z którego robiona jest kopia — wybierz folder na innym dysku.", cfg.Dest));
        if (src is DriveSource drive) drive.Exclude = cfg.Dest;

        // The list says "already copied", but the folder with the copies is gone (deleted, or a new disk): the copies do
        // not exist any more, so this is a first backup again, not "nothing new". A drive that is only unplugged is an error.
        if (index.Count > 0 && !Directory.Exists(cfg.Dest))
        {
            if (!Directory.Exists(Path.GetPathRoot(Path.GetFullPath(cfg.Dest))))
                throw new IOException(T("Dysk {0} z folderem kopii nie jest dostępny. Podłącz go i uruchom kopię ponownie.", DriveName(cfg.Dest)));
            FileOps.Log($"folderu kopii {cfg.Dest} nie ma, choć spis zna {index.Count} skopiowanych plików — kopiuję od nowa");
            index.Clear();
        }

        prog.Phase = BackupPhase.Scan;
        // The device is listed in full first: the size of the new files is checked against the free space before anything
        // is copied, and in move mode nothing is deleted from the device while its folders are still being read.
        var files = Listed(src, cfg.Scope, prog, ct).ToList();
        if (ct.IsCancellationRequested) { prog.Phase = BackupPhase.Cancelled; return; }

        // the temp folder (in the destination) is made when the first file is read, not for a run that copies nothing
        string? tmpDir = null;
        string Tmp()
        {
            if (tmpDir != null) return tmpDir;
            var dir = Path.Combine(cfg.Dest, TempFolder);
            Directory.CreateDirectory(dir);
            File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden); // the library scan skips hidden folders
            RemoveStaleTemp(dir);
            return tmpDir = dir;
        }
        // a phone (no drive letter) is also looked up without its storage's name, which can change; a card's paths have none
        var inStorage = src.LocalRoot == null ? InStorage(index, cfg.Dest) : null;

        bool Known(SourceFile f) => Find(f, src.LocalRoot != null, index, inStorage) != null;
        var space = new SpaceCheck(DriveName(cfg.Dest), files.Where(f => !Known(f)).Sum(f => Math.Max(0, f.Size)), FreeSpace(cfg.Dest));
        prog.Space = space;
        prog.TotalBytes = space.Needed; // progress by bytes: one big video moves the bar too
        switch (Judge(space.Needed, space.Free))
        {
            case SpaceVerdict.TooLittle:
                throw new NoSpaceException(T("Za mało miejsca na dysku {0}: nowe zdjęcia i filmy do skopiowania zajmą {1}, a wolne jest {2}. Zwolnij najpierw miejsce na dysku.",
                    space.Drive, SizeText(space.Needed), SizeText(space.Free)));
            case SpaceVerdict.Ask when confirmLowSpace != null:
                if (!confirmLowSpace(space))
                {
                    prog.Message = T("Nie kopiowano: po kopii zostałoby za mało miejsca na dysku {0}.", space.Drive);
                    prog.Phase = BackupPhase.Cancelled;
                    return;
                }
                prog.Phase = BackupPhase.Copy;
                break;
        }

        int failedInRow = 0, savedCount = index.Count;
        var sinceSave = Stopwatch.StartNew();
        // move only when the job started in move mode AND the setting still says so right before each delete
        Func<bool> mayDelete = cfg.IsMove ? stillMove ?? (() => true) : () => false;

        try
        {
            foreach (var f in files)
            {
                if (ct.IsCancellationRequested) { prog.Phase = BackupPhase.Cancelled; break; }
                prog.Current = f.Rel;
                prog.CurrentSize = f.Size > 0 ? f.Size : -1;
                bool counted = !Known(f); // in TotalBytes (decided before BackupOne adds it to the index)
                try
                {
                    BackupOne(src, cfg, f, Tmp, index, inStorage, mayDelete, prog, ct);
                    failedInRow = 0;
                    // the index can be over a megabyte: written when it has new entries, at most every few seconds, and at the end
                    if (index.Count != savedCount && sinceSave.Elapsed >= SaveEvery) { saveIndex(); savedCount = index.Count; sinceSave.Restart(); }
                }
                catch (OperationCanceledException) { prog.Phase = BackupPhase.Cancelled; break; }
                // a full drive: stop at once (every next file would fail too), with a message that says so
                catch (Exception ex) when (IsDiskFull(ex)) { throw ex as NoSpaceException ?? RanOut(cfg.Dest); }
                catch (Exception ex)
                {
                    prog.Fail($"{f.Rel}: {ex.Message}");
                    // many failures in a row: the device was most likely unplugged or locked — stop instead of failing every file
                    if (++failedInRow >= MaxFailuresInRow)
                        throw new IOException(T("Przerwano po {0} błędach z rzędu — czy urządzenie jest nadal podłączone i odblokowane? Ostatni błąd: {1}", MaxFailuresInRow, ex.Message));
                }
                finally
                {
                    prog.Done++;
                    if (counted) prog.DoneBytes += Math.Max(0, f.Size);
                    prog.CurrentTemp = null;
                }
            }
        }
        finally
        {
            saveIndex(); // also after an error / cancel: files copied so far are not copied again next time
            try { if (tmpDir != null && Directory.Exists(tmpDir) && !Directory.EnumerateFileSystemEntries(tmpDir).Any()) Directory.Delete(tmpDir); } catch { }
            prog.Current = null;
        }
        if (prog.Phase != BackupPhase.Cancelled) prog.Phase = BackupPhase.Done;
    }

    /// <summary>The device's files as they are found: counts them (shown while listing), times the listing alone (not
    /// the copying done in between) and switches to the copy phase when the list is complete.</summary>
    static IEnumerable<SourceFile> Listed(IMediaSource src, string scope, BackupProgress prog, CancellationToken ct)
    {
        var sw = new Stopwatch();
        using var e = src.Enumerate(scope, ct).GetEnumerator();
        while (true)
        {
            sw.Start();
            bool more = e.MoveNext();
            sw.Stop();
            prog.ListTime = sw.Elapsed;
            if (!more) break;
            prog.Total++;
            yield return e.Current;
        }
        prog.Phase = BackupPhase.Copy;
    }

    [GeneratedRegex("^[0-9a-f]{32}(\\.[^.]*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TempName();

    /// <summary>Our temp files (GUID names) left behind by a job that was killed (program closed mid-copy).</summary>
    static void RemoveStaleTemp(string tmpDir)
    {
        try
        {
            foreach (var f in new DirectoryInfo(tmpDir).EnumerateFiles())
                if (TempName().IsMatch(f.Name) && DateTime.UtcNow - f.LastWriteTimeUtc > StaleTemp)
                    try { f.Delete(); } catch { }
        }
        catch (Exception logEx) { FileOps.LogQuiet("sprzątanie starych plików tymczasowych", logEx); }
    }

    static string NewTemp(string tmpDir, SourceFile f) => Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + Path.GetExtension(f.Name));

    static void BackupOne(IMediaSource src, BackupConfig cfg, SourceFile f, Func<string> tmpDir, Dictionary<string, string> index,
        Dictionary<string, string>? inStorage, Func<bool> mayDelete, BackupProgress prog, CancellationToken ct)
    {
        var key = Key(f);
        if (Find(f, src.LocalRoot != null, index, inStorage) is { } done)
        {
            // already backed up earlier; in move mode remove it from the device now — only if our copy is still there
            // and has exactly the same bytes as the file on the device (read again: the index alone proves nothing)
            var copy = Path.Combine(cfg.Dest, done);
            if (mayDelete() && SizeMatches(copy, f))
            {
                if (DeviceFileEquals(src, f, copy, tmpDir(), prog, ct))
                {
                    if (mayDelete()) { FileOps.FlushToDisk(copy); src.Delete(f); prog.Moved++; }
                }
                else prog.Fail($"{f.Rel}: " + T("kopia w folderze docelowym różni się od pliku na urządzeniu — plik zostaje na urządzeniu"));
            }
            prog.Skipped++;
            return;
        }

        // other programs may have filled the drive since the check before copying
        if (f.Size > 0 && FreeSpace(cfg.Dest) - f.Size < KeepFree) throw RanOut(cfg.Dest);
        var tmp = NewTemp(tmpDir(), f);
        try
        {
            Read(src, f, tmp, prog, ct);
            var len = new FileInfo(tmp).Length;
            if (f.Size > 0 && len != f.Size) throw new IOException(T("niepełna kopia ({0} z {1} B)", len, f.Size));
            if (f.Modified > DateTime.MinValue.AddYears(1)) File.SetLastWriteTime(tmp, f.Modified);

            var dir = TargetDir(cfg, f, tmp);
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, f.Name);
            bool made = false;
            // Only a byte-for-byte identical file counts as "already there" — in move mode the original is deleted
            // next, so a different photo that merely has the same name and size must not match.
            if (SameThere(tmp, target) is { } there)
            {
                target = there;
                File.Delete(tmp);
                prog.Skipped++;
            }
            else
            {
                target = FileOps.UniqueName(target);
                File.Move(tmp, target);
                made = true;
                prog.Copied++;
                prog.Bytes += len;
            }
            // move: the original goes only when the copy is provably complete (a device that does not report the size keeps its file)
            // and the device file, read once more, has exactly the bytes of our copy (a read that came back damaged but
            // with the right length must not cost the only good copy)
            // Only then does it count as backed up: a copy that could not be compared (cable pulled out) is read again next time.
            if (f.Size > 0 && len == f.Size && SizeMatches(target, f) && mayDelete())
            {
                if (DeviceFileEquals(src, f, target, tmpDir(), prog, ct))
                {
                    index[key] = Path.GetRelativePath(cfg.Dest, target);
                    // on the disk, not only in the memory of Windows, before the only other copy goes
                    if (mayDelete()) { FileOps.FlushToDisk(target); src.Delete(f); prog.Moved++; }
                }
                else
                {
                    // one of the two reads was damaged: the copy made a moment ago proves nothing, and kept in the list it would
                    // never be made again. The photo is still on the device: the next backup copies it afresh.
                    if (made) { File.Delete(target); prog.Copied--; prog.Bytes -= len; }
                    prog.Fail($"{f.Rel}: " + T("kopia w folderze docelowym różni się od pliku na urządzeniu — plik zostaje na urządzeniu"));
                }
            }
            else index[key] = Path.GetRelativePath(cfg.Dest, target);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>Reads a device file into <paramref name="dest"/>, counting the time and bytes (the speed goes to the log).</summary>
    static void Read(IMediaSource src, SourceFile f, string dest, BackupProgress prog, CancellationToken ct)
    {
        long t0 = Stopwatch.GetTimestamp();
        prog.CurrentTemp = dest;
        try { src.CopyTo(f, dest, ct); }
        finally
        {
            prog.ReadTime += Stopwatch.GetElapsedTime(t0);
            try { prog.ReadBytes += new FileInfo(dest).Length; } catch { }
        }
    }

    static bool SizeMatches(string path, SourceFile f)
    {
        var fi = new FileInfo(path);
        return f.Size > 0 && fi.Exists && fi.Length == f.Size;
    }

    /// <summary>Reads the device file again into a temp file and compares it byte for byte with <paramref name="copy"/>.</summary>
    static bool DeviceFileEquals(IMediaSource src, SourceFile f, string copy, string tmpDir, BackupProgress prog, CancellationToken ct)
    {
        var tmp = NewTemp(tmpDir, f);
        try
        {
            Read(src, f, tmp, prog, ct);
            return new FileInfo(tmp).Length == f.Size && FileOps.SameContent(tmp, copy);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>Destination folder: by the date the photo was taken (EXIF / video metadata, else file date), or as on the device.</summary>
    static string TargetDir(BackupConfig cfg, SourceFile f, string copied)
    {
        switch (cfg.Layout)
        {
            case BackupLayout.Flat:
                return cfg.Dest;
            case BackupLayout.Device:
                var rel = Path.GetDirectoryName(f.Rel) ?? "";
                return Path.Combine(cfg.Dest, string.Join(Path.DirectorySeparatorChar, rel.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Select(Safe)));
            default:
                return MonthDir(cfg.Dest, TakenDate(copied) ?? f.Modified);
        }
    }

    /// <summary>&lt;dest&gt;\yyyy\yyyy-MM — the "month" layout (also used when sorting an existing flat backup, Reorganize.cs).</summary>
    internal static string MonthDir(string dest, DateTime d) =>
        Path.Combine(dest, d.ToString("yyyy", CultureInfo.InvariantCulture), d.ToString("yyyy-MM", CultureInfo.InvariantCulture));

    /// <summary>When the photo / video was taken (EXIF, video metadata), or null.</summary>
    internal static DateTime? TakenDate(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            bool video = Library.VideoExtensions.Contains(fi.Extension);
            var m = video ? Library.ReadVideoMeta(path, fi.Length, fi.LastWriteTimeUtc.Ticks) : Library.ReadMeta(path, fi.Length, fi.LastWriteTimeUtc.Ticks);
            if (m.Taken != null && DateTime.TryParse(m.Taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        }
        catch (Exception logEx) { FileOps.LogQuiet("data zdjęcia do folderu docelowego", logEx); }
        return null;
    }

    /// <summary>Removes characters Windows does not allow in file/folder names (device names, MTP folder names).</summary>
    public static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return s.Length == 0 ? "_" : s;
    }
}
