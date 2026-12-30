using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Fototeka;

/// <summary>
/// Search by what is in the picture ("góry", "plaża", "paragon"), offline: a CLIP model (downloaded once, AiModel.cs)
/// turns every photo and every query into 512 numbers; the closer the two, the better the photo matches the words.
/// Photos are indexed once in the background from their thumbnails (3 cores at most, below-normal priority) and the
/// result is kept in ai-index.bin, so later runs only index new or changed files. Videos use their thumbnail frame.
/// Indexing a big library takes many minutes of CPU, so it does not start on its own after a scan: it runs when the
/// computer is idle (and stops when the user is back), or — to the end — once an AI search was made in this session.
/// </summary>
public sealed class AiIndex : IDisposable
{
    public const int Dim = 512;

    /// <summary>While indexing, progress is saved this often (it survives closing the program).</summary>
    static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(60);
    const int Size = 224;
    static readonly float[] Mean = [0.48145466f, 0.4578275f, 0.40821073f];
    static readonly float[] Std = [0.26862954f, 0.26130258f, 0.27577711f];
    static readonly int Slots = Math.Max(1, Math.Min(3, Work.Slots - 1));

    readonly Library library;
    readonly Func<Photo, CancellationToken, Task<string?>> thumbFile;
    readonly string _file;
    readonly object _lock = new();
    Dictionary<string, float[]>? _vecs;          // Library.CacheKey → unit vector
    readonly ConditionalWeakTable<Photo, string> _keys = new();
    // complete for one ItemsGen: a finished scan and an edited (rotated) photo both make it index what is new
    readonly LibraryJob _job;
    int _failed;
    public bool Running => _job.Running;

    // when indexing may run: after an AI search in this session (to the end), otherwise only while the computer is idle
    static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(
        int.TryParse(Environment.GetEnvironmentVariable("FOTOTEKA_AI_IDLE"), out var s) && s > 0 ? s : 180); // tests: shorter
    static readonly TimeSpan UserBack = TimeSpan.FromSeconds(10);
    volatile bool _searched, _idleRun;
    CancellationTokenSource? _runCts;
    readonly Timer _idleTimer;

    /// <summary>The model files; without them nothing is indexed and a search says the model is missing.</summary>
    public AiModel Model { get; }

    /// <summary>Thrown by a search while the model is not downloaded.</summary>
    public sealed class ModelMissingException() : Exception("AI model not downloaded");

