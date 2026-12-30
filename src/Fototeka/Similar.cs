using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace Fototeka;

/// <summary>
/// Similar photos and bursts: several almost identical shots taken one after another (series, retakes).
/// Every camera photo gets a 64-bit "difference hash" of a tiny grey version of the picture (cached on disk);
/// photos taken at most 5 minutes apart whose hashes differ in at most 10 bits form a group. Each group gets a
/// suggested best shot: the sharpest one (Sharpness.cs), then the biggest file.
/// Screenshots, "Inne" and videos are left out (screens of the same app look alike without being a series).
/// </summary>
public sealed class SimilarIndex
{
    public const int MaxDistance = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    readonly Library _library;
    readonly string _cacheFile;
    ConcurrentDictionary<string, CacheEntry>? _cache;
    readonly object _lock = new();
    readonly LibraryJob _job;          // its result is ready only for the scan generation it was made from
    List<Group> _groups = [];

    public SimilarIndex(Library library, string dataDir)
    {
        _library = library;
        _cacheFile = Path.Combine(dataDir, "similar-cache.json");
        _job = new LibraryJob(library, "podobne zdjęcia", Compute);
    }

    public bool Running => _job.Running;

    /// <param name="Sharp">Sharpness.Score, measured only for photos in a group; <paramref name="Side"/> = the shorter side
    /// of the picture it was measured on (scores of different sizes can't be compared).</param>
    public sealed record CacheEntry(long Size, long MTime, ulong Hash, double? Sharp = null, int Side = 0);
    public sealed record Group(List<int> Ids, int Best);

    public object State()
    {
        _job.Resume(); // a scan finished since it was asked for: group the new item set
        bool ready = _job.Ready;
        List<Group> groups;
        lock (_lock) groups = _groups;
        return new { running = _job.Running, done = _job.Done, total = _job.Total, ready, groups = ready ? groups.Select(g => new { ids = g.Ids, best = g.Best }) : null };
    }

    /// <summary>The group (ids) the photo belongs to in the last result, or null.</summary>
    public List<int>? GroupOf(int id)
    {
        if (!_job.Ready) return null;
        lock (_lock) return _groups.FirstOrDefault(g => g.Ids.Contains(id))?.Ids;
    }

    public void Start() => _job.Start();

    bool Compute(long gen)
    {
        _cache ??= Load();
        var cache = _cache;
        var all = _library.All.ToList();
        var photos = all.Where(p => !p.Video && !_library.IsScreenshot(p) && !_library.IsOther(p)).ToList();
        _job.Total = photos.Count;
        var hashes = new ConcurrentDictionary<int, ulong>();
        Parallel.ForEach(photos, new ParallelOptions { MaxDegreeOfParallelism = Work.Slots }, p => Work.LowPriority(() =>
        {
            try
            {
                if (cache.TryGetValue(p.Path, out var c) && c.Size == p.M.Size && c.MTime == p.M.MTime) hashes[p.Id] = c.Hash;
                else if (Hash(p.Path) is { } h) { hashes[p.Id] = h; cache[p.Path] = new CacheEntry(p.M.Size, p.M.MTime, h); }
            }
            catch { /* unreadable file: not grouped */ }
            finally { Interlocked.Increment(ref _job.Done); }
        }));
        var groups = GroupPhotos(photos.Where(p => hashes.ContainsKey(p.Id)).Select(p => (p, hashes[p.Id])).ToList());
        Rate(groups, photos.ToDictionary(p => p.Id), cache);
        // forget files that are gone (but not while a folder is missing, e.g. an unplugged drive)
        if (_library.LastScanComplete) Library.Prune(cache, all);
        Save();
        lock (_lock) _groups = groups;
        return true;
    }

    /// <summary>Measures the sharpness of the photos in the groups (once per file) and picks each group's best shot.</summary>
    void Rate(List<Group> groups, Dictionary<int, Photo> byId, ConcurrentDictionary<string, CacheEntry> cache)
    {
        var members = groups.SelectMany(g => g.Ids).Select(id => byId[id])
            .Where(p => cache.TryGetValue(p.Path, out var c) && c.Sharp == null).ToList();
        _job.Total += members.Count;
        Parallel.ForEach(members, new ParallelOptions { MaxDegreeOfParallelism = Work.Slots }, p => Work.LowPriority(() =>
        {
            try
            {
                var (score, side) = MeasureSharpness(p.Path) ?? (0, 0);
                if (cache.TryGetValue(p.Path, out var c)) cache[p.Path] = c with { Sharp = score, Side = side };
            }
            finally { Interlocked.Increment(ref _job.Done); }
        }));
        for (int i = 0; i < groups.Count; i++)
            groups[i] = groups[i] with
            {
                Best = PickBest(groups[i].Ids.Select(id => byId[id]).Select(p =>
                    cache.TryGetValue(p.Path, out var c) && c.Side > 0 ? (p, c.Sharp, c.Side) : (p, null, 0)).ToList()),
            };
    }

