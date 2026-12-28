using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>HTTP API used by the UI (wwwroot/*.js).</summary>
public static class Api
{
    /// <summary>Every API POST must send this header (see Program.Guard).</summary>
    public const string ClientHeader = "X-Fototeka";

    const string Immutable = "private, max-age=31536000, immutable";

    /// <param name="Known">the list the page showed when the user changed it (see Library.SetRoots)</param>
    public sealed record RootsRequest(List<string?>? Roots, List<string?>? Known = null);
    public sealed record DupRequest(List<int>? Ids, string? Action, string? Mode);
    public sealed record UndoRequest(string? Token);

    /// <summary>"Cofnij" after moving duplicates to "duplicates".</summary>
    static readonly MoveUndo DupUndo = new();

    public sealed record IdsRequest(List<int>? Ids, bool? On);
    public sealed record FolderRequest(string? Path);

    static IResult Ok() => Results.Json(new { ok = true });
    internal static IResult Error(string message, int status = 400) => Results.Json(new { error = message }, statusCode: status);

    public static void Map(IEndpointRouteBuilder app, Library library, Func<MainWindow?> window)
    {
        var shown = new Browse.Shown();
        MapLibrary(app, library, window, shown);
        MapMedia(app, library, shown);
        MapFiles(app, library, window);
        Tiles.Map(app, library.TileDir);
        Albums.Map(app, library);
        Transfer.Map(app, library);
        Jobs.Map(app);
        MapCache(app, library);
        SmartAlbums.Map(app, library.DataDir);
    }

    // ------------------------------------------------------------ Settings → Pamięć podręczna (CacheCleaner.cs)
    static void MapCache(IEndpointRouteBuilder app, Library library)
    {
        app.MapGet("/api/cache", async () => Results.Json(await Work.Low(() => CacheCleaner.Measure(library))));
        app.MapPost("/api/cache/clear", async () => Results.Json(await Work.Low(() =>
        {
            CacheCleaner.Clear(library);
            return CacheCleaner.Measure(library);
        })));
    }

    public sealed record UpdateAutoRequest(bool On);
    public sealed record UrlRequest(string? Url);

    // ------------------------------------------------------------ updates of the exe from GitHub (AppUpdates.cs)
    public static void MapUpdates(IEndpointRouteBuilder app, AppUpdates updates)
    {
        app.MapGet("/api/update", () => Results.Json(updates.State()));
        app.MapPost("/api/update/auto", (UpdateAutoRequest req) => { updates.SetAutomatic(req.On); return Results.Json(updates.State()); });
        app.MapPost("/api/update/check", async () => { await updates.CheckAsync(manual: true); return Results.Json(updates.State()); });
        app.MapPost("/api/update/skip", () => { updates.SkipFound(); return Results.Json(updates.State()); });
        // the download runs on; the page follows it with GET /api/update
        app.MapPost("/api/update/install", () =>
        {
            if (!updates.Enabled) return Error("—", 409);
            _ = updates.InstallAsync(); // runs on after the first await; the state already says "downloading"
            return Results.Json(updates.State());
        });
        app.MapPost("/api/update/store", () => { Shell.OpenDefault(StoreUpdates.Page); return Ok(); });
        app.MapPost("/api/update/page", (UrlRequest req) =>
        {
            if (req.Url is not { } url || !updates.IsReleasePage(url)) return Error("—");
            Shell.OpenUrl(url);
            return Ok();
        });
    }

    // ------------------------------------------------------------ "Co nowego" (WhatsNew.cs)
    public static void MapWhatsNew(IEndpointRouteBuilder app, WhatsNew whatsNew)
    {
        // ?update=1: the window after an update (the versions since the last start); else Settings → Co nowego
        app.MapGet("/api/whatsnew", (HttpContext ctx) =>
            Results.Json(whatsNew.Get(ctx.Request.Query["update"] == "1", I18n.Lang)));
        // the page with all releases: a fixed address, never one from the page
        app.MapPost("/api/whatsnew/page", () =>
        {
            if (!whatsNew.ReleasesPage.StartsWith("https://github.com/kindtools-app/", StringComparison.Ordinal)) return Error("—");
            Shell.OpenUrl(whatsNew.ReleasesPage);
            return Ok();
        });
    }

    public sealed record DeviceRequest(string? Id);
    public sealed record SpaceAnswer(string? Id, bool Go);

    // ------------------------------------------------------------ devices: automatic backup
    public static void MapDevices(IEndpointRouteBuilder app, DeviceManager devices, Func<MainWindow?> window)
    {
        app.MapGet("/api/devices", () => Results.Json(devices.ClientList()));
        app.MapPost("/api/devices/refresh", async () => { await Task.Run(devices.Poll); return Results.Json(devices.ClientList()); });
        app.MapPost("/api/devices/config", (DeviceManager.ConfigRequest req) =>
            devices.Configure(req) is { } err ? Error(err) : Results.Json(devices.ClientList()));
        app.MapPost("/api/devices/run", (DeviceRequest req) =>
            devices.StartJob(req.Id ?? "") is { } err ? Error(err, 409) : Results.Json(devices.ClientList()));
        // sort the photos lying directly in the backup folder into yyyy\yyyy-MM (files are only moved, never deleted)
        app.MapPost("/api/devices/sort", (DeviceRequest req) =>
            devices.StartReorganize(req.Id ?? "") is { } err ? Error(err, 409) : Results.Json(devices.ClientList()));
        app.MapPost("/api/devices/reminder", (DeviceManager.ReminderRequest req) =>
            devices.ConfigureReminder(req) is { } err ? Error(err) : Results.Json(devices.ClientList()));
        app.MapPost("/api/devices/cancel", (DeviceRequest req) => { devices.Cancel(req.Id ?? ""); return Ok(); });
        // little space would be left on the backup drive: the user's "copy anyway" / "don't"
        app.MapPost("/api/devices/space", (SpaceAnswer req) =>
            devices.AnswerSpace(req.Id ?? "", req.Go) is { } err ? Error(err, 409) : Results.Json(devices.ClientList()));
        app.MapPost("/api/devices/forget", (DeviceRequest req) =>
            devices.Forget(req.Id ?? "") is { } err ? Error(err, 409) : Results.Json(devices.ClientList()));
        // Opens the backup folder of a device in Explorer (only folders configured as backup destinations).
        app.MapPost("/api/devices/opendest", (DeviceRequest req) =>
        {
            var dest = devices.DestOf(req.Id ?? "");
            if (dest == null || !Directory.Exists(dest)) return Error(T("Folder kopii jeszcze nie istnieje."), 404);
            Shell.OpenFolder(dest);
            return Ok();
        });
    }

    // ------------------------------------------------------------ folders, scanning, listing
    static void MapLibrary(IEndpointRouteBuilder app, Library library, Func<MainWindow?> window, Browse.Shown shown)
    {
        app.MapGet("/api/state", () => Results.Json(library.State()));
        // "Spróbuj teraz" on the bar about changes that could not be saved (SaveWatch.cs)
        app.MapPost("/api/unsaved/retry", async () => Results.Json(new { unsaved = await Task.Run(SaveWatch.RetryNow) }));
        app.MapGet("/api/photos", () => Results.Json(library.ClientList()));
        app.MapGet("/api/players", () => Results.Json(new { vlc = Shell.FindVlc() != null, embed = window() != null && EmbeddedPlayer.VlcAvailable() }));

        app.MapPost("/api/pick", async () =>
        {
            var w = window();
            if (w == null) return Results.Json(new { paths = Array.Empty<string>() });
            var paths = await w.Dispatcher.InvokeAsync(() => w.PickFolders(library.Roots.LastOrDefault()));
            return Results.Json(new { paths });
        });

        // Replace the whole folder list (add / remove in the UI) and rescan.
        app.MapPost("/api/roots", (RootsRequest req) =>
        {
            var roots = (req.Roots ?? []).Select(r => r?.Trim().Trim('"')).Where(r => !string.IsNullOrEmpty(r)).Cast<string>().ToList();
            // New folders must exist; already-saved ones the user chose to keep (e.g. unplugged drive) may be missing.
            var missing = roots.FirstOrDefault(r => !Directory.Exists(r) && !library.Roots.Contains(r, StringComparer.OrdinalIgnoreCase));
            if (missing != null) return Error(T("Folder nie istnieje: {0}", missing));
            library.SetRoots(roots, req.Known?.Where(r => !string.IsNullOrWhiteSpace(r)).Cast<string>());
            return Ok();
        });

        // In-app folder browser (shows the photos inside a folder before it is added).
        app.MapGet("/api/browse", async (string? path) =>
        {
            if (string.IsNullOrWhiteSpace(path)) return Results.Json(await Task.Run(Browse.Start));
            try { return Results.Json(shown.Add(await Task.Run(() => Browse.List(path)))); }
            catch (DirectoryNotFoundException) { return Error(T("Folder nie istnieje: {0}", path), 404); }
            catch (UnauthorizedAccessException) { return Error(T("Brak dostępu do folderu: {0}", path), 403); }
            catch (Exception ex) { return Error(ex.Message, 500); }
        });

        app.MapGet("/api/browse/count", async (string? path, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return Results.NotFound();
            return Results.Json(await Task.Run(() => Browse.CountDeep(path, ctx.RequestAborted)));
        });

        app.MapPost("/api/scan", () => { library.StartScan(); return Ok(); });

        app.MapPost("/api/hash/start", () => { library.StartHashing(); return Results.Json(library.HashState()); });
        app.MapGet("/api/hash", () => Results.Json(library.HashState()));
        var noPreview = new NoPreview(library, p => ThumbFile(library, p, CancellationToken.None));
        app.MapPost("/api/nopreview/start", () => { noPreview.Start(); return Results.Json(noPreview.State()); });
        app.MapGet("/api/nopreview", () => Results.Json(noPreview.State()));
        app.MapPost("/api/similar/start", () => { library.Similar.Start(); return Results.Json(library.Similar.State()); });
        app.MapGet("/api/similar", () => Results.Json(library.Similar.State()));

        // AI search by picture content (AiIndex.cs). Results: ids with their match score, best first.
        var ai = library.Ai ??= new AiIndex(library, library.DataDir, (p, ct) => ThumbFile(library, p, ct));
        app.MapGet("/api/ai", () => Results.Json(ai.State()));
        // the model is downloaded only when the user asks (AiModel.cs)
        app.MapGet("/api/ai/model", () => Results.Json(ai.Model.State()));
        app.MapPost("/api/ai/model/download", () => { ai.Model.StartDownload(); return Results.Json(ai.Model.State()); });
        app.MapPost("/api/ai/model/cancel", () => { ai.Model.Cancel(); return Results.Json(ai.Model.State()); });
        app.MapPost("/api/ai/model/delete", () =>
        {
            ai.Unload();
            return ai.Model.Delete() is { } err ? Error(err, 409) : Results.Json(ai.Model.State());
        });
        app.MapGet("/api/ai/search", async (string? q) =>
        {
            q = q?.Trim();
            if (string.IsNullOrEmpty(q)) return Results.Json(new { hits = Array.Empty<object>() });
            if (!ai.Model.Ready) return Results.Json(new { hits = Array.Empty<object>(), needModel = true });
            ai.StartForSearch(); // indexes whatever is new (no-op when up to date)
            try
            {
                // the best 2000 are plenty (the page shows ~100 at a time) and keep the answer small
                var hits = await Work.Low(() => ai.Search(q));
                return Results.Json(new { hits = hits.Take(2000).Select(h => new object[] { h.Id, MathF.Round(h.Score, 4) }), state = ai.State() });
            }
            catch (AiIndex.ModelMissingException)
            {
                return Results.Json(new { hits = Array.Empty<object>(), needModel = true });
            }
            catch (Exception ex)
            {
                FileOps.Log($"AI: wyszukiwanie nie powiodło się: {ex}");
                return Error(T("Wyszukiwanie AI nie działa: {0}", ex.Message), 500);
            }
        });
    }

    // ------------------------------------------------------------ thumbnails, viewing, playing, rotating
    /// <summary>Shorter side of the big-tile thumbnail (/api/bigthumb); the usual ones have 320.</summary>
    internal const int BigTile = 1080;
    internal const string BigTileSuffix = "_t1080";

    static void MapMedia(IEndpointRouteBuilder app, Library library, Browse.Shown shown)
    {
        // Generated JPEG (thumbnail, or a preview with a suffix) from the disk cache (thumbs\ab\<key><suffix>.jpg), made on
        // first request. At most half of the cores make them (Work.Gate…; each decode is single-threaded): the PC stays usable.
        async Task<IResult> Cached(Photo p, string suffix, Func<Task<byte[]?>> make, HttpContext ctx)
        {
            string? file;
            try { file = await CachedFile(library, p, suffix, make, ctx.RequestAborted); }
            catch (OperationCanceledException) { return Results.StatusCode(499); } // a tile scrolled away / page closed: not made at all
            if (file == null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = Immutable;
            return Results.File(file, "image/jpeg");
        }

        Task<IResult> CachedThumb(Photo p, HttpContext ctx) => Cached(p, "", () => MakeThumb(p, ctx.RequestAborted), ctx);

        app.MapGet("/api/thumb/{id:int}", (int id, HttpContext ctx) =>
        {
            var p = library.Get(id);
            return p == null ? Task.FromResult(Results.NotFound()) : CachedThumb(p, ctx);
        });

        // Thumbnail of any photo/video file by path (folder browser, before the folder is in the library),
        // only from the folders the browser has shown.
        // Same cache key as library thumbnails, so they are reused after the folder is added.
        app.MapGet("/api/fthumb", async (string? path, HttpContext ctx) =>
        {
            if (string.IsNullOrEmpty(path) || !Library.IsMedia(path) || !shown.Has(path)) return Results.NotFound();
            var fi = new FileInfo(path);
            if (!fi.Exists) return Results.NotFound();
            bool video = Library.VideoExtensions.Contains(fi.Extension);
            long mtime = fi.LastWriteTimeUtc.Ticks;
            int or = 1;
            if (!video)
            {
                try { or = (await Task.Run(() => Library.ReadMeta(fi.FullName, fi.Length, mtime))).Or; } catch (Exception logEx) { FileOps.LogQuiet("orientacja w podglądzie folderu", logEx); }
            }
            var p = new Photo(-1, fi.FullName, fi.Name, fi.DirectoryName ?? "", video, new Meta(fi.Length, mtime, null, null, null, null, or, 0, 0));
            return await CachedThumb(p, ctx);
        });

        // Big tiles (one or two photos on the screen): a 1080 px thumbnail (shorter side), made once and kept like the
        // thumbnails. The original would do too, but a dozen 12-50 MP photos decoded at once take gigabytes of memory.
        app.MapGet("/api/bigthumb/{id:int}", async (int id, HttpContext ctx) =>
        {
            var p = library.Get(id);
            if (p == null || p.Video || !File.Exists(p.Path)) return Results.NotFound();
            return await Cached(p, BigTileSuffix, () => Work.Low<byte[]?>(() => BigTileFromPreview(library, p) ?? Imaging.Thumbnail(p.Path, BigTile, p.M.Or)), ctx);
        });

        app.MapGet("/api/view/{id:int}", async (int id, HttpContext ctx) =>
        {
            var p = library.Get(id);
            if (p == null || !File.Exists(p.Path)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = Immutable;
            var ext = Path.GetExtension(p.Path);
            if (p.Video) return Results.File(p.Path, Mime.ForVideo(ext), enableRangeProcessing: true);
            // a WebP with an orientation in its EXIF: the browser ignores it there, so such a file is shown turned as a preview
            bool turned = Rotate.IsWebP(ext) && p.M.Or > 1;
            if (Imaging.BrowserNative.Contains(ext) && !turned) return Results.File(p.Path, Mime.ForFile(ext), enableRangeProcessing: true);
            // HEIC, TIFF…: converted once (HEIC takes ~2 s per photo), then served from the cache
            return await Cached(p, "_2560", () => Task.Run<byte[]?>(() => Imaging.Preview(p.Path, 2560, p.M.Or)), ctx);
        });

        // HEIC, TIFF… in full size, when the preview is zoomed in beyond its 2560 px. Not kept on disk (several MB each).
        app.MapGet("/api/full/{id:int}", async (int id, HttpContext ctx) =>
        {
            var p = library.Get(id);
            if (p == null || p.Video || !File.Exists(p.Path)) return Results.NotFound();
            try { await Work.ViewGate.WaitAsync(ctx.RequestAborted); }
            catch (OperationCanceledException) { return Results.StatusCode(499); }
            try
            {
                var jpeg = await Task.Run(() => Imaging.Preview(p.Path, int.MaxValue, p.M.Or));
                ctx.Response.Headers.CacheControl = Immutable;
                return Results.Bytes(jpeg, "image/jpeg");
            }
            catch (Exception ex) { FileOps.LogQuiet($"pełny rozmiar {Ext(p)}", ex); return Results.NotFound(); }
            finally { Work.ViewGate.Release(); }
        });

        // Motion photo: the MP4 embedded in a JPEG.
        app.MapGet("/api/motion/{id:int}", async (int id, HttpContext ctx) =>
        {
            var p = library.Get(id);
            if (p == null || !p.M.Mp) return Results.NotFound();
            string? file;
            try { file = await Task.Run(() => Motion.Extract(p.Path, library.MotionDir, Library.CacheKey(p))); }
            catch (Exception ex) { FileOps.LogQuiet("film z motion photo", ex); return Results.NotFound(); }
            if (file == null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = Immutable;
            return Results.File(file, "video/mp4", enableRangeProcessing: true);
        });

        // The browser's own player (used when VLC can't be loaded) asks whether a video starts muted; VLC knows it itself.
        app.MapGet("/api/slowmo/{id:int}", async (int id) =>
            library.Get(id) is { Video: true } p ? Results.Json(await Task.Run(() => SlowMotion.HasStretchedSound(p.Path))) : Results.NotFound());

        app.MapPost("/api/play/{id:int}", (int id, string? player) =>
            WithItem(library, id, p => Shell.Play(p.Path, player == "vlc")));

        // One rotation of the same photo at a time: two quick presses must compose (the second reads the orientation the
        // first wrote). Other photos don't wait. An id belongs to one file for good, so its lock can stay.
        var rotating = new System.Collections.Concurrent.ConcurrentDictionary<int, object>();
        app.MapPost("/api/rotate/{id:int}", (int id, string? dir, bool? force) =>
        {
          lock (rotating.GetOrAdd(id, _ => new object()))
          {
            var p = library.Get(id);
            if (p == null || p.Video) return Results.NotFound();
            // changed since the scan (e.g. rotated in another program): read it again, so the new orientation is
            // composed from the one the file has now, not the remembered one
            if (!StillThere(p))
            {
                if (library.Refresh(id) is not { } fresh) return Results.NotFound();
                p = fresh;
            }
            Rotate.Result r;
            try { r = Rotate.Apply(p.Path, p.M.Or, dir != "left", force == true); }
            catch (Rotate.MetadataLostException ex) { return Error(ex.Message, 409); } // the file is unchanged; the message says why
            catch (Exception ex) { return Error(T("Nie udało się obrócić: {0}", ex.Message), 500); }
            if (r == Rotate.Result.NeedsReencode) return Results.Json(new { needsReencode = true });
            if (r == Rotate.Result.Unsupported)
                return Error(Rotate.IsWebP(Path.GetExtension(p.Path))
                    ? T("Tego pliku WEBP nie da się obrócić: jest animowany albo uszkodzony. Plik został bez zmian.")
                    : Rotate.IsLosslessFormat(Path.GetExtension(p.Path))
                    ? T("Animowanego GIF-a ani wielostronicowego TIFF-a nie da się obrócić. Plik został bez zmian.")
                    : T("Fototeka nie obraca plików {0}. Plik został bez zmian.", Path.GetExtension(p.Path).TrimStart('.').ToUpperInvariant()));
            var np = library.Refresh(id);
            return np == null ? Results.NotFound() : Results.Json(new { item = library.ClientItem(np), gen = library.GenText });
          }
        });
    }

    /// <summary>
    /// Path of a generated JPEG in the disk cache (thumbs\ab\&lt;key&gt;&lt;suffix&gt;.jpg), made first if missing; null when it
    /// can't be made. Throws OperationCanceledException when cancelled (waiting for a free slot or while making it).
    /// </summary>
    static async Task<string?> CachedFile(Library library, Photo p, string suffix, Func<Task<byte[]?>> make, CancellationToken ct)
    {
        var key = Library.CacheKey(p);
        var file = Path.Combine(library.ThumbDir, key[..2], key + suffix + ".jpg");
        if (File.Exists(file))
        {
            if (suffix.Length > 0) CacheCleaner.Used(file);
            return file;
        }
        var gate = suffix == BigTileSuffix ? Work.BigTileGate : suffix.Length > 0 ? Work.ViewGate : p.Video ? Work.VideoGate : Work.Gate;
        await gate.WaitAsync(ct);
        try
        {
            if (!File.Exists(file))
            {
                var bytes = await make();
                if (bytes == null) return null;
                FileOps.WriteAtomic(file, bytes, durable: false);
            }
            return file;
        }
        catch (OperationCanceledException) { throw; } // cancelled, not "can't be made": no 404 the page would remember
        catch (Exception ex) { FileOps.LogQuiet($"miniatura / podgląd {Ext(p)}", ex); return null; }
        finally { gate.Release(); }
    }

    /// <summary>The big-tile thumbnail from the photo's preview, when one was made already (HEIC opened before): a few
    /// dozen ms instead of decoding the whole HEIC again. Null when there is none or it is too small (a panorama).</summary>
    internal static byte[]? BigTileFromPreview(Library library, Photo p)
    {
        var key = Library.CacheKey(p);
        var file = Path.Combine(library.ThumbDir, key[..2], key + "_2560.jpg");
        if (!File.Exists(file)) return null;
        try
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var f = System.Windows.Media.Imaging.BitmapDecoder.Create(fs, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                    System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
                if (Math.Min(f.PixelWidth, f.PixelHeight) < BigTile) return null;
            }
            return Imaging.Thumbnail(file, BigTile, 1); // the preview is already turned the right way up
        }
        catch (Exception ex) { FileOps.LogQuiet("duży kafelek z podglądu", ex); return null; }
    }

    /// <summary>The library thumbnail file (made if needed) — also what the AI index looks at.</summary>
    internal static Task<string?> ThumbFile(Library library, Photo p, CancellationToken ct) =>
        CachedFile(library, p, "", () => MakeThumb(p, ct), ct);

    /// <summary>Images: WIC (fast scaled decode). Videos, and images WIC can't decode: the Windows Shell thumbnail.</summary>
    static async Task<byte[]?> MakeThumb(Photo p, CancellationToken ct = default)
    {
        if (!p.Video)
        {
            try { return await Work.Low(() => Imaging.Thumbnail(p.Path, 320, p.M.Or)); }
            catch (Exception ex) { FileOps.LogQuiet($"miniatura WIC {Ext(p)}", ex); } // falls through to the shell
        }
        try { if (await ShellThumb.GetJpegAsync(p.Path, 640) is { } shell) return shell; }
        catch (Exception ex) { FileOps.LogQuiet($"miniatura Windows {Ext(p)}", ex); } // e.g. HEVC video without the Windows codec
        return p.Video ? await VideoFrame.GrabAsync(p.Path, p.M.Dur, 640, ct) : null;
    }

    // ------------------------------------------------------------ file operations
    static void MapFiles(IEndpointRouteBuilder app, Library library, Func<MainWindow?> window)
    {
        app.MapPost("/api/reveal/{id:int}", (int id) => WithItem(library, id, p => Shell.Reveal(p.Path)));
        app.MapPost("/api/open/{id:int}", (int id) => WithItem(library, id, p => Shell.OpenDefault(p.Path)));
        // Microsoft Store page of "HEVC Video Extensions" (fixed address; the free OEM variant is often not installable)
        app.MapPost("/api/hevcstore", () => { Shell.OpenDefault("ms-windows-store://pdp/?ProductId=9NMZLZ57R3T7"); return Ok(); });

        app.MapPost("/api/openfolder", (FolderRequest req) =>
        {
            // Only the app's own duplicates folders can be opened this way.
            var ok = req.Path != null && library.Roots.Any(r => Library.DupFolderFor(r).Equals(req.Path, StringComparison.OrdinalIgnoreCase));
            if (!ok || !Directory.Exists(req.Path)) return Results.NotFound();
            Shell.OpenFolder(req.Path!);
            return Ok();
        });

        app.MapPost("/api/fav", (IdsRequest req) =>
        {
            library.SetFavorite(Items(library, req.Ids), req.On ?? true);
            return Ok();
        });

        // The user's own "Inne" category (receipts, documents…).
        app.MapPost("/api/other", (IdsRequest req) =>
        {
            library.SetOther(Items(library, req.Ids), req.On ?? true);
            return Ok();
        });

        // Screenshot / internet picture: on = true / false marks by hand, null goes back to automatic detection.
        app.MapPost("/api/screenshot", (IdsRequest req) =>
        {
            var items = Items(library, req.Ids).ToList();
            library.SetScreenshot(items, req.On);
            return Results.Json(new { items = items.Select(p => new { id = p.Id, ss = library.IsScreenshot(p), sm = req.On != null && req.On != Screenshots.Auto(p) }) });
        });

        app.MapPost("/api/trash", (IdsRequest req) =>
        {
            using var gate = FileJobs.TryEnter();
            if (gate == null) return Error(FileJobs.BusyText, 409);
            var failed = new List<FileOps.Failure>();
            var removed = Trash(Items(library, req.Ids), failed, out var missing);
            library.Remove(removed);
            if (missing) library.StartScan();
            return Results.Json(new { done = removed.Count, removed, failed, gen = library.GenText, rescan = missing });
        });

        // Copy full paths to the Windows clipboard (works even when the page has no focus, unlike navigator.clipboard).
        app.MapPost("/api/copypaths", async (IdsRequest req) =>
        {
            var text = string.Join("\r\n", Items(library, req.Ids).Select(p => p.Path));
            var w = window();
            if (w == null || text.Length == 0) return Results.Json(new { ok = false, text });
            try
            {
                await w.Dispatcher.InvokeAsync(() =>
                {
                    // another program may hold the clipboard for a moment: retry a few times
                    for (int i = 0; ; i++)
                    {
                        try { System.Windows.Clipboard.SetDataObject(text, true); return; }
                        catch (System.Runtime.InteropServices.COMException) when (i < 5) { Thread.Sleep(50); }
                    }
                });
                return Ok();
            }
            catch (Exception ex) { return Error(T("Nie udało się skopiować do schowka: {0}", ex.Message), 500); }
        });

        app.MapPost("/api/pickdest", async () =>
        {
            var w = window();
            if (w == null) return Results.Json(new { path = (string?)null });
            var path = await w.Dispatcher.InvokeAsync(() => w.PickFolders(null, false).FirstOrDefault());
            return Results.Json(new { path });
        });

        // Move selected duplicates to <root>\duplicates or send them to the Recycle Bin.
        // Safety: refuses any file whose group keeps no other copy: not selected and still on disk unchanged
        // (a copy deleted outside the app since the scan does not count).
        app.MapPost("/api/dups/apply", (DupRequest req) =>
        {
            if (library.Scanning) return Error(T("Poczekaj na koniec skanowania."), 409);
            if (req.Action is not ("move" or "trash")) return Error(T("Nieznana operacja."));
            using var gate = FileJobs.TryEnter();
            if (gate == null) return Error(FileJobs.BusyText, 409);
            var items = Items(library, req.Ids);
            var selected = items.Select(p => p.Id).ToHashSet();
            var failed = new List<FileOps.Failure>();
            var ok = new List<Photo>();
            var groupOf = library.GroupLookup(req.Mode); // once per request: fast on large libraries
            var there = new Dictionary<int, bool>();     // each kept copy is checked on disk only once
            bool KeptCopy(Photo o) => there.TryGetValue(o.Id, out var b) ? b : there[o.Id] = StillThere(o);
            // One file seen under two paths (a junction, a "subst" drive, a mapped share of this computer) is no copy: it
            // goes together with the selected one. So a kept copy may not be the same file as any selected item.
            var identity = new Dictionary<int, FileIdentity.Info?>();
            FileIdentity.Info? Identity(Photo o) => identity.TryGetValue(o.Id, out var i) ? i : identity[o.Id] = FileIdentity.Of(o.Path);
            bool SelectedToo(Photo kept, IEnumerable<Photo> group) => Identity(kept) is { } k &&
                group.Any(o => selected.Contains(o.Id) && Identity(o) is { } s && FileIdentity.Same(k, s));
            var stays = new Dictionary<int, Photo>();    // copy → the same picture that is left
            foreach (var p in items)
            {
                var group = groupOf(p);
                var others = group.Where(o => o.Id != p.Id && !selected.Contains(o.Id) && KeptCopy(o)).ToList();
                if (others.Count == 0) { failed.Add(new(p.Name, T("zaznaczono wszystkie kopie — jedna musi zostać"))); continue; }
                // not only "all of them": beside such a path there may be another photo of the same name and size, and the path
                // would then be taken for the copy that stays
                others.RemoveAll(o => SelectedToo(o, group));
                if (others.Count == 0)
                { failed.Add(new(p.Name, T("to ten sam plik widoczny w dwóch folderach, a nie kopia — nie ma drugiego egzemplarza"))); continue; }
                if (!StillThere(p)) { failed.Add(new(p.Name, T("plik zmienił się lub zniknął od skanowania"))); continue; }
                // the same name and size are not yet the same picture (cameras count from IMG_0001 again): the bytes decide.
                // Series ("similar") are different shots by nature and the user picks them by eye.
                if (req.Mode != "similar")
                {
                    Photo? same;
                    try { same = others.FirstOrDefault(o => library.SamePicture(p, o)); }
                    catch (Exception ex) { failed.Add(new(p.Name, ex.Message)); continue; }
                    if (same == null) { failed.Add(new(p.Name, T("to inne zdjęcie o takiej samej nazwie i rozmiarze, a nie kopia"))); continue; }
                    stays[p.Id] = same;
                }
                ok.Add(p);
            }

            var folders = new List<string>();
            var removed = new List<int>();
            var moves = new List<(string From, string To)>();
            var marked = new List<Photo>(); // kept photos that took over a mark of their copy
            void Carry(Photo p) { if (stays.TryGetValue(p.Id, out var kept) && library.CarryMarks(p, kept)) marked.Add(kept); }
            if (req.Action == "move")
            {
                foreach (var p in ok)
                {
                    try
                    {
                        var root = library.RootOf(p.Path) ?? Path.GetDirectoryName(p.Path)!;
                        var to = FileOps.MoveToDuplicates(p.Path, root);
                        Carry(p);
                        library.MovedFile(p.Path, to);
                        moves.Add((p.Path, to));
                        folders.Add(Library.DupFolderFor(root));
                        removed.Add(p.Id);
                    }
                    catch (Exception ex) { failed.Add(new(p.Name, ex.Message)); }
                }
            }
            else
            {
                removed.AddRange(Trash(ok, failed, out _)); // StillThere above: all of them were there
                foreach (var p in ok) if (removed.Contains(p.Id)) Carry(p);
            }

            library.Remove(removed);
            return Results.Json(new
            {
                done = removed.Count,
                removed,
                failed,
                folders = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                undo = DupUndo.Remember(moves),
                marked = marked.DistinctBy(p => p.Id).Select(library.ClientItem),
                gen = library.GenText,
            });
        });

        // "Cofnij" after moving duplicates: every file goes back where it was. Nothing is overwritten: a file whose old
        // place is taken again (or that was moved / deleted from "duplicates" since) stays where it is and is reported.
        app.MapPost("/api/dups/undo", (UndoRequest req) =>
        {
            if (library.Scanning) return Error(T("Poczekaj na koniec skanowania."), 409);
            using var gate = FileJobs.TryEnter();
            if (gate == null) return Error(FileJobs.BusyText, 409);
            if (DupUndo.Take(req.Token) is not { } moves) return Error(T("Tego przeniesienia nie można już cofnąć."), 409);
            var (back, failed) = FileOps.MoveBack(moves);
            foreach (var (from, to) in back) library.MovedFile(to, from);
            if (back.Count > 0) library.StartScan(); // the files come back into the library
            return Results.Json(new { done = back.Count, failed });
        });
    }

    // ------------------------------------------------------------ helpers

    /// <summary>"(.heic)": the file type in log lines, so each type gets its own few lines (FileOps.LogQuiet).</summary>
    static string Ext(Photo p) => "(" + Path.GetExtension(p.Path).ToLowerInvariant() + ")";

    /// <summary>The file is still on disk with the size and modification time it had when scanned.</summary>
    static bool StillThere(Photo p)
    {
        try
        {
            var fi = new FileInfo(p.Path);
            return fi.Exists && fi.Length == p.M.Size && fi.LastWriteTimeUtc.Ticks == p.M.MTime;
        }
        catch { return false; }
    }

    static IResult WithItem(Library library, int id, Action<Photo> action)
    {
        var p = library.Get(id);
        if (p == null) return Results.NotFound();
        try { action(p); }
        catch (Exception ex) { return Error(ex.Message, 500); }
        return Ok();
    }

    internal static List<Photo> Items(Library library, List<int>? ids) =>
        (ids ?? []).Distinct().Select(library.Get).Where(p => p != null).Cast<Photo>().ToList();

    /// <summary>Recycle Bin; returns ids of files that are really gone. A file that was not where the library had it
    /// (moved or deleted outside, or sorted into rok\miesiąc meanwhile) is not counted as deleted: it is reported, and
    /// <paramref name="missing"/> says a rescan should show where it is now.</summary>
    static List<int> Trash(List<Photo> items, List<FileOps.Failure> failed, out bool missing)
    {
        var existing = items.Where(p => File.Exists(p.Path)).ToList();
        missing = existing.Count < items.Count;
        var why = FileOps.RecycleEach(existing.Select(p => p.Path).ToList());
        var gone = new List<int>();
        foreach (var p in items)
            if (!existing.Contains(p)) failed.Add(new(p.Name, T("pliku nie ma już w tym miejscu — lista zostanie odświeżona")));
            else if (File.Exists(p.Path)) failed.Add(new(p.Name, why.GetValueOrDefault(p.Path) ?? T("nie został usunięty")));
            else gone.Add(p.Id);
        return gone;
    }
}