    public AiIndex(Library library, string dataDir, Func<Photo, CancellationToken, Task<string?>> thumbFile, AiModel? model = null)
    {
        this.library = library;
        Model = model ?? new AiModel(AiModel.FolderFor(dataDir));
        this.thumbFile = thumbFile;
        _file = Path.Combine(dataDir, "ai-index.bin");
        _job = new LibraryJob(library, "AI", Index, () => library.ItemsGen);
        library.ItemsChanged += OnItemsChanged;
        _idleTimer = new Timer(_ => CheckIdle(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    public enum IdleStep { None, Start, Stop }

    /// <summary>What the idle check does: start indexing when the computer is idle, stop an idle-started run when the user is back.</summary>
    public static IdleStep Decide(bool searched, bool running, bool idleRun, TimeSpan idle) =>
        searched ? IdleStep.None
        : running ? (idleRun && idle < UserBack ? IdleStep.Stop : IdleStep.None)
        : idle >= IdleAfter ? IdleStep.Start : IdleStep.None;

    void CheckIdle()
    {
        try
        {
            switch (Decide(_searched, Running, _idleRun, IdleTime()))
            {
                case IdleStep.Start: _idleRun = true; Start(); break; // no-op when everything is indexed
                case IdleStep.Stop: _runCts?.Cancel(); break;
            }
        }
        catch (Exception ex) { FileOps.Log($"AI: sprawdzanie bezczynności: {ex.Message}"); }
    }

    /// <summary>An AI search: index whatever is new, to the end (also an idle-started run is no longer stopped).</summary>
    public void StartForSearch()
    {
        _searched = true;
        _idleRun = false;
        Start();
    }

    /// <summary>A scan finished: new photos are indexed now only if AI search is in use; otherwise when the computer is idle.</summary>
    public void OnScanFinished()
    {
        if (_searched) Start();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct LastInput { public uint Size; public uint Time; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInput info);

    /// <summary>Time since the last keyboard / mouse input in this Windows session.</summary>
    static TimeSpan IdleTime()
    {
        var li = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.Time));
    }

    // a rotated photo has a new CacheKey: index it at once, so it does not drop out of the results until the next scan
    // (only once the index is in use: an edit alone must not load the model)
    void OnItemsChanged()
    {
        bool used;
        lock (_lock) used = _vecs != null;
        if (used) Start();
    }

    // the text model is loaded on the first search and freed after a while without searches (~250 MB of memory)
    readonly object _textLock = new();
    InferenceSession? _text;
    WordPiece? _tok;
    float[]? _dense;
    DateTime _textUsed;
    Timer? _textTimer;

    public object State()
    {
        lock (_lock)
            return new { running = _job.Running, done = _job.Done, total = _job.Total, failed = _failed, indexed = _vecs?.Count ?? 0, error = _job.Error };
    }

    string Key(Photo p) => _keys.GetValue(p, Library.CacheKey);

    /// <summary>Indexes the photos that are not in the index yet (no-op while a scan runs or nothing changed).</summary>
    public void Start()
    {
        if (!Model.Ready) return;
        if (_job.Start()) Volatile.Write(ref _failed, 0);
    }

    async Task<bool> Index(long gen)
    {
        InferenceSession? vision = null;
        try
        {
            var vecs = Vectors();
            List<(Photo p, string key)> todo;
            lock (_lock) todo = library.All.Select(p => (p, key: Key(p))).Where(x => !vecs.ContainsKey(x.key)).ToList();
            _job.Total = todo.Count;
            if (todo.Count > 0)
            {
                FileOps.Log($"AI: indeksowanie {todo.Count} plików");
                var started = DateTime.UtcNow;
                if (_idleRun) FileOps.Log("AI: komputer bezczynny — indeksowanie w tle");
                vision = Session(Model.PathOf("clip-vision-q8.onnx"));
                var inName = vision.InputMetadata.Keys.First();
                var outName = vision.OutputMetadata.ContainsKey("image_embeds") ? "image_embeds" : vision.OutputMetadata.Keys.First();
                // the index is written whole (~1 kB per photo): every minute, not every few hundred photos, so the
                // first indexing of a big library does not write gigabytes
                var sinceSave = System.Diagnostics.Stopwatch.StartNew();
                using var cts = new CancellationTokenSource();
                _runCts = cts;
                try
                {
                await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = Slots, CancellationToken = cts.Token }, async (x, ct) =>
                {
                    try
                    {
                        var file = await thumbFile(x.p, ct);
                        if (file == null) { Interlocked.Increment(ref _failed); return; }
                        var v = await Work.Low(() => EmbedImage(vision, inName, outName, file));
                        bool save;
                        lock (_lock) { vecs[x.key] = v; save = sinceSave.Elapsed >= SaveEvery; if (save) sinceSave.Restart(); }
                        if (save) Save(); // progress survives closing the program
                    }
                    catch (Exception ex)
                    {
                        if (Interlocked.Increment(ref _failed) <= 5) FileOps.Log($"AI: {x.p.Path}: {ex.GetType().Name}: {ex.Message}");
                    }
                    finally { Interlocked.Increment(ref _job.Done); }
                });
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    // the user is back: keep what is done, the rest when the computer is idle again (or on an AI search)
                    FileOps.Log($"AI: wstrzymano po {_job.Done} z {todo.Count} plików (użytkownik wrócił)");
                    Save();
                    return false;
                }
                finally { _runCts = null; }
                FileOps.Log($"AI: zindeksowano {_job.Done - _failed} plików w {(DateTime.UtcNow - started).TotalSeconds:0} s (nieudane: {_failed})");
            }
            // forget files no longer in the library (but not while a folder is missing, e.g. an unplugged drive)
            if (library.LastScanComplete)
                lock (_lock)
                {
                    var keep = library.All.Select(Key).ToHashSet();
                    foreach (var k in vecs.Keys.Where(k => !keep.Contains(k)).ToList()) vecs.Remove(k);
                }
            Save();
            return true; // LibraryJob runs it again when a scan / an edit happened meanwhile
        }
        finally { vision?.Dispose(); }
    }

