using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Fototeka;

/// <summary>Metadata read from one file; cached on disk keyed by path + size + mtime.</summary>
public sealed record Meta(long Size, long MTime, string? Taken, double? Lat, double? Lon, string? Cam, int Or, int W, int H, double? Dur = null, bool Mp = false, int? Rot = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Read = null)
{
    /// <summary>Must the next scan read the file again? Read: false = the file could not be read (held by another program, not
    /// downloaded from OneDrive…), true = it was, but has no size to show (damaged); null with no size = an older version that
    /// did not tell the two apart.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Unread => Read == false || Read == null && W == 0;

    /// <summary>Size as shown. Photos: W/H are stored upright already (EXIF orientation applied when read). Videos: W/H
    /// are the stored frame, turned here by the track rotation (Rot, degrees; null = read by a version that did not keep it).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public (int W, int H) Shown => Rot is 90 or 270 ? (H, W) : (W, H);
}

/// <param name="Created">When the file was made on this disk (UTC ticks; 0 = not asked, see Library.CreatedMs). Copying a
/// file in Windows gives the copy a new one but the same modification time, so only this tells the original from its copy.</param>
public sealed record Photo(int Id, string Path, string Name, string Dir, bool Video, Meta M, long Created = 0)
{
    /// <summary>Date used for sorting: EXIF / video creation date, otherwise the file's modification time.</summary>
    public string Time => M.Taken ?? new DateTime(M.MTime, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
}

public sealed partial class Library
{
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif",
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".wmv", ".webm", ".mts", ".m2ts", ".mpg", ".mpeg",
        // Android phones: camera apps record MP4 (H.264/H.265); older phones and MMS use 3GP/3G2;
        // screen recorders and some apps produce WebM/MKV/TS.
        ".3gp", ".3gpp", ".3g2", ".3gpp2", ".ts",
    };

    /// <summary>Photo or video by its extension (the library scan, the folder browser and device backups all use this).
    /// ".ts" may also be TypeScript source: where the file can be read cheaply, check it with <see cref="IsMpegTs"/>.</summary>
    public static bool IsMedia(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return ImageExtensions.Contains(ext) || VideoExtensions.Contains(ext);
    }

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _dataDir;
    readonly string _cacheFile;
    readonly string _settingsFile;
    readonly object _lock = new();
    readonly string _favFile;
    readonly string _hashFile;
    Dictionary<string, Meta> _cache = new(StringComparer.OrdinalIgnoreCase);
    // Index = item id. Removed items (deleted / moved away) become null so the other ids stay valid in the UI.
    Photo?[] _photos = [];
    int _total, _done, _skipped;
    bool _rescan;
    // favourites and the folder list: never replaced by an empty list when the file can't be read (JsonStore.cs)
    readonly JsonStore<HashSet<string>> _favs;
    readonly JsonStore<List<string>> _settings;
    readonly JsonStore<HashSet<string>> _kept;
    // files deleted / moved away by the app while a scan runs (guarded by _lock)
    readonly HashSet<string> _goneDuringScan = new(StringComparer.OrdinalIgnoreCase);
    // files re-read after an edit (rotation) while a scan runs (guarded by _lock): the scan may have read them before
    // the edit, and its older metadata must not replace the new one when it finishes
    readonly Dictionary<string, Meta> _refreshedDuringScan = new(StringComparer.OrdinalIgnoreCase);

    // content hashes for "identical content" duplicates: path -> (size, mtime, sha256)
    readonly ConcurrentDictionary<string, (long Size, long MTime, string Hash)> _hashes = new(StringComparer.OrdinalIgnoreCase);
    readonly LibraryJob _hashJob;
    public bool Hashing => _hashJob.Running;

    public List<string> Roots { get; private set; } = [];
    public bool Scanning { get; private set; }
    public string? Error { get; private set; }
    public long Gen { get; private set; }
    /// <summary>Changes only when a scan finishes (Gen also changes on in-place edits): the page reloads the list on it.</summary>
    public long ScanGen { get; private set; }
    long _itemsGen;
    /// <summary>Changes when a scan finishes or an item is edited in place (rotated, so its CacheKey changed).</summary>
    public long ItemsGen => Interlocked.Read(ref _itemsGen);
    /// <summary>The last scan saw every selected folder (none missing, no error): caches may forget files it did not find.</summary>
    public bool LastScanComplete { get; private set; }
    /// <summary>Chosen folders that are Fototeka albums (Albums.cs): the last scan left them out, the page says why.</summary>
    public IReadOnlyList<string> AlbumRoots { get; private set; } = [];

