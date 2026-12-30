using System.Globalization;
using System.Text.Json;

namespace Fototeka;

/// <summary>
/// Remembers devices and their backup settings, watches for devices being plugged in and runs the backups.
/// A device with "auto" on is backed up each time it appears (also when it is already connected at start-up).
/// </summary>
public sealed class DeviceManager : IDisposable
{
    readonly string _file;
    readonly string _indexDir;
    readonly IDeviceProvider _provider;
    readonly Library? _library;
    readonly object _lock = new();
    List<BackupConfig> _configs = [];
    Dictionary<string, DeviceInfo> _connected = new();
    readonly Dictionary<string, (BackupProgress Prog, CancellationTokenSource Cts)> _jobs = new();
    /// <summary>
    /// Phones plugged in locked (or before "file transfer" was chosen): their automatic backup found no storage. It is
    /// tried again on every check while the phone stays connected, so it starts by itself once the phone is unlocked.
    /// </summary>
    readonly HashSet<string> _waitUnlock = new();
    public static TimeSpan RetryLockedEvery { get; set; } = TimeSpan.FromSeconds(8);
    DateTime _lastLockedTry;
    Timer? _timer;
    int _polling;
    bool _firstPoll = true;

    public DeviceManager(string dataDir, IDeviceProvider provider, Library? library)
    {
        _file = Path.Combine(dataDir, "devices.json");
        _indexDir = Path.Combine(dataDir, "backup-index");
        _provider = provider;
        _library = library;
        _configs = BackupConfig.LoadAll(_file, keepBadCopy: true, out _fileHeld);
    }

    // devices.json could not be read nor copied aside (held by another program): it is not saved over until one of the
    // two works (SaveConfigs); changes stay in memory meanwhile. Guarded by _lock.
    bool _fileHeld;

    /// <summary>Start watching for devices (every few seconds).</summary>
    public void Start(TimeSpan? every = null)
    {
        var t = every ?? TimeSpan.FromSeconds(4);
        _timer = new Timer(_ => Poll(), null, TimeSpan.FromSeconds(1), t);
    }