    /// <summary>A small file that goes with the text model, embedded in the exe (vocab.txt, clip-text-dense.bin).</summary>
    public static byte[] Resource(string name)
    {
        using var s = typeof(AiIndex).Assembly.GetManifestResourceStream("ai/" + name)
            ?? throw new FileNotFoundException("Brak pliku w programie: " + name);
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>A model session read from the downloaded file.</summary>
    static InferenceSession Session(string path, bool lean = false) => CreateSession(path, lean);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static InferenceSession CreateSession(string path, bool lean)
    {
        var o = Options();
        if (lean)
        {
            // one query at a time: no second, re-arranged copy of the weights and no memory pool kept between runs
            o.AddSessionConfigEntry("session.disable_prepacking", "1");
            o.EnableCpuMemArena = false;
            o.EnableMemoryPattern = false;
        }
        return new InferenceSession(path, o);
    }

    static SessionOptions Options() => new()
    {
        // one thread per call, run on the calling (below-normal priority) thread; parallelism comes from several calls
        IntraOpNumThreads = 1,
        InterOpNumThreads = 1,
        ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
    };

    /// <summary>CLIP preprocessing: shorter side to 224, centre crop 224×224, RGB normalised with CLIP's mean/std.</summary>
    internal static float[] Pixels(string jpegFile)
    {
        using var fs = new FileStream(jpegFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var probe = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int w = probe.Frames[0].PixelWidth, h = probe.Frames[0].PixelHeight;
        fs.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = fs;
        if (w <= h) { bi.DecodePixelWidth = Size; bi.DecodePixelHeight = Math.Max(Size, (int)Math.Round((double)h * Size / w)); }
        else { bi.DecodePixelHeight = Size; bi.DecodePixelWidth = Math.Max(Size, (int)Math.Round((double)w * Size / h)); }
        bi.EndInit();
        bi.Freeze();
        var crop = new CroppedBitmap(bi, new Int32Rect((bi.PixelWidth - Size) / 2, (bi.PixelHeight - Size) / 2, Size, Size));
        var rgb = new FormatConvertedBitmap(crop, PixelFormats.Bgr24, null, 0);
        var px = new byte[Size * Size * 3];
        rgb.CopyPixels(px, Size * 3, 0);

        var t = new float[3 * Size * Size];
        const int plane = Size * Size;
        for (int i = 0; i < plane; i++)
        {
            t[i] = (px[i * 3 + 2] / 255f - Mean[0]) / Std[0];             // R
            t[plane + i] = (px[i * 3 + 1] / 255f - Mean[1]) / Std[1];     // G
            t[2 * plane + i] = (px[i * 3] / 255f - Mean[2]) / Std[2];     // B
        }
        return t;
    }

    static float[] EmbedImage(InferenceSession s, string inName, string outName, string file)
    {
        var input = new DenseTensor<float>(Pixels(file), [1, 3, Size, Size]);
        using var r = s.Run([NamedOnnxValue.CreateFromTensor(inName, input)], [outName]);
        return Normalize(r.First().AsEnumerable<float>().ToArray());
    }

    /// <summary>The query as a unit vector: DistilBERT → mean of the token vectors → 768→512 projection.</summary>
    public float[] EmbedText(string text)
    {
        lock (_textLock)
        {
            if (_text == null && !Model.Ready) throw new ModelMissingException();
            _text ??= Session(Model.PathOf("clip-text-ml-q8.onnx"), lean: true);
            _tok ??= new WordPiece(Encoding.UTF8.GetString(Resource("vocab.txt")));
            if (_dense == null)
            {
                var b = Resource("clip-text-dense.bin");
                _dense = new float[b.Length / 4];
                Buffer.BlockCopy(b, 0, _dense, 0, b.Length);
            }
            _textUsed = DateTime.UtcNow;
            _textTimer ??= new Timer(_ => FreeTextModel(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

            var ids = _tok.Encode(text);
            int n = ids.Count;
            var inputs = new List<NamedOnnxValue>();
            foreach (var name in _text.InputMetadata.Keys)
            {
                var t = new DenseTensor<long>([1, n]);
                for (int i = 0; i < n; i++) t[0, i] = name switch { "input_ids" => ids[i], "attention_mask" => 1, _ => 0 };
                inputs.Add(NamedOnnxValue.CreateFromTensor(name, t));
            }
            using var r = _text.Run(inputs);
            var tokens = r.First().AsTensor<float>(); // [1, n, 768]
            int hid = tokens.Dimensions[2];
            var mean = new float[hid];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < hid; j++) mean[j] += tokens[0, i, j];
            for (int j = 0; j < hid; j++) mean[j] /= n;
            var v = new float[Dim];
            for (int o = 0; o < Dim; o++)
            {
                float sum = 0;
                for (int j = 0; j < hid; j++) sum += _dense[o * hid + j] * mean[j];
                v[o] = sum;
            }
            return Normalize(v);
        }
    }

    void FreeTextModel()
    {
        lock (_textLock)
        {
            if (_text == null || DateTime.UtcNow - _textUsed < TimeSpan.FromMinutes(10)) return;
            _text.Dispose();
            _text = null;
            _textTimer?.Dispose();
            _textTimer = null;
        }
    }

    /// <summary>Before the model files are deleted: stop indexing and let go of the loaded text model.</summary>
    public void Unload()
    {
        _runCts?.Cancel();
        lock (_textLock) { _text?.Dispose(); _text = null; _textTimer?.Dispose(); _textTimer = null; }
    }

    public sealed record Hit(int Id, float Score);

    /// <summary>
    /// The multilingual text model understands single Polish words poorly ("las" is also Spanish, "kot" alone found
    /// screenshots); phrased as a description of a photo they work — checked on a real library of 5660 files.
    /// Other languages: the same phrase in the program's language ("a photo of …"), as people type in it.
    /// </summary>
    public static string Phrase(string query) => T("na zdjęciu widać {0}", query.Trim());

    /// <summary>All indexed library items, best match first, with the cosine similarity to the query.</summary>
    public List<Hit> Search(string query)
    {
        var q = EmbedText(Phrase(query));
        var vecs = Vectors();
        var hits = new List<Hit>();
        lock (_lock)
            foreach (var p in library.All)
                if (vecs.TryGetValue(Key(p), out var v)) hits.Add(new Hit(p.Id, Dot(q, v)));
        hits.Sort((a, b) => b.Score.CompareTo(a.Score));
        return hits;
    }

    static float Dot(float[] a, float[] b)
    {
        float s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    static float[] Normalize(float[] v)
    {
        double n = 0;
        foreach (var x in v) n += x * x;
        var f = (float)(1 / Math.Sqrt(Math.Max(n, 1e-12)));
        for (int i = 0; i < v.Length; i++) v[i] *= f;
        return v;
    }

    // ------------------------------------------------------------ index file: "FTAI", version, dim, count, then
    // per item the 20-byte SHA-1 cache key and 512 half-precision numbers (~1 KB per photo).
    /// <summary>Files were moved (same content, new path → new CacheKey): their vectors are kept under the new keys.</summary>
    public void Renamed(IReadOnlyDictionary<string, string> keys)
    {
        if (keys.Count == 0) return;
        bool changed = false;
        var vecs = Vectors();
        lock (_lock)
            foreach (var (o, n) in keys)
                if (vecs.Remove(o, out var v)) { vecs[n] = v; changed = true; }
        if (changed) Save();
    }

    Dictionary<string, float[]> Vectors()
    {
        lock (_lock)
        {
            if (_vecs != null) return _vecs;
            _vecs = new Dictionary<string, float[]>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(_file))
                {
                    using var r = new BinaryReader(File.OpenRead(_file));
                    if (r.ReadUInt32() == 0x49415446 && r.ReadInt32() == 1 && r.ReadInt32() == Dim)
                    {
                        int count = r.ReadInt32();
                        for (int i = 0; i < count; i++)
                        {
                            var key = Convert.ToHexString(r.ReadBytes(20));
                            var v = new float[Dim];
                            for (int j = 0; j < Dim; j++) v[j] = (float)BitConverter.UInt16BitsToHalf(r.ReadUInt16());
                            _vecs[key] = v;
                        }
                    }
                }
            }
            catch (Exception ex) { FileOps.Log($"AI: indeks nieczytelny, zostanie zbudowany od nowa: {ex.Message}"); _vecs.Clear(); }
            return _vecs;
        }
    }

    void Save()
    {
        List<KeyValuePair<string, float[]>> items;
        lock (_lock) items = _vecs?.ToList() ?? [];
        try
        {
            FileOps.WriteAtomic(_file, s =>
            {
                using var w = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
                w.Write(0x49415446u); // "FTAI"
                w.Write(1);
                w.Write(Dim);
                w.Write(items.Count);
                foreach (var (key, v) in items)
                {
                    w.Write(Convert.FromHexString(key));
                    foreach (var x in v) w.Write(BitConverter.HalfToUInt16Bits((Half)x));
                }
            });
        }
        catch { /* logged by WriteAtomic; the index is rebuilt next time */ }
    }

    public void Dispose()
    {
        library.ItemsChanged -= OnItemsChanged;
        _idleTimer.Dispose();
        Model.Dispose();
        _runCts?.Cancel();
        lock (_textLock) { _text?.Dispose(); _text = null; _textTimer?.Dispose(); }
    }
}