    public Library(string dataDir)
    {
        _dataDir = dataDir;
        _cacheFile = System.IO.Path.Combine(dataDir, "meta-cache-v3.json"); // v2: + motion photo flag, v3: dates before 1971 (all files are read once more)
        _settingsFile = System.IO.Path.Combine(dataDir, "settings.json");
        _favFile = System.IO.Path.Combine(dataDir, "favorites.json");
        _hashFile = System.IO.Path.Combine(dataDir, "hash-cache.json");
        System.IO.Directory.CreateDirectory(ThumbDir);
        foreach (var old in new[] { "meta-cache.json", "meta-cache-v2.json" })
            try { File.Delete(System.IO.Path.Combine(dataDir, old)); } catch { }
        _favs = JsonStore.PathSet(_favFile);
        _shots = OpenShots();
        _others = JsonStore.PathSet(OthersFile);
        _aside = JsonStore.PathSet(System.IO.Path.Combine(_dataDir, "set-aside.json"));
        _kept = JsonStore.PathSet(System.IO.Path.Combine(_dataDir, "kept-folders.json"));
        PhotoAlbums = new PhotoAlbums(this, _dataDir);
        _settings = new JsonStore<List<string>>(_settingsFile, () => [],
            json =>
            {
                var s = JsonSerializer.Deserialize<Settings>(json, Json);
                if (s?.Roots is { Count: > 0 }) return s.Roots;
                return string.IsNullOrEmpty(s?.Root) ? [] : [s.Root]; // settings from v1 (single folder)
            },
            roots => JsonSerializer.SerializeToUtf8Bytes(new Settings(null, roots), Json));
        Roots = _settings.Read(r => r.ToList());
        WatchHeld();
        _hashJob = new LibraryJob(this, "duplikaty (zawartość)", HashAll, () => ItemsGen); // a turned photo has other bytes
        _similar = new Lazy<SimilarIndex>(() => new SimilarIndex(this, _dataDir));
    }

    // ---------------------------------------------------------------- lists that could not be read at start

    internal static TimeSpan RetryHeldEvery = TimeSpan.FromSeconds(2);

    /// <summary>The user's own data files that can't be read now: the page says so (changes may not be saved) and does
    /// not take the empty folder list for a first start.</summary>
    public IReadOnlyList<string> Unread { get; private set; } = [];

    /// <summary>One of <see cref="Unread"/> is damaged (and there was no good copy to restore): waiting will not help.</summary>
    public bool UnreadDamaged { get; private set; }

    /// <summary>
    /// A file held by another program at start (antivirus, backup) is tried again in the background until it can be
    /// read: the folders and favourites then appear by themselves, not only after a restart.
    /// </summary>
    void WatchHeld()
    {
        (string Name, Func<bool> Unreadable, Func<bool> Held, Func<bool> Reload)[] all =
        [
            Of(_settings), Of(_kept), Of(_favs), Of(_others), Of(_shots), Of(PhotoAlbums.Store), Of(PhotoAlbums.Views),
        ];
        var waiting = all.Where(s => s.Unreadable()).ToList();
        Unread = waiting.Select(s => s.Name).ToList();
        UnreadDamaged = waiting.Any(s => !s.Held());
        if (!waiting.Any(s => s.Held())) return; // damaged only: nothing will change by itself
        Task.Run(async () =>
        {
            while (waiting.Any(s => s.Held() || !s.Unreadable()) && System.IO.Directory.Exists(_dataDir))
            {
                await Task.Delay(RetryHeldEvery);
                try
                {
                    var back = waiting.Where(s => s.Reload()).ToList();
                    if (back.Count == 0) continue;
                    waiting.RemoveAll(back.Contains);
                    FileOps.Log($"udało się odczytać: {string.Join(", ", back.Select(s => s.Name))}");
                    if (back.Any(s => s.Name == System.IO.Path.GetFileName(_settingsFile)))
                    {
                        lock (_rootsLock) Roots = _settings.Read(r => r.ToList());
                        StartScan();
                    }
                    lock (_lock) Gen++; // favourites and hidden items changed: the page reads the list again
                }
                catch (Exception ex) { FileOps.LogQuiet("ponowny odczyt list", ex); }
                // last: the page stops asking when this list is empty, and by then it must see the new state
                Unread = waiting.Select(s => s.Name).ToList();
                UnreadDamaged = waiting.Any(s => !s.Held());
            }
        });

        static (string, Func<bool>, Func<bool>, Func<bool>) Of<T>(JsonStore<T> s) where T : class =>
            (System.IO.Path.GetFileName(s.FilePath), () => s.Unreadable, () => s.Held, s.TryReload);
    }

    /// <summary>The albums (PhotoAlbums.cs).</summary>
    public PhotoAlbums PhotoAlbums { get; }

    public string DataDir => _dataDir;
    public string ThumbDir => System.IO.Path.Combine(_dataDir, "thumbs");
    public string MotionDir => System.IO.Path.Combine(_dataDir, "motion");
    public string TileDir => System.IO.Path.Combine(_dataDir, "tiles");

    readonly Lazy<SimilarIndex> _similar; // thread-safe: two requests at once must not make two indexes
    /// <summary>Similar photos / bursts (Similar.cs), computed on demand.</summary>
    public SimilarIndex Similar => _similar.Value;

    /// <summary>AI search by picture content (AiIndex.cs); set up by the server, which supplies the thumbnails.</summary>
    public AiIndex? Ai { get; set; }

