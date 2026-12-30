using System.Net.Http;
using System.Security.Cryptography;

namespace Fototeka;

/// <summary>
/// The AI search model (two ONNX files, ~225 MB) is not part of the program: it is downloaded once, when the user asks
/// for it, from the app's own GitHub release "models-1", into the data folder (models\). Each file is checked against
/// the SHA-256 written here before it is used, so only these exact files ever run. Small files that go with the text
/// model (vocab.txt, clip-text-dense.bin) are embedded in the exe.
/// - clip-vision-q8.onnx: OpenAI CLIP ViT-B/32 image encoder, 8-bit (Xenova/clip-vit-base-patch32, MIT);
/// - clip-text-ml-q8.onnx (+ vocab.txt, clip-text-dense.bin): multilingual text encoder trained to match it
///   (sentence-transformers/clip-ViT-B-32-multilingual-v1, Apache-2.0).
/// </summary>
public sealed class AiModel : IDisposable
{
    public sealed record ModelFile(string Name, long Size, string Sha256);

    public static readonly ModelFile[] Files =
    [
        new("clip-vision-q8.onnx", 89_117_001, "583fd1110a514667812fee7d684952aaf82a99b959760c8d7dca7e0ab9839299"),
        new("clip-text-ml-q8.onnx", 135_377_779, "fbc8fbeaa5237d96bd1bf430057c70d34de8334a463e933a5faa305f6caeed9c"),
    ];

    public static readonly long TotalBytes = Files.Sum(f => f.Size);
    public const string DefaultSource = "https://github.com/kindtools-app/fototeka/releases/download/models-1/";

    readonly string _source;
    readonly object _lock = new();
    string _phase = "idle"; // idle, downloading
    long _done;
    string? _error;
    CancellationTokenSource? _cts;

    public AiModel(string folder, string? source = null)
    {
        Folder = folder;
        _source = source ?? TestSource() ?? DefaultSource;
    }

    /// <summary>Test builds only (-p:UpdateTest=true): the files from a local server named in FOTOTEKA_MODEL_TEST_URL.</summary>
    static string? TestSource()
    {
#if UPDATE_TEST
        if (Environment.GetEnvironmentVariable("FOTOTEKA_MODEL_TEST_URL") is { Length: > 0 } url
            && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.IsLoopback)
            return url.EndsWith('/') ? url : url + "/";
#endif
        return null;
    }

    public string Folder { get; }

    /// <summary>models\ in the data folder; FOTOTEKA_AI_MODELS=&lt;folder&gt; points elsewhere (tests, a developer copy).</summary>
    public static string FolderFor(string dataDir) =>
        Environment.GetEnvironmentVariable("FOTOTEKA_AI_MODELS") is { Length: > 0 } dir ? dir : Path.Combine(dataDir, "models");

    public string PathOf(string name) => Path.Combine(Folder, name);

    /// <summary>Both files are in place with their full size (the hash was checked when they were downloaded).</summary>
    public bool Ready => Files.All(f => { var fi = new FileInfo(PathOf(f.Name)); return fi.Exists && fi.Length == f.Size; });

    public bool Downloading { get { lock (_lock) return _phase == "downloading"; } }

    public object State()
    {
        lock (_lock)
            return new
            {
                ready = Ready,
                phase = _phase,
                done = _done,
                total = TotalBytes,
                progress = (int)Math.Floor(100.0 * _done / TotalBytes),
                error = _error,
            };
    }

    /// <summary>Starts the download in the background (no-op when it runs or the model is there).</summary>
    public void StartDownload(Func<HttpClient>? http = null)
    {
        lock (_lock)
        {
            if (_phase == "downloading" || Ready) return;
            _phase = "downloading"; _done = 0; _error = null;
            _cts = new CancellationTokenSource();
        }
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try { await DownloadAsync(http ?? CreateHttp, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { FileOps.Log("AI: pobieranie modelu przerwane"); }
            catch (ModelCheckException ex) { FileOps.Log($"AI: {ex.Message}"); error = T("Pobrany plik modelu nie przeszedł kontroli i został usunięty. Spróbuj ponownie."); }
            catch (IOException ex) when (IsDiskFull(ex)) { FileOps.Log($"AI: {ex.Message}"); error = T("Za mało miejsca na dysku na model AI (potrzeba ok. {0} MB).", TotalBytes / 1_000_000); }
            catch (Exception ex) { FileOps.Log($"AI: pobieranie modelu: {ex}"); error = T("Nie udało się pobrać modelu AI. Sprawdź połączenie z internetem i spróbuj ponownie."); }
            lock (_lock) { _phase = "idle"; _error = error; _cts?.Dispose(); _cts = null; }
        });
    }

    public void Cancel() { lock (_lock) _cts?.Cancel(); }

    /// <summary>Stops a download that still runs; it cleans up after itself.</summary>
    public void Dispose() => Cancel();

    static bool IsDiskFull(IOException ex) => (ex.HResult & 0xFFFF) is 112 or 39; // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Fototeka/{AppInfo.Version}");
        return h;
    }

    sealed class ModelCheckException(string message) : Exception(message);

    async Task DownloadAsync(Func<HttpClient> makeHttp, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        using var http = makeHttp();
        FileOps.Log("AI: pobieranie modelu");
        long before = 0;
        foreach (var f in Files)
        {
            var target = PathOf(f.Name);
            if (new FileInfo(target) is { Exists: true } fi && fi.Length == f.Size) { before += f.Size; lock (_lock) _done = before; continue; }
            var part = target + ".part";
            try
            {
                using (var resp = await http.GetAsync(_source + f.Name, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[1 << 16];
                    long got = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        got += n;
                        if (got > f.Size) throw new ModelCheckException($"{f.Name}: plik większy niż oczekiwano");
                        sha.AppendData(buf, 0, n);
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        lock (_lock) _done = before + got;
                    }
                    var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
                    if (got != f.Size || hash != f.Sha256) throw new ModelCheckException($"{f.Name}: rozmiar {got} / SHA-256 {hash} nie zgadza się");
                }
                File.Move(part, target, overwrite: true);
            }
            finally { try { File.Delete(part); } catch { } }
            before += f.Size;
            FileOps.Log($"AI: pobrano {f.Name}");
        }
    }

    /// <summary>Removes the model files (the AI index of the photos stays, so a later download needs no re-indexing).</summary>
    public string? Delete()
    {
        lock (_lock) if (_phase == "downloading") return T("Poczekaj na koniec pobierania albo je przerwij.");
        try
        {
            foreach (var f in Files)
            {
                File.Delete(PathOf(f.Name));
                File.Delete(PathOf(f.Name) + ".part");
            }
            FileOps.Log("AI: model usunięty");
            return null;
        }
        catch (Exception ex)
        {
            FileOps.Log($"AI: usuwanie modelu: {ex.Message}");
            return T("Nie udało się usunąć modelu AI: {0}", ex.Message);
        }
    }
}