    /// <summary>
    /// The sharpest shot. Much smaller copies (sent by a messenger) are out first; of shots about as sharp (within 10%)
    /// the one with the most pixels, then the biggest file, then the earliest. When one can't be measured, or was
    /// measured at another size, only these last rules count.
    /// </summary>
    internal static int PickBest(IReadOnlyList<(Photo P, double? Sharp, int Side)> shots)
    {
        static long Pixels(Photo p) => (long)p.M.W * p.M.H;
        var most = shots.Max(s => Pixels(s.P));
        var left = shots.Where(s => Pixels(s.P) >= most * 0.6).ToList();
        if (left.All(s => s.Sharp != null && s.Side == left[0].Side))
        {
            var top = left.Max(s => s.Sharp!.Value);
            left = left.Where(s => s.Sharp >= top * 0.9).ToList();
        }
        return left.OrderByDescending(s => Pixels(s.P)).ThenByDescending(s => s.P.M.Size).ThenBy(s => s.P.Time, StringComparer.Ordinal).First().P.Id;
    }

    const int SharpSide = 750; // a quarter of a 12 Mpx photo: JPEG decodes to it cheaply, and camera shake still shows

    internal static (double Score, int Side)? MeasureSharpness(string path)
    {
        try
        {
            if (!MagickDecoder.IsHeif(path) && SharpWic(path) is { } wic) return wic;
            // HEIC: the embedded preview when it is big enough; a full decode takes ~2 s per photo
            var small = MagickDecoder.IsHeif(path) ? HeifThumb.Extract(path, 240) : null;
            using var img = small != null ? new MagickImage(small, new MagickReadSettings { Format = MagickFormat.Heic }) : MagickDecoder.Open(path);
            uint side = Math.Min(img.Width, img.Height);
            if (side > SharpSide)
                img.Resize(new MagickGeometry((uint)((ulong)img.Width * SharpSide / side), (uint)((ulong)img.Height * SharpSide / side)) { IgnoreAspectRatio = true });
            img.Grayscale();
            int w = (int)img.Width, h = (int)img.Height;
            var rgb = img.GetPixels().ToByteArray(PixelMapping.RGB);
            if (rgb == null || rgb.Length < w * h * 3) return null;
            var g = new byte[w * h];
            for (int i = 0; i < g.Length; i++) g[i] = rgb[i * 3];
            return (Sharpness.Score(g, w, h), Math.Min(w, h));
        }
        catch { return null; } // unreadable: the other rules decide
    }