    /// <summary>Cache key for derived files (thumbnail, motion clip): changes whenever the file changes.</summary>
    public static string CacheKey(Photo p) => CacheKey(p.Path, p.M.Size, p.M.MTime);

    public static string CacheKey(string path, long size, long mtime) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{path}|{size}|{mtime}{CacheSalt(path)}")));

    // HEIC thumbnails made by older versions (blank images from WIC without the HEVC codec) must not be reused.
    static string CacheSalt(string path) => MagickDecoder.IsHeif(path) ? "|heif2" : "";

    sealed record Settings(string? Root, List<string>? Roots);

    public object State() => new
    {
        roots = Roots,
        missing = MissingRoots(),
        kept = KeptRoots(),
        unread = Unread,
        unreadDamaged = UnreadDamaged,
        unsaved = SaveWatch.Now,
        scanning = Scanning,
        total = _total,
        done = _done,
        error = Error,
        gen = Gen.ToString(CultureInfo.InvariantCulture),
        scan = ScanGen,
        count = _photos.Count(p => p != null),
    };

    public string GenText => Gen.ToString(CultureInfo.InvariantCulture);

    public Photo? Get(int id)
    {
        var p = _photos;
        return id >= 0 && id < p.Length ? p[id] : null;
    }

    public IEnumerable<Photo> All => _photos.Where(p => p != null).Cast<Photo>();

    /// <summary>Photo.Created in ms since 1970; null when the disk does not keep it (Windows then says 1601 or 1980).</summary>
    static long? CreatedMs(Photo p) =>
        new DateTime(p.Created, DateTimeKind.Utc) is { Year: > 1980 } c ? new DateTimeOffset(c).ToUnixTimeMilliseconds() : null;