    /// <summary>Refresh the list of connected devices; auto-backup the ones that just appeared.</summary>
    public void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            List<DeviceInfo> now;
            try { now = _provider.List(); } catch (Exception ex) { FileOps.LogQuiet("lista urządzeń", ex); return; }
            List<string> appeared, retry = [];
            lock (_lock)
            {
                var map = now.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
                appeared = map.Keys.Where(id => !_connected.ContainsKey(id)).ToList();
                _connected = map;
                _waitUnlock.RemoveWhere(id => !map.ContainsKey(id)); // unplugged: stop waiting
                // still locked phones: try again now and then (each try lists the phone's top folders only)
                if (_waitUnlock.Count > 0 && DateTime.UtcNow - _lastLockedTry >= RetryLockedEvery)
                {
                    _lastLockedTry = DateTime.UtcNow;
                    retry = _waitUnlock.Where(id => !appeared.Contains(id) && !IsActive(id)).ToList();
                }
                _firstPoll = false;
                // keep the name / drive letter of remembered devices up to date
                foreach (var c in _configs)
                    if (map.TryGetValue(c.Id, out var d) && c.Name != d.Name) c.Name = d.Name;
            }
            foreach (var id in appeared)
            {
                BackupConfig? cfg;
                lock (_lock) cfg = _configs.FirstOrDefault(c => c.Id == id);
                if (cfg is { Auto: true }) StartJob(id, auto: true);
            }
            foreach (var id in retry) StartJob(id, auto: true, retry: true);
        }
        finally { Volatile.Write(ref _polling, 0); }
    }

    public bool Ready { get { lock (_lock) return !_firstPoll; } }

    const string DestFolder = "Kopie z urządzeń";

    /// <summary>
    /// Default backup folder: on the exe's drive (portable Fototeka, keeps C: free); else D: when there is one; else
    /// Pictures. Never on the device itself (<paramref name="deviceRoot"/>: the drive of a card / USB device, e.g. when
    /// Fototeka itself runs from that stick).
    /// </summary>
    public static string DefaultDest(string deviceName, string? deviceRoot = null)
    {
        bool OnDevice(string dir) => deviceRoot != null && Backup.IsInside(dir, Path.GetPathRoot(Path.GetFullPath(deviceRoot)) ?? deviceRoot);
        var candidates = new List<string>();
        if (DataLocation.ExeDriveRoot() is { } root) candidates.Add(Path.Combine(root, DestFolder));
        if (Directory.Exists(@"D:\")) candidates.Add(@"D:\" + DestFolder);
        var baseDir = candidates.FirstOrDefault(c => !OnDevice(c))
                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), DestFolder);
        return Path.Combine(baseDir, Backup.Safe(deviceName));
    }

    static string DefaultDest(DeviceInfo d) => DefaultDest(d.Name, d.IsDrive ? d.Root : null);

    public object ClientList()
    {
        lock (_lock)
        {
            var ids = _connected.Keys.Concat(_configs.Select(c => c.Id)).Distinct().ToList();
            var rem = Reminder.Load(DataDir);
            return new
            {
                ready = !_firstPoll,
                reminder = new { enabled = rem.Enabled, days = rem.Days, snoozeUntil = rem.SnoozeUntil?.ToString("s", CultureInfo.InvariantCulture) },
                devices = ids.Select(id =>
                {
                    _connected.TryGetValue(id, out var d);
                    var c = _configs.FirstOrDefault(x => x.Id == id);
                    _jobs.TryGetValue(id, out var job);
                    var name = d?.Name ?? c?.Name ?? id;
                    return new
                    {
                        id,
                        name,
                        kind = d?.Kind ?? c?.Kind ?? DeviceInfo.Drive,
                        letter = d?.Letter,
                        connected = d != null,
                        saved = c != null,
                        auto = c?.Auto ?? false,
                        mode = c?.Mode ?? BackupMode.Copy,
                        dest = c?.Dest ?? (d != null ? DefaultDest(d) : DefaultDest(name)),
                        scope = c?.Scope ?? BackupScope.Dcim,
                        layout = c?.Layout ?? BackupLayout.Month,
                        addToLibrary = c?.AddToLibrary ?? true,
                        remind = c?.Remind ?? true,
                        lastRun = c?.LastRun,
                        lastResult = c?.LastResult,
                        lastOk = c?.LastBackup,
                        flat = c == null ? 0 : FlatCount(c.Dest),
                        job = job.Prog == null ? null : new
                        {
                            kind = job.Prog.Kind,
                            phase = job.Prog.Phase,
                            total = job.Prog.Total,
                            done = job.Prog.Done,
                            copied = job.Prog.Copied,
                            skipped = job.Prog.Skipped,
                            moved = job.Prog.Moved,
                            failed = job.Prog.Failed,
                            bytes = job.Prog.Bytes,
                            current = job.Prog.Current,
                            currentSize = job.Prog.CurrentSize,
                            currentBytes = job.Prog.Current == null ? 0 : job.Prog.CurrentBytes(),
                            totalBytes = job.Prog.TotalBytes,
                            doneBytes = job.Prog.DoneBytes,
                            message = job.Prog.Message,
                            errors = job.Prog.ErrorsSnapshot(10),
                            auto = job.Prog.Auto,
                            retry = job.Prog.Retry,
                            waiting = job.Prog.Waiting,
                            started = job.Prog.Started,
                            space = job.Prog.Space is { } s ? new { drive = s.Drive, needed = s.Needed, free = s.Free } : null,
                        },
                    };
                }).OrderByDescending(x => x.connected).ThenBy(x => x.name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            };
        }
    }

    // number of photos lying directly in a backup folder (offered for sorting into months); counted at most once a minute
    readonly Dictionary<string, (DateTime At, int Count)> _flat = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests: waits for the background counts started by the device list.</summary>
    internal Task FlatCounting { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Under _lock: the last count, counted again in the background when older than a minute. The device list never
    /// waits for the disk: a backup folder on an unplugged or offline network drive can take tens of seconds to answer.
    /// The page asks for the list every few seconds, so a new count shows up at the next ask.
    /// </summary>
    int FlatCount(string dest)
    {
        if (_flat.TryGetValue(dest, out var f) && DateTime.UtcNow - f.At < TimeSpan.FromMinutes(1)) return f.Count;
        _flat[dest] = (DateTime.UtcNow, f.Count); // one count at a time; the old number meanwhile
        FlatCounting = Task.Run(() =>
        {
            int n = 0;
            try { if (Directory.Exists(dest)) n = Reorganize.Candidates(dest).Count; } catch (Exception logEx) { FileOps.LogQuiet("liczenie plików do uporządkowania", logEx); }
            lock (_lock) _flat[dest] = (DateTime.UtcNow, n);
        });
        return f.Count;
    }

    /// <summary>
    /// Sorts the photos lying directly in the device's backup folder into yyyy\yyyy-MM and switches the device to that
    /// layout (new backups then land there too). Runs like a backup job: one job per device at a time, so a backup can't
    /// write into the folder while it is being sorted. Returns an error message, or null.
    /// </summary>
    public string? StartReorganize(string id)
    {
        BackupConfig cfg;
        BackupProgress prog;
        CancellationTokenSource cts;
        // it moves files the library shows: never at the same time as Kosz, duplicates or moving a selection
        var gate = FileJobs.TryEnter();
        if (gate == null) return FileJobs.BusyText;
        lock (_lock)
        {
            var c = _configs.FirstOrDefault(x => x.Id == id);
            if (c == null) { gate.Dispose(); return T("Nieznane urządzenie."); }
            if (IsActive(id)) { gate.Dispose(); return T("Poczekaj na koniec (albo przerwij) trwającego kopiowania."); }
            if (!Directory.Exists(c.Dest)) { gate.Dispose(); return T("Folder kopii jeszcze nie istnieje."); }
            c.Layout = BackupLayout.Month;
            SaveConfigs();
            cfg = c.Snapshot();
            prog = new BackupProgress { Kind = "sort" };
            cts = new CancellationTokenSource();
            _jobs[id] = (prog, cts);
            _flat.Remove(c.Dest);
        }
        var t = new Thread(() => { using (gate) RunReorganize(id, cfg, prog, cts.Token); }) { IsBackground = true, Name = "Porządkowanie " + cfg.Name };
        t.Start();
        Track(t);
        return null;
    }

    /// <summary>Journal of the moves of one sorting run (old path TAB new path), kept in the data folder.</summary>
    public string JournalDir => Path.Combine(DataDir, "porzadkowanie");

    void RunReorganize(string id, BackupConfig cfg, BackupProgress prog, CancellationToken ct)
    {
        var indexFile = IndexFile(id);
        var journal = Path.Combine(JournalDir, $"{Backup.Safe(cfg.Name)} {DateTime.Now:yyyy-MM-dd HHmmss}.txt");
        try
        {
            var index = LoadIndex(indexFile);
            Reorganize.Run(cfg.Dest, index, () => SaveIndex(indexFile, index), moves => _library?.FilesMoved(moves), prog, journal, ct);
        }
        catch (OperationCanceledException) { prog.Phase = BackupPhase.Cancelled; }
        catch (Exception ex)
        {
            prog.Message = ex.Message;
            prog.Phase = BackupPhase.Error;
        }
        FileOps.Log($"porządkowanie {cfg.Dest}: {prog.Phase}, przeniesiono {prog.Copied}, pominięto {prog.Skipped}, błędy {prog.Failed}{(prog.Message != null ? ": " + prog.Message : "")}; dziennik {journal}");
        lock (_lock) _flat.Remove(cfg.Dest);
        if (_library != null && prog.Copied > 0 && _library.IsInLibrary(cfg.Dest)) _library.StartScan();
    }

    public sealed record ConfigRequest(string? Id, bool? Auto, string? Mode, string? Dest, string? Scope, string? Layout, bool? AddToLibrary, bool? Remind = null);

    string IndexFile(string deviceId) =>
        Path.Combine(_indexDir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(deviceId))) + ".json");

    // under _lock
    bool IsActive(string id) => _jobs.TryGetValue(id, out var j) && j.Prog.IsActive;

    /// <summary>Removes the backup index of a device. Returns an error message when it is there and can't be deleted.</summary>
    string? DeleteIndex(string id)
    {
        try
        {
            var file = IndexFile(id);
            if (File.Exists(file)) File.Delete(file);
            return null;
        }
        catch (Exception ex)
        {
            FileOps.Log($"indeks kopii {id} nie dał się usunąć: {ex.Message}");
            return T("Nie udało się usunąć listy skopiowanych plików ({0}). Spróbuj ponownie.", ex.Message);
        }
    }

    /// <summary>Creates or updates the settings of a device. Returns an error message, or null.</summary>
    public string? Configure(ConfigRequest r)
    {
        if (string.IsNullOrEmpty(r.Id)) return T("Brak urządzenia.");
        lock (_lock)
        {
            var c = _configs.FirstOrDefault(x => x.Id == r.Id);
            bool created = false;
            if (c == null)
            {
                if (!_connected.TryGetValue(r.Id, out var d)) return T("Urządzenie nie jest podłączone.");
                c = new BackupConfig { Id = d.Id, Name = d.Name, Kind = d.Kind, Dest = DefaultDest(d) };
                created = true;
            }
            if (r.Dest != null)
            {
                var dest = r.Dest.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(dest)) return T("Podaj pełną ścieżkę folderu docelowego, np. D:\\Kopie.");
                if (_connected.TryGetValue(c.Id, out var dev) && dev.IsDrive && Backup.IsInside(dest, dev.Root))
                    return T("Folder docelowy nie może być na tym samym urządzeniu.");
                var full = Path.GetFullPath(dest);
                // the backup index lists files relative to the destination: a new destination starts from scratch,
                // otherwise everything already copied to the old folder would be skipped and never reach the new one
                if (!string.Equals(full, c.Dest, StringComparison.OrdinalIgnoreCase))
                {
                    // a running job would save its index (relative to the old folder) after we reset it
                    if (IsActive(c.Id))
                        return T("Folder docelowy można zmienić po zakończeniu (albo przerwaniu) trwającego kopiowania.");
                    if (DeleteIndex(c.Id) is { } err) return err;
                }
                c.Dest = full;
            }
            if (r.Auto != null) c.Auto = r.Auto.Value;
            // switching to "copy" takes effect in a running job too: it checks this setting before every delete
            if (BackupMode.IsValid(r.Mode)) c.Mode = r.Mode!;
            if (BackupScope.IsValid(r.Scope)) c.Scope = r.Scope!;
            if (BackupLayout.IsValid(r.Layout)) c.Layout = r.Layout!;
            if (r.AddToLibrary != null) c.AddToLibrary = r.AddToLibrary.Value;
            if (r.Remind != null) c.Remind = r.Remind.Value;
            if (created) _configs.Add(c);
            SaveConfigs();
        }
        ReminderChanged?.Invoke(); // a new device or a changed checkbox may add / remove the scheduled task
        return null;
    }

    public string DataDir => Path.GetDirectoryName(_file)!;

    static string HeldText => T("Inny program (np. antywirus) trzyma teraz plik z danymi Fototeki. Spróbuj ponownie za chwilę.");

    public sealed record ReminderRequest(bool? Enabled, int? Days);

    /// <summary>Backup reminder on/off and after how many days (reminder.json; the task follows in the background).</summary>
    public string? ConfigureReminder(ReminderRequest r)
    {
        if (r.Days is < 1 or > 3650) return T("Podaj liczbę dni od 1 do 3650.");
        lock (_lock)
        {
            var s = Reminder.Load(DataDir, out bool held);
            if (held) return HeldText;
            if (r.Enabled != null) { s.Enabled = r.Enabled.Value; s.SnoozeUntil = null; }
            if (r.Days != null) s.Days = r.Days.Value;
            Reminder.Save(DataDir, s);
        }
        ReminderChanged?.Invoke();
        return null;
    }

    /// <summary>
    /// Reminder settings changed: set only by the real program (Program.Main) to update the scheduled task. Tests and
    /// other hosts leave it empty, so they can never add a task to the user's Task Scheduler.
    /// </summary>
    public Action? ReminderChanged { get; set; }

    public string? DestOf(string id)
    {
        lock (_lock) return _configs.FirstOrDefault(c => c.Id == id)?.Dest;
    }

    /// <summary>The device's live setting is still "move" (asked by a running job before every delete).</summary>
    bool StillMove(string id)
    {
        lock (_lock) return _configs.FirstOrDefault(c => c.Id == id)?.IsMove == true;
    }

    /// <summary>Forgets the device's settings and its list of copied files. Returns an error message, or null.</summary>
    public string? Forget(string id)
    {
        lock (_lock)
        {
            if (IsActive(id)) return T("Poczekaj na koniec (albo przerwij) trwającego kopiowania.");
            // a remembered list would make a later backup (maybe to another folder) skip files it never copied there
            if (DeleteIndex(id) is { } err) return err;
            _configs.RemoveAll(c => c.Id == id);
            SaveConfigs();
        }
        return null;
    }

    public void Cancel(string id)
    {
        lock (_lock) if (_jobs.TryGetValue(id, out var j)) j.Cts.Cancel();
    }

    /// <summary>Some device is being copied (or waits for an answer): no update install meanwhile.</summary>
    public bool AnyRunning { get { lock (_lock) return _jobs.Values.Any(j => j.Prog.IsActive); } }

    public bool IsRunning(string id)
    {
        lock (_lock) return IsActive(id);
    }

    /// <summary>Starts a backup of a connected device on a background (STA, for the Windows Shell) thread.</summary>
    public string? StartJob(string id, bool auto = false, bool retry = false)
    {
        DeviceInfo? dev;
        BackupConfig cfg;
        BackupProgress prog;
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (!_connected.TryGetValue(id, out dev)) return T("Urządzenie nie jest podłączone.");
            if (IsActive(id)) return T("Kopiowanie z tego urządzenia już trwa.");
            var c = _configs.FirstOrDefault(x => x.Id == id);
            if (c == null)
            {
                c = new BackupConfig { Id = dev.Id, Name = dev.Name, Kind = dev.Kind, Dest = DefaultDest(dev) };
                _configs.Add(c);
                SaveConfigs();
            }
            cfg = c.Snapshot();
            prog = new BackupProgress { Auto = auto, Retry = retry };
            cts = new CancellationTokenSource();
            _jobs[id] = (prog, cts);
        }

        Track(Sta.Start(() => RunJob(dev, cfg, prog, cts.Token), "Backup " + dev.Name));
        return null;
    }

    /// <summary>A job thread Dispose waits for (briefly), so a job can save what it did.</summary>
    void Track(Thread t)
    {
        lock (_lock)
        {
            _threads.RemoveAll(x => !x.IsAlive);
            _threads.Add(t);
        }
    }

    readonly Dictionary<string, TaskCompletionSource<bool>> _spaceAnswers = new();

    /// <summary>Little space would be left after the copy: the page asks the user (phase "ask"); waits for the answer or a cancel.</summary>
    bool AskSpace(string id, BackupProgress prog, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) { _spaceAnswers[id] = answer; prog.Phase = BackupPhase.Ask; }
        try { return answer.Task.Wait(Timeout.Infinite, ct) && answer.Task.Result; }
        catch (OperationCanceledException) { return false; }
        finally { lock (_lock) _spaceAnswers.Remove(id); }
    }

    /// <summary>The user's answer to <see cref="AskSpace"/>: copy anyway or not.</summary>
    public string? AnswerSpace(string id, bool go)
    {
        lock (_lock)
        {
            if (!_spaceAnswers.TryGetValue(id, out var answer)) return T("Kopiowanie z tego urządzenia nie czeka na odpowiedź.");
            answer.TrySetResult(go);
            return null;
        }
    }

    /// <summary>Waits until the job of a device finishes (tests).</summary>
    public BackupProgress? Wait(string id, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            lock (_lock) if (_jobs.TryGetValue(id, out var j) && !j.Prog.IsActive) return j.Prog;
            Thread.Sleep(20);
        }
        return null;
    }

    void RunJob(DeviceInfo dev, BackupConfig cfg, BackupProgress prog, CancellationToken ct)
    {
        var indexFile = IndexFile(dev.Id);
        var took = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var index = LoadIndex(indexFile);
            var src = _provider.Open(dev, cfg.IsMove);
            try { Backup.Run(src, cfg, index, () => SaveIndex(indexFile, index), prog, ct, () => StillMove(dev.Id), s => AskSpace(dev.Id, prog, ct)); }
            finally { (src as IDisposable)?.Dispose(); }
        }
        catch (OperationCanceledException) { prog.Phase = BackupPhase.Cancelled; }
        catch (DeviceLockedException) when (prog.Auto)
        {
            // plugged in locked: not an error yet — wait for the unlock (Poll tries again) and say so on the card
            bool first;
            lock (_lock) first = _waitUnlock.Add(dev.Id);
            prog.Message = T("Odblokuj telefon i wybierz „Przesyłanie plików” — kopia ruszy sama.");
            prog.Waiting = true;
            prog.Phase = BackupPhase.Cancelled;
            if (first) FileOps.Log($"kopia z {dev.Name} (auto): telefon zablokowany, czekam na odblokowanie");
            return; // nothing is recorded as the device's last run
        }
        catch (Exception ex)
        {
            prog.Message = ex.Message;
            prog.Phase = BackupPhase.Error;
        }
        lock (_lock) _waitUnlock.Remove(dev.Id);

        string result = prog.Phase switch
        {
            BackupPhase.Error => prog.Copied > 0 ? T("Skopiowano {0}, potem błąd: {1}", prog.Copied, prog.Message) : T("Błąd: {0}", prog.Message),
            BackupPhase.Cancelled => prog.Message ?? T("Przerwano: skopiowano {0}", prog.Copied),
            _ => T("Skopiowano {0}, pominięto {1}", prog.Copied, prog.Skipped) + (prog.Moved > 0 ? ", " + T("usunięto z urządzenia {0}", prog.Moved) : "") + (prog.Failed > 0 ? ", " + T("błędy: {0}", prog.Failed) : ""),
        };
        FileOps.Log($"kopia z {dev.Name}{(prog.Auto ? " (auto)" : "")}: {result}. {TimesOf(prog, took.Elapsed)}");
        lock (_lock)
        {
            var c = _configs.FirstOrDefault(x => x.Id == dev.Id);
            if (c != null)
            {
                var now = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
                // A failed or cancelled run is no backup, and one with files that could not be copied (the phone unplugged
                // on the way) is not a complete one: the reminder goes on counting from the last complete one. Only when
                // there is none, it counts from this one: a photo that can never be read must not turn the reminder off.
                bool whole = prog.Phase == BackupPhase.Done && (prog.Failed == 0 || c.LastBackup == null);
                c.LastOk = whole ? now : c.LastBackup ?? "";
                c.LastRun = now;
                c.LastResult = result;
                SaveConfigs();
            }
        }

        // Show the backed-up photos in the library. Also when nothing was new (all already in the folder, e.g. the
        // first backup into a folder that already held the copies): the folder holds this device's photos all the same.
        if (_library != null && cfg.AddToLibrary && (prog.Copied > 0 || prog.Skipped > 0) && Directory.Exists(cfg.Dest))
            _library.AddRoot(cfg.Dest);
    }

    /// <summary>Where the time of a backup went (for the log): listing the device, reading its files, the whole job.</summary>
    internal static string TimesOf(BackupProgress p, TimeSpan total)
    {
        var c = CultureInfo.InvariantCulture;
        double mb = p.ReadBytes / 1048576.0, read = p.ReadTime.TotalSeconds;
        return string.Format(c, "Lista {0} plików: {1:0.0} s; odczyt {2:0.0} MB: {3:0.0} s{4}; razem {5:0.0} s",
            p.Total, p.ListTime.TotalSeconds, mb, read, read > 0.5 ? string.Format(c, " ({0:0.0} MB/s)", mb / read) : "", total.TotalSeconds);
    }

    static Dictionary<string, string> LoadIndex(string file)
    {
        try
        {
            return FileOps.ReadTextPatiently(file) is { } text && !string.IsNullOrWhiteSpace(text)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? new() : new();
        }
        catch (Exception ex)
        {
            FileOps.LogQuiet("wczytanie indeksu kopii", ex);
            // held: a run without the list would copy everything again and then replace the list
            if (FileOps.IsHeld(ex)) throw new IOException(HeldText, ex);
            // damaged: kept aside; the copies already in the folder are recognized by their content
            if (FileOps.KeepBadCopy(file) == null) throw new IOException(HeldText, ex);
            return new();
        }
    }

    static void SaveIndex(string file, Dictionary<string, string> index)
    {
        FileOps.WriteAtomic(file, System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(index)));
    }

    /// <returns>true = on the disk</returns>
    bool SaveConfigs()
    {
        if (_fileHeld)
        {
            var saved = BackupConfig.LoadAll(_file, keepBadCopy: true, out _fileHeld);
            if (_fileHeld)
            {
                FileOps.LogQuiet("zapis ustawień urządzeń", new IOException("devices.json nadal nieczytelny — zmiana zostaje w pamięci"));
                return false;
            }
            // readable again: devices this run did not know yet are kept, the ones changed in this run win
            foreach (var c in saved)
                if (!_configs.Any(x => x.Id == c.Id)) _configs.Add(c);
        }
        try
        {
            FileOps.WriteAtomic(_file, System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_configs, FileOps.Indented)));
        }
        catch (Exception ex)
        {
            FileOps.LogQuiet("zapis ustawień urządzeń", ex);
            SaveWatch.Failed(_file, ex, () => { lock (_lock) return SaveConfigs(); }); // the user is told, and it is tried again
            return false;
        }
        SaveWatch.Saved(_file);
        return true;
    }

    readonly List<Thread> _threads = [];

    /// <summary>Stops watching and cancels running backups; waits briefly so they can save what they copied.</summary>
    public void Dispose()
    {
        _timer?.Dispose();
        List<Thread> threads;
        lock (_lock)
        {
            foreach (var j in _jobs.Values) j.Cts.Cancel();
            threads = [.. _threads];
        }
        var until = DateTime.UtcNow.AddSeconds(5);
        foreach (var t in threads)
        {
            var left = until - DateTime.UtcNow;
            if (left > TimeSpan.Zero) t.Join(left);
        }
    }
}