    static (double, int)? SharpWic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var probe = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int pw = probe.PixelWidth, ph = probe.PixelHeight;
            Imaging.CheckSize(pw, ph);
            fs.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (pw <= ph) bi.DecodePixelWidth = Math.Min(SharpSide, pw); else bi.DecodePixelHeight = Math.Min(SharpSide, ph);
            bi.StreamSource = fs;
            bi.EndInit();
            var gray = new FormatConvertedBitmap(bi, PixelFormats.Gray8, null, 0);
            int w = gray.PixelWidth, h = gray.PixelHeight;
            var px = new byte[w * h];
            gray.CopyPixels(px, w, 0);
            return (Sharpness.Score(px, w, h), Math.Min(w, h));
        }
        catch { return null; }
    }

    /// <summary>Groups photos taken within <see cref="Window"/> of each other whose hashes are close.</summary>
    public static List<Group> GroupPhotos(List<(Photo P, ulong Hash)> items)
    {
        var sorted = items.Select(x => (x.P, x.Hash, T: Time(x.P))).OrderBy(x => x.T).ToList();
        var parent = Enumerable.Range(0, sorted.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        for (int i = 0; i < sorted.Count; i++)
            for (int j = i + 1; j < sorted.Count && j - i <= 80 && sorted[j].T - sorted[i].T <= Window; j++)
                if (BitOperations.PopCount(sorted[i].Hash ^ sorted[j].Hash) <= MaxDistance)
                    parent[Find(j)] = Find(i);
        return Enumerable.Range(0, sorted.Count).GroupBy(Find).Where(g => g.Count() > 1)
            .Select(g =>
            {
                var ps = g.Select(i => sorted[i].P).ToList();
                return new Group(ps.Select(p => p.Id).ToList(), PickBest(ps.Select(p => (p, (double?)null, 0)).ToList()));
            })
            .OrderByDescending(g => g.Ids.Count).ToList();
    }

    static DateTime Time(Photo p) =>
        DateTime.TryParse(p.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTime.MinValue;

    // ------------------------------------------------------------ difference hash

    /// <summary>64-bit dHash: 9×8 grey picture, one bit per neighbouring pair (left brighter than right).</summary>
    public static ulong? Hash(string path)
    {
        var gray = MagickDecoder.IsHeif(path) ? GrayMagick(path) : (GrayWic(path) ?? GrayMagick(path));
        return gray == null ? null : DHash(gray);
    }

    public static ulong DHash(byte[] g) // 9 × 8 grey values, row by row
    {
        ulong h = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                h = (h << 1) | (g[y * 9 + x] > g[y * 9 + x + 1] ? 1UL : 0UL);
        return h;
    }

    // JPEG/PNG/…: WIC decodes JPEG directly at 1/8 size (cheap), then the picture is averaged down to 9×8
    static byte[]? GrayWic(string path)
    {
        try
        {
            var bi = new BitmapImage();
            using (var fs = File.OpenRead(path))
            {
                var probe = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                Imaging.CheckSize(probe.PixelWidth, probe.PixelHeight);
                fs.Position = 0;
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = 72;
                bi.StreamSource = fs;
                bi.EndInit();
            }
            var gray = new FormatConvertedBitmap(bi, PixelFormats.Gray8, null, 0);
            int w = gray.PixelWidth, h = gray.PixelHeight;
            var px = new byte[w * h];
            gray.CopyPixels(px, w, 0);
            return Shrink(px, w, h);
        }
        catch { return null; }
    }

    // HEIC (embedded preview when there is one, which is small and fast) and formats WIC can't read
    static byte[]? GrayMagick(string path)
    {
        try
        {
            var small = MagickDecoder.IsHeif(path) ? HeifThumb.Extract(path, 0) : null;
            using var img = small != null ? new MagickImage(small, new MagickReadSettings { Format = MagickFormat.Heic }) : MagickDecoder.Open(path);
            img.Resize(new MagickGeometry(9, 8) { IgnoreAspectRatio = true });
            img.Grayscale();
            var px = img.GetPixels().ToByteArray(PixelMapping.RGB) ?? [];
            if (px.Length < 9 * 8 * 3) return null;
            var g = new byte[72];
            for (int i = 0; i < 72; i++) g[i] = px[i * 3];
            return g;
        }
        catch { return null; }
    }

    /// <summary>Area average of a w×h grey picture down to 9×8.</summary>
    static byte[] Shrink(byte[] px, int w, int h)
    {
        var r = new byte[72];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 9; x++)
            {
                int x0 = x * w / 9, x1 = Math.Max(x0 + 1, (x + 1) * w / 9), y0 = y * h / 8, y1 = Math.Max(y0 + 1, (y + 1) * h / 8);
                long sum = 0; int n = 0;
                for (int yy = y0; yy < y1 && yy < h; yy++)
                    for (int xx = x0; xx < x1 && xx < w; xx++) { sum += px[yy * w + xx]; n++; }
                r[y * 9 + x] = (byte)(n == 0 ? 0 : sum / n);
            }
        return r;
    }

    // ------------------------------------------------------------ cache

    ConcurrentDictionary<string, CacheEntry> Load()
    {
        try
        {
            if (File.Exists(_cacheFile))
                return new ConcurrentDictionary<string, CacheEntry>(
                    JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(_cacheFile)) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception logEx) { FileOps.LogQuiet("wczytanie pamięci podobnych zdjęć", logEx); }
        return new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
    }

    void Save()
    {
        try { if (_cache != null) FileOps.WriteAtomic(_cacheFile, JsonSerializer.SerializeToUtf8Bytes(_cache)); } catch (Exception logEx) { FileOps.LogQuiet("zapis pamięci podobnych zdjęć", logEx); }
    }
}