    /// <summary>Only a hint for Duplikaty: a disk that gives a wrong date must not keep the file out of the library.</summary>
    static long CreatedTicks(FileInfo fi)
    {
        try { return fi.CreationTimeUtc.Ticks; }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    public object ClientItem(Photo p) => new
    {
        id = p.Id,
        n = p.Name,
        d = p.Dir,
        s = p.M.Size,
        mt = p.M.MTime.ToString(CultureInfo.InvariantCulture),
        ct = CreatedMs(p),
        t = p.Time,
        e = p.M.Taken != null,
        v = p.Video,
        du = p.M.Dur,
        la = p.M.Lat,
        lo = p.M.Lon,
        c = p.M.Cam,
        w = p.M.Shown.W,  // as displayed (rotation applied): the grid lays tiles out by these proportions
        h = p.M.Shown.H,
        f = IsFavorite(p),
        mp = p.M.Mp,
        ss = IsScreenshot(p),      // screenshot / internet picture (Screenshots.cs)
        sm = HasManualShot(p),     // ... chosen by the user, not by the automatic rule
        o = IsOther(p),            // in the user's own "Inne" category (Others.cs)
    };

    public object ClientList() => new
    {
        gen = GenText,
        scan = ScanGen,
        roots = Roots,
        albums = AlbumRoots,
        photos = All.Select(ClientItem).ToList(), // built now, under the current state (not lazily while the response is written)
    };

    // ---------- in-place changes (no rescan, ids stay valid) ----------

    /// <summary>Drops items that were deleted or moved out of the library.</summary>
    public void Remove(IEnumerable<int> ids)
    {
        var paths = new List<string>();
        lock (_lock)
        {
            var arr = _photos;
            foreach (var id in ids)
                if (id >= 0 && id < arr.Length && arr[id] is { } p)
                {
                    // a running scan may have listed the file before it was deleted: it must not come back with the result
                    if (Scanning) _goneDuringScan.Add(p.Path);
                    arr[id] = null;
                    paths.Add(p.Path);
                }
            Gen = DateTime.UtcNow.Ticks;
        }
        PhotoAlbums.Gone(paths);
    }

    /// <summary>Re-reads one file after it was edited (e.g. rotated).</summary>
    public Photo? Refresh(int id)
    {
        Photo changed;
        lock (_lock)
        {
            var p = Get(id);
            if (p == null) return null;
            var fi = new FileInfo(p.Path);
            if (!fi.Exists) return null;
            var m = p.Video ? ReadVideoMeta(p.Path, fi.Length, fi.LastWriteTimeUtc.Ticks) : ReadMeta(p.Path, fi.Length, fi.LastWriteTimeUtc.Ticks);
            var np = p with { M = m };
            _photos[id] = np;
            _cache = new Dictionary<string, Meta>(_cache, StringComparer.OrdinalIgnoreCase) { [p.Path] = m }; // copy: a running scan reads the old one
            if (Scanning) _refreshedDuringScan[p.Path] = m;
            Gen = DateTime.UtcNow.Ticks;
            Interlocked.Increment(ref _itemsGen);
            changed = np;
        }
        PhotoAlbums.Edited(changed);
        try { ItemsChanged?.Invoke(); } catch (Exception ex) { FileOps.Log($"po zmianie pliku: {ex}"); }
        return changed;
    }

    /// <summary>Raised after an item was edited in place (e.g. rotated), e.g. to index its new version for the AI search.</summary>
    public event Action? ItemsChanged;

    public bool IsFavorite(Photo p) => _favs.Read(p.Path, static (s, path) => s.Contains(path));

    public void SetFavorite(IEnumerable<Photo> items, bool on) => _favs.Update(s =>
    {
        foreach (var p in items) { if (on) s.Add(p.Path); else s.Remove(p.Path); }
        return true;
    });

    /// <summary>A copy is cleaned up and <paramref name="kept"/>, the same picture, stays: what the user marked on the copy
    /// (favourite, "Inne", screenshot or not) goes on for the one that is left. True when something was added.</summary>
    public bool CarryMarks(Photo copy, Photo kept)
    {
        bool any = false;
        _favs.Update(s => Carry(s, copy.Path, kept.Path, ref any));
        _others.Update(s => Carry(s, copy.Path, kept.Path, ref any));
        _shots.Update(d =>
        {
            if (!d.TryGetValue(copy.Path, out var v) || !d.TryAdd(kept.Path, v)) return false;
            return any = true;
        });
        PhotoAlbums.Replaced(copy, kept);
        return any;
    }

    static bool Carry(HashSet<string> set, string from, string to, ref bool any)
    {
        if (!set.Contains(from) || !set.Add(to)) return false;
        return any = true;
    }

    /// <summary>The two files hold the same bytes: by their checksums when both are known, else read now.</summary>
    public bool SamePicture(Photo a, Photo b) =>
        HashOf(a) is { } ha && HashOf(b) is { } hb ? ha == hb : FileOps.SameContent(a.Path, b.Path);

    /// <summary>Keeps the favorite / screenshot marks when the file is moved by the app.</summary>
    public void MovedFile(string from, string to)
    {
        _favs.Update(s => Moved(s, from, to));
        MovedShot(from, to);
        MovedOther(from, to);
        PhotoAlbums.Moved(from, to);
    }

    /// <summary>
    /// Many files were renamed / moved by the app (sorting a backup folder): marks follow them, and the metadata,
    /// thumbnails, motion clips, content hashes and AI vectors are carried over (same bytes, same size and date), so the
    /// next scan does not read or make them all again. Only files whose size and date still match are carried over.
    /// </summary>
    public void FilesMoved(IReadOnlyList<(string From, string To)> moves)
    {
        if (moves.Count == 0) return;
        _favs.Update(s => { bool ch = false; foreach (var (f, t) in moves) ch |= Moved(s, f, t); return ch; });
        _others.Update(s => { bool ch = false; foreach (var (f, t) in moves) ch |= Moved(s, f, t); return ch; });
        _shots.Update(d =>
        {
            bool ch = false;
            foreach (var (f, t) in moves) if (d.Remove(f, out var v)) { d[t] = v; ch = true; }
            return ch;
        });
        PhotoAlbums.Moved(moves);

        var keys = new Dictionary<string, string>(StringComparer.Ordinal); // old CacheKey → new
        lock (_lock)
        {
            // the items follow at once (thumbnails, Kosz, "Pokaż w folderze" use the path): the rescan comes only at the end
            var to = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (f, t) in moves) to[f] = t;
            var arr = _photos;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] is { } ph && to.TryGetValue(ph.Path, out var np))
                    arr[i] = ph with { Path = np, Name = System.IO.Path.GetFileName(np), Dir = System.IO.Path.GetDirectoryName(np) ?? ph.Dir };
            Gen = DateTime.UtcNow.Ticks; // the page loads the list again

            var c = new Dictionary<string, Meta>(_cache, StringComparer.OrdinalIgnoreCase); // copy: a running scan reads the old one
            foreach (var (f, t) in moves)
            {
                if (!c.TryGetValue(f, out var m)) continue;
                var fi = new FileInfo(t);
                if (!fi.Exists || fi.Length != m.Size || fi.LastWriteTimeUtc.Ticks != m.MTime) continue;
                c.Remove(f);
                c[t] = m;
                keys[CacheKey(f, m.Size, m.MTime)] = CacheKey(t, m.Size, m.MTime);
            }
            _cache = c;
        }
        foreach (var (f, t) in moves)
            if (_hashes.TryRemove(f, out var h)) _hashes[t] = h;
        foreach (var (o, n) in keys)
        {
            MoveDerived(ThumbDir, System.IO.Path.Combine(ThumbDir, o[..2]), o, System.IO.Path.Combine(ThumbDir, n[..2]), n);
            MoveDerived(MotionDir, MotionDir, o, MotionDir, n);
        }
        Ai?.Renamed(keys);
        SaveCache();
    }

    // thumbs\ab\<key><suffix>.jpg, motion\<key>.mp4: same file under the new key (a derived file, never a photo)
    static void MoveDerived(string root, string fromDir, string oldKey, string toDir, string newKey)
    {
        try
        {
            if (!System.IO.Directory.Exists(fromDir)) return;
            foreach (var f in System.IO.Directory.EnumerateFiles(fromDir, oldKey + "*").ToList())
            {
                System.IO.Directory.CreateDirectory(toDir);
                var to = System.IO.Path.Combine(toDir, newKey + System.IO.Path.GetFileName(f)[oldKey.Length..]);
                if (!File.Exists(to)) File.Move(f, to);
            }
        }
        catch (Exception ex) { FileOps.Log($"przeniesienie pamięci podręcznej {root} {oldKey}: {ex.Message}"); }
    }

    static bool Moved(HashSet<string> set, string from, string to)
    {
        if (!set.Remove(from)) return false;
        set.Add(to);
        return true;
    }

    /// <summary>Do photos in this folder show in the library? It is inside a chosen folder, and the scan does not leave it out
    /// (duplicates set aside, a folder with copies made by an older version, or anything inside them).</summary>
    public bool Shows(string dir)
    {
        dir = System.IO.Path.GetFullPath(dir);
        var roots = Roots;
        bool In(string d, string top) => d.Equals(top, StringComparison.OrdinalIgnoreCase) || IsUnder(d, top);
        var root = roots.Where(r => In(dir, r)).MinBy(r => r.Length); // the outermost one is scanned
        if (root == null || DupFolders(roots).Any(d => In(dir, d))) return false;
        for (var d = dir; d != null && In(d, root); d = System.IO.Path.GetDirectoryName(d)) if (Albums.IsAlbum(d)) return false;
        return true;
    }

    public bool IsInLibrary(string path) => Roots.Any(r => IsUnder(path, r) || path.Equals(r, StringComparison.OrdinalIgnoreCase));

    // ---------- duplicates by identical content ----------

    public object HashState()
    {
        _hashJob.Resume(); // a scan finished or a photo was turned since it was asked for: hash what is new
        bool ready = _hashJob.Ready;
        var groups = ready ? ContentGroups().Select(g => g.Select(p => p.Id).ToList()).ToList() : null;
        return new { running = _hashJob.Running, done = _hashJob.Done, total = _hashJob.Total, ready, groups, gen = GenText };
    }

    /// <summary>Hashes only files that share their size with another file (others can't be identical).</summary>
    public void StartHashing() => _hashJob.Start();

    bool HashAll(long gen)
    {
        if (_hashes.IsEmpty) LoadHashes();
        var all = All.ToList();
        // empty files all have the same content, none: they are not copies of each other
        var cands = all.Where(p => p.M.Size > 0).GroupBy(p => p.M.Size).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        _hashJob.Total = cands.Count;
        // runs in the background after every load (the count on the Duplikaty tab): 2 readers at below-normal priority, so
        // a spinning disk or a network folder is not kept busy with jumps between files while the user browses
        Parallel.ForEach(cands, new ParallelOptions { MaxDegreeOfParallelism = 2 }, p => Work.LowPriority(() =>
        {
            try
            {
                if (!(_hashes.TryGetValue(p.Path, out var h) && h.Size == p.M.Size && h.MTime == p.M.MTime))
                {
                    using var fs = new FileStream(p.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
                    _hashes[p.Path] = (p.M.Size, p.M.MTime, hash);
                }
            }
            catch (Exception logEx) { FileOps.LogQuiet("skrót pliku (duplikaty)", logEx); }
            Interlocked.Increment(ref _hashJob.Done);
        }));
        // forget files that are gone (but not while a folder is missing, e.g. an unplugged drive)
        if (LastScanComplete) Prune(_hashes, all);
        SaveHashes();
        return true;
    }

    /// <summary>Removes cache entries of files that are not in the library any more.</summary>
    internal static void Prune<TV>(IDictionary<string, TV> cache, IEnumerable<Photo> items)
    {
        var keep = items.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var k in cache.Keys.Where(k => !keep.Contains(k)).ToList()) cache.Remove(k);
    }

    string? HashOf(Photo p) =>
        p.M.Size > 0 && _hashes.TryGetValue(p.Path, out var h) && h.Size == p.M.Size && h.MTime == p.M.MTime ? h.Hash : null;

    public IEnumerable<List<Photo>> ContentGroups() =>
        All.Select(p => (p, h: HashOf(p))).Where(x => x.h != null).GroupBy(x => x.h)
            .Select(g => g.Select(x => x.p).ToList()).Where(g => g.Count > 1);

    /// <summary>
    /// The duplicate group of each photo under one rule ("content", "similar"; otherwise only candidates by name + size, whose bytes are
    /// compared before anything is done, see Cleanup.Dups), worked out once
    /// for a whole request instead of a pass over the library per file.
    /// </summary>
    public Func<Photo, IReadOnlyList<Photo>> GroupLookup(string? mode)
    {
        if (mode == "similar")
            return p => (Similar.GroupOf(p.Id) ?? []).Select(Get).Where(o => o != null).Cast<Photo>().ToList();
        var all = All.ToList();
        if (mode == "content")
        {
            var byHash = all.Select(p => (p, h: HashOf(p))).Where(x => x.h != null)
                .GroupBy(x => x.h!).ToDictionary(g => g.Key, g => g.Select(x => x.p).ToList());
            return p => HashOf(p) is { } h && byHash.TryGetValue(h, out var g) ? g : [p];
        }
        var byName = all.Where(o => o.M.Size > 0).GroupBy(o => (o.Name.ToUpperInvariant(), o.M.Size)).ToDictionary(g => g.Key, g => g.ToList());
        return p => byName.TryGetValue((p.Name.ToUpperInvariant(), p.M.Size), out var g) ? g : [p];
    }

    void LoadHashes()
    {
        try
        {
            if (!File.Exists(_hashFile)) return;
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_hashFile));
            if (d == null) return;
            foreach (var (k, v) in d)
            {
                var parts = v.Split('|');
                if (parts.Length == 3 && long.TryParse(parts[0], out var s) && long.TryParse(parts[1], out var m))
                    _hashes[k] = (s, m, parts[2]);
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("wczytanie hash-cache.json", logEx); }
    }

    void SaveHashes()
    {
        try
        {
            var d = _hashes.ToDictionary(kv => kv.Key, kv => $"{kv.Value.Size}|{kv.Value.MTime}|{kv.Value.Hash}");
            FileOps.WriteAtomic(_hashFile, JsonSerializer.SerializeToUtf8Bytes(d));
        }
        catch (Exception logEx) { FileOps.LogQuiet("zapis hash-cache.json", logEx); }
    }

    /// <summary>Replaces the folder list and rescans. Nested / duplicate folders are dropped.</summary>
    /// <param name="known">The list the caller started from (the page sends what it showed). When the real list differs —
    /// a backup added its folder meanwhile, or settings.json could only be read after a while — only what the user added
    /// or removed is applied, so no folder is dropped that was never on the screen.</param>
    public void SetRoots(IEnumerable<string> roots, IEnumerable<string>? known = null)
    {
        RememberAside(Roots); // the folders that may go off the list now
        lock (_rootsLock) SetRootsLocked(roots, known);
        StartScan();
    }

    /// <summary>Adds one folder (no-op if it is already inside the library). Safe to call from a background job
    /// while the user edits the list: the read-modify-write happens under one lock.</summary>
    public void AddRoot(string root)
    {
        lock (_rootsLock)
        {
            // decided on the saved list itself (it may have become readable again meanwhile, see JsonStore)
            _settings.Update(list =>
            {
                if (list.Any(r => IsUnder(root, r) || root.Equals(r, StringComparison.OrdinalIgnoreCase))) return false;
                var clean = CleanRoots([.. list, root]);
                list.Clear();
                list.AddRange(clean);
                return true;
            });
            Roots = _settings.Read(r => r.ToList());
        }
        StartScan();
    }

    readonly object _rootsLock = new();

    void SetRootsLocked(IEnumerable<string> roots, IEnumerable<string>? known)
    {
        var clean = CleanRoots(roots);
        var before = known == null ? null : CleanRoots(known);
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        bool Set(List<string> list, List<string> value) { list.Clear(); list.AddRange(value); return true; }
        // what the user added and removed, on top of the list as it really is
        bool Merge(List<string> list) => Set(list, CleanRoots(list
            .Where(r => before == null || !before.Contains(r, ignoreCase) || clean.Contains(r, ignoreCase)).Concat(clean)));
        _settings.Update(
            list => before == null || before.ToHashSet(ignoreCase).SetEquals(list) ? Set(list, clean) : Merge(list),
            onUnseen: Merge);
        var now = _settings.Read(r => r.ToList());
        Roots = now;
        _missing = _missing.Where(m => now.Contains(m, ignoreCase)).ToArray(); // new folders are checked by the scan
    }

    static List<string> CleanRoots(IEnumerable<string> roots) =>
        roots.Select(r => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(r.Trim().Trim('"'))))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public void StartScan()
    {
        lock (_lock)
        {
            if (Scanning) { _rescan = true; return; } // folders changed mid-scan: run again when this one ends
            Scanning = true;
            Error = null;
            _total = 0;
            _done = 0; _skipped = 0;
            _goneDuringScan.Clear();
            _refreshedDuringScan.Clear();
        }
        Task.Run(() => Scan(Roots.ToList()));
    }

    public const string DupFolderName = "duplicates";

    /// <summary>The "duplicates" folders of every library folder there has been: when the user later adds the folder above
    /// one of them instead, the copies moved aside do not come back as photos.</summary>
    readonly JsonStore<HashSet<string>> _aside;

    void RememberAside(IReadOnlyList<string> roots) => _aside.Update(s =>
    {
        bool added = false;
        foreach (var d in roots.Select(DupFolderFor)) if (!s.Contains(d) && System.IO.Directory.Exists(d)) added |= s.Add(d);
        return added;
    });

    /// <summary>The folders of set aside duplicates that the scan leaves out: of the chosen folders and those remembered, unless
    /// the user chose such a folder itself (or one inside it) to look at.</summary>
    List<string> DupFolders(IReadOnlyList<string> roots) => [.. roots.Select(DupFolderFor),
        .. _aside.Read(s => s.ToList()).Where(d => !roots.Any(r => r.Equals(d, StringComparison.OrdinalIgnoreCase) || IsUnder(r, d)))];

    public static string DupFolderFor(string root) => System.IO.Path.Combine(root, DupFolderName);

    string[] _missing = [];
    long _missingChecked = long.MinValue / 2; // Environment.TickCount64 of the last check
    int _missingBusy;

    /// <summary>
    /// Selected folders that don't exist now (unplugged drive, offline network share). The page asks for this with
    /// every state poll, and Directory.Exists on an offline \\server\share can take tens of seconds: so the answer comes
    /// from a cache, checked again in the background at most every 10 s (and by every scan). Never blocks.
    /// A folder that was missing and is back (drive plugged in again) starts a rescan, so its photos return by themselves.
    /// </summary>
    public string[] MissingRoots()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _missingChecked) > 10_000 && Interlocked.Exchange(ref _missingBusy, 1) == 0)
            Task.Run(() =>
            {
                try { RescanIfBack(_missing, CheckMissingRoots()); }
                catch (Exception logEx) { FileOps.LogQuiet("sprawdzenie brakujących folderów", logEx); }
                finally { Volatile.Write(ref _missingBusy, 0); }
            });
        return _missing;
    }

    /// <summary>
    /// Selected folders the user said to keep for good (on a drive that is often unplugged): the page does not ask about
    /// them when they are missing. The choice outlives the drive's return, so the next unplugging is quiet too.
    /// </summary>
    public string[] KeptRoots() => _kept.Read(s => Roots.Where(s.Contains).ToArray());

    public void KeepRoots(IEnumerable<string> roots)
    {
        var selected = roots.Where(r => Roots.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        _kept.Update(s => { bool any = false; foreach (var r in selected) any |= s.Add(r); return any; });
    }

    /// <summary>Folders missing at the previous check that are there now (and still selected): rescan.</summary>
    void RescanIfBack(string[] before, string[] now)
    {
        var back = before.Where(r => !now.Contains(r, StringComparer.OrdinalIgnoreCase) && Roots.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        if (back.Count == 0) return;
        FileOps.Log($"folder znowu dostępny, skanuję ponownie: {string.Join(", ", back)}");
        StartScan();
    }

    /// <summary>Checks the folders now (may block while a network folder does not answer) and updates <see cref="MissingRoots"/>.</summary>
    public string[] CheckMissingRoots()
    {
        var roots = Roots;
        var missing = roots.Where(r => !System.IO.Directory.Exists(r)).ToArray();
        if (ReferenceEquals(roots, Roots)) _missing = missing; // the list changed meanwhile: the next check answers for it
        Interlocked.Exchange(ref _missingChecked, Environment.TickCount64);
        return missing;
    }

    /// <summary>The (innermost) selected folder that contains this file.</summary>
    public string? RootOf(string path) =>
        Roots.Where(r => IsUnder(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();

    public static bool IsUnder(string path, string root) =>
        path.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    void Scan(List<string> roots)
    {
        bool complete = false;
        try
        {
            if (_cache.Count == 0) LoadCache();
            // this background thread may wait for an offline network folder; the page's state polls never do
            var missing = CheckMissingRoots();
            complete = !roots.Any(r => missing.Contains(r, StringComparer.OrdinalIgnoreCase));

            // A folder inside another selected folder would only produce the same files twice.
            var effective = roots.Where(r => !roots.Any(o => !o.Equals(r, StringComparison.OrdinalIgnoreCase) && IsUnder(r, o))).ToList();
            // Files moved aside as duplicates must not show up again.
            RememberAside(roots);
            var dupDirs = DupFolders(roots);
            var files = new List<string>();
            var left = new List<string>();
            var albumRoots = roots.Where(Albums.IsAlbum).ToList(); // also one inside another chosen folder
            foreach (var root in effective)
            {
                if (!System.IO.Directory.Exists(root)) { complete = false; continue; } // missing folders are reported to the UI separately
                // album folders (copies made by Fototeka, marked with a hidden file) would show every photo twice: each folder
                // with photos is asked once, and the ones above it up to the library folder
                var albums = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                int top = root.TrimEnd('\\').Length;
                bool InAlbum(string dir)
                {
                    if (albums.TryGetValue(dir, out var known)) return known;
                    return albums[dir] = Albums.IsAlbum(dir) || dir.Length > top && System.IO.Path.GetDirectoryName(dir) is { } up && InAlbum(up);
                }
                files.AddRange(FolderWalk.Files(root)
                    .Where(f => { if (Leftovers.Is(f)) left.Add(f); return IsMedia(f); })
                    .Where(f => !dupDirs.Any(d => IsUnder(f, d)) && !InAlbum(System.IO.Path.GetDirectoryName(f)!)));
            }
            AlbumRoots = albumRoots;
            LeftCopies = left;
            _total = files.Count;

            var result = new Photo?[files.Count];
            var fresh = new ConcurrentDictionary<string, Meta>(StringComparer.OrdinalIgnoreCase);
            var cache = _cache;

            Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
            {
                var f = files[i];
                try
                {
                    var fi = new FileInfo(f);
                    bool video = VideoExtensions.Contains(fi.Extension);
                    // ".ts" is also TypeScript source: accept only real MPEG-TS (sync byte 0x47 every 188 bytes).
                    if (fi.Extension.Equals(".ts", StringComparison.OrdinalIgnoreCase) && !IsMpegTs(f)) { Interlocked.Increment(ref _done); return; }
                    long mtime = fi.LastWriteTimeUtc.Ticks;
                    if (!cache.TryGetValue(f, out var m) || m.Size != fi.Length || m.MTime != mtime || video && m.Rot == null || m.Unread) // Rot: older cache
                        m = video ? ReadVideoMeta(f, fi.Length, mtime) : ReadMeta(f, fi.Length, mtime);
                    fresh[f] = m;
                    result[i] = new Photo(0, f, fi.Name, fi.DirectoryName ?? "", video, m, CreatedTicks(fi));
                }
                catch (Exception ex)
                {
                    // the file is left out of the library: say why (only the first few, a broken drive could flood the log)
                    if (Interlocked.Increment(ref _skipped) <= 20) FileOps.Log($"skan: pominięto {f}: {ex.GetType().Name}: {ex.Message}");
                }
                Interlocked.Increment(ref _done);
            });

            BeforeScanMerge?.Invoke();
            lock (_lock)
            {
                // a file edited (rotated) while the scan ran: the scan may have read it before the edit — the
                // metadata read after the edit wins, also in the cache
                foreach (var (path, m) in _refreshedDuringScan)
                    if (fresh.ContainsKey(path)) fresh[path] = m;
                for (int k = 0; k < result.Length; k++)
                    if (result[k] is { } r && _refreshedDuringScan.TryGetValue(r.Path, out var rm)) result[k] = r with { M = rm };

                // a complete scan (every folder there) saw every file: entries of the others are dropped
                var merged = complete
                    ? new Dictionary<string, Meta>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, Meta>(_cache, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in fresh) merged[kv.Key] = kv.Value;
                _cache = merged;

                // Stable ids: a file keeps its id across rescans (new files get new ids). The page may still hold
                // the previous list while a rescan finishes — an action on an old id must never hit another file.
                var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var prev = _photos;
                for (int k = 0; k < prev.Length; k++) if (prev[k] is { } old) ids[old.Path] = k;
                int next = prev.Length;
                var placed = result.Where(p => p != null && !_goneDuringScan.Contains(p.Path)).Select(p => p! with { Id = ids.TryGetValue(p!.Path, out var id) ? id : next++ }).ToList();
                var photos = new Photo?[next];
                foreach (var p in placed) photos[p.Id] = p;
                _photos = photos;
                LastScanComplete = complete;
                ScanGen++; // results of the background jobs (LibraryJob) made for the old item set are no longer ready
                Interlocked.Increment(ref _itemsGen);
                Gen = DateTime.UtcNow.Ticks;
            }
            PhotoAlbums.AfterScan(); // before the page is told that the scan is over
            FileOps.Log($"skanowanie {ScanGen} zakończone: {files.Count} plików w {roots.Count} folderach");
            SaveCache();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            LastScanComplete = false;
            FileOps.Log($"skanowanie przerwane błędem: {ex}");
        }
        finally
        {
            bool again;
            lock (_lock)
            {
                again = _rescan;
                _rescan = false;
                Scanning = false;
            }
            if (again) StartScan();
            else try { ScanFinished?.Invoke(); } catch (Exception ex) { FileOps.Log($"po skanowaniu: {ex}"); }
        }
    }

    /// <summary>Half-made copies the last scan came across (Leftovers.cs).</summary>
    internal IReadOnlyList<string> LeftCopies { get; private set; } = [];

    /// <summary>Tests: runs on the scan thread after the files were read, before the result replaces the list.</summary>
    internal Action? BeforeScanMerge { get; set; }

    /// <summary>Raised after a scan (on its worker thread), e.g. to index the new photos for the AI search.</summary>
    public event Action? ScanFinished;

    void LoadCache()
    {
        try
        {
            if (!File.Exists(_cacheFile)) return;
            using var s = File.OpenRead(_cacheFile);
            var d = JsonSerializer.Deserialize<Dictionary<string, Meta>>(s, Json);
            if (d != null) _cache = new Dictionary<string, Meta>(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception logEx) { FileOps.LogQuiet("wczytanie pamięci metadanych", logEx); }
    }

    void SaveCache()
    {
        try
        {
            var cache = _cache; // copy-on-write: this snapshot is not changed while being written
            FileOps.WriteAtomic(_cacheFile, s => JsonSerializer.Serialize(s, cache, Json));
            FileOps.Log($"pamięć metadanych zapisana: {cache.Count} plików → {_cacheFile}");
        }
        catch (Exception ex) { FileOps.Log($"pamięć metadanych NIE zapisana: {ex.GetType().Name}: {ex.Message}"); }
    }
}
