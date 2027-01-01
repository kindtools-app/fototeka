using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fototeka;

public static class Program
{
    static string? _dataDir;
    /// <summary>Settings, caches and favorites: "Dane" next to the exe (DataLocation.cs). FOTOTEKA_DATA overrides it
    /// (separate profile, e.g. for testing). Worked out on first use, so tests that never ask don't touch any folder.</summary>
    public static string DataDir => _dataDir ??=
        DataLocation.Resolve(Environment.GetEnvironmentVariable("FOTOTEKA_DATA"), DataLocation.ExeDir, DataLocation.LegacyDir);

    [STAThread]
    public static void Main(string[] args)
    {
        // started by the Task Scheduler: only check whether a backup reminder is due (no server, no scan)
        if (args.Contains(Reminder.Arg, StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(DataDir)) return;
            FileOps.LogDir = DataDir;
            I18n.Init(DataDir);
            Reminder.RunFromTask(DataDir);
            return;
        }

        // started by an update: wait for the old instance to close (port, data folder)
        AppUpdates.AfterUpdateStart(args);

        // One Fototeka per data folder: a second start (double click, shortcut + exe) would scan, write the caches and
        // copy from the same phone at the same time. It hands its folders ("Dodaj do Fototeki") to the running one, or
        // just brings it to the front, and ends here. After an update the old instance may still be closing: wait for it.
        var toAdd = ExplorerMenu.FoldersToAdd(args).Where(Directory.Exists).ToList();
        using var instance = SingleInstance.TryAcquire(DataDir, AppUpdates.UpdatedFrom != null ? TimeSpan.FromSeconds(30) : TimeSpan.Zero);
        if (instance == null)
        {
            bool handed = toAdd.Count > 0 ? SingleInstance.SendToRunning(DataDir, toAdd) : SingleInstance.ShowRunning(DataDir);
            if (Directory.Exists(DataDir))
            {
                FileOps.LogDir = DataDir;
                FileOps.Log($"druga kopia: Fototeka już działa z tym folderem danych ({(handed ? "przekazano" : "brak odpowiedzi")}), koniec");
            }
            return;
        }

        // first start with the portable folder: bring the old data over (copied, the old folder stays)
        bool portable = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA"))
                        && !DataDir.Equals(DataLocation.LegacyDir, StringComparison.OrdinalIgnoreCase);
        if (portable) FileOps.LogDir = DataDir; // the copy's progress goes to the new log
        try { if (portable) _ = DataLocation.Migrate(DataLocation.LegacyDir, DataDir); } // thumbnails go on in the background
        catch (Exception ex) { FileOps.Log($"przenoszenie danych nie powiodło się: {ex}"); }
        Directory.CreateDirectory(DataDir);
        FileOps.LogDir = DataDir;
        I18n.Init(DataDir);
        // the same data folder open on another Windows account or computer: stop before anything is read or written there
        using var dataLock = DataLock.TryAcquire(DataDir, TimeSpan.FromSeconds(2));
        if (dataLock == null)
        {
            FileOps.Log("start: ten folder danych jest już otwarty w Fototece na innym koncie Windows albo komputerze, koniec");
            System.Windows.MessageBox.Show(
                T("Fototeka z tym samym folderem danych działa już na innym koncie Windows albo na innym komputerze. Zamknij ją tam i spróbuj ponownie.") + "\n\n" + DataDir,
                "Fototeka", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        FileOps.Log($"start: {Environment.ProcessPath} (zbudowano {File.GetLastWriteTime(Environment.ProcessPath ?? ""):yyyy-MM-dd HH:mm}), dane: {DataDir}");
        // VLC frame grabs go to the data folder's own temp folder, not %TEMP% on (a nearly full) C:
        VideoFrame.TempRoot = Path.Combine(DataDir, "temp");
        Task.Run(VideoFrame.CleanTemp);
        var library = new Library(DataDir);
        MainWindow? window = null;
        AppUpdates.CleanUpInBackground();
        using var updates = new AppUpdates(DataDir, AppUpdates.ShouldEnable(), AppInfo.CurrentVersion,
            askStore: AppUpdates.StoreQuestion());
        if (AppUpdates.UpdatedFrom != null) FileOps.Log($"aktualizacje: uruchomiono po aktualizacji z {AppUpdates.UpdatedFrom}");
        // "Co nowego" once after an update (Store or GitHub); a fresh install has no folders in the library yet
        var whatsNew = WhatsNew.Start(DataDir, AppInfo.CurrentVersion, hasData: library.Roots.Count > 0);

        // Automatic backups from phones / cards / cameras when they are plugged in.
        using var devices = new DeviceManager(DataDir, new WindowsDeviceProvider(), library);
        devices.Start();
        // backup reminder in the Task Scheduler (real profile only); kept in step when its settings change
        Reminder.SyncTaskInBackground(DataDir);
        devices.ReminderChanged = () => Reminder.SyncTaskInBackground(DataDir);
        // "Dodaj do Fototeki" in the folder menu: written again with this exe's path and language (real profile only)
        Task.Run(() => ExplorerMenu.Sync(DataDir));

        updates.Blocked = () => devices.AnyRunning ? T("Poczekaj na koniec kopiowania z urządzenia, potem zainstaluj aktualizację.")
            : Jobs.AnyRunning ? FileJobs.BusyText : null;
        // a new random key on every start: only our own window gets it (see Guard)
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var web = BuildServer(library, () => window, devices: devices, updates: updates, key: key, whatsNew: whatsNew);
        web.StartAsync().GetAwaiter().GetResult();
        var url = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        library.ScanFinished += () => Task.Run(() => Work.LowPriority(() => CacheCleaner.CleanIfDue(library)));
        library.ScanFinished += () => Task.Run(() => Work.LowPriority(() => Leftovers.Clean(library)));
        library.ScanFinished += () => library.Ai?.OnScanFinished(); // AI search in use: index new photos now (else when idle)

        var addedNotice = LoadLibrary(library, toAdd, args.Where(Directory.Exists).ToList());

        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        // a crash leaves its cause in fototeka.log (Windows' own log only says "unhandled .NET exception")
        app.DispatcherUnhandledException += (_, e) => FileOps.Log($"błąd w oknie: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => FileOps.Log($"nieobsłużony błąd: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => FileOps.Log($"nieobsłużony błąd zadania: {e.Exception.GetBaseException()}");
        // "Otwórz Fototekę" in the reminder: start with the Devices window open
        // the window opens the page with the key; the server turns it into a cookie (the page then removes it from the address)
        url = url.TrimEnd('/') + "/?" + KeyParam + "=" + key;
        if (args.Contains(Reminder.OpenDevicesArg, StringComparer.OrdinalIgnoreCase)) url += "&urzadzenia=1";
        window = new MainWindow(url, id => library.Get(id) is { Video: true } v ? v.Path : null, id => library.Get(id)?.Path);
        var notices = new List<string>();
        if (addedNotice != null) notices.Add(addedNotice);
        // the window replaces the short "Zaktualizowano Fototekę do wersji …" toast of the exe's own update
        if (whatsNew.Pending) notices.Add("window.fotoWhatsNew && window.fotoWhatsNew(true)");
        if (notices.Count > 0) window.ShowWhenLoaded(string.Join(";", notices));
        var shown = window;
        updates.Found = v => shown.RunScript($"window.fotoUpdateFound && window.fotoUpdateFound({System.Text.Json.JsonSerializer.Serialize(v)})");
        updates.Restart = () => shown.Dispatcher.BeginInvoke(shown.Close);
        updates.Start();
        SaveWatch.Changed += p => shown.RunScript($"window.fotoUnsaved && window.fotoUnsaved({System.Text.Json.JsonSerializer.Serialize(p, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))})");
        SaveWatch.Start(TimeSpan.FromSeconds(15));
        using var menuCts = new CancellationTokenSource();
        SingleInstance.Listen(DataDir, folders =>
        {
            // no folders: a second start that only asks to come to the front
            var notice = folders.Count == 0 ? null : AddFromMenu(library, folders.Where(Directory.Exists).ToList());
            window.Dispatcher.BeginInvoke(() => window.BringToFront(notice));
        }, menuCts.Token);
        app.Run(window);
        menuCts.Cancel();
        Jobs.StopAll(TimeSpan.FromSeconds(5));
        library.PhotoAlbums.Flush();
        if (SaveWatch.Now != null && SaveWatch.RetryNow() is { } lost) FileOps.Log($"zamknięto z niezapisanymi zmianami: {lost.Reason} {lost.Drive}");

        web.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token).GetAwaiter().GetResult();
    }

    /// <summary>
    /// The first scan. From the folder menu: added to the list. Other folders on the command line replace the saved list;
    /// otherwise the last used folders are scanned, also when all the folders to add are on the list already (nothing
    /// is added then, so nothing else would start the scan and the window would stay empty).
    /// </summary>
    internal static string? LoadLibrary(Library library, List<string> toAdd, List<string> argRoots)
    {
        long before = library.ScanGen;
        var notice = toAdd.Count > 0 ? AddFromMenu(library, toAdd) : null;
        if (toAdd.Count == 0 && argRoots.Count > 0) library.SetRoots(argRoots);
        else if (library.Roots.Count > 0 && !library.Scanning && library.ScanGen == before) library.StartScan();
        return notice;
    }

    /// <summary>Adds folders from Explorer's menu; returns the page script that tells the user (a toast).</summary>
    static string AddFromMenu(Library library, List<string> folders)
    {
        var added = new List<string>();
        var already = new List<string>();
        foreach (var f in folders)
        {
            if (library.IsInLibrary(Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))) already.Add(f);
            else { library.AddRoot(f); added.Add(f); }
        }
        FileOps.Log($"menu folderu: dodano {added.Count}, już były {already.Count}");
        var json = System.Text.Json.JsonSerializer.Serialize(new { added, already });
        return $"window.fotoFoldersAdded && window.fotoFoldersAdded({json})";
    }

    public static WebApplication BuildServer(Library library, Func<MainWindow?> window, int? port = null, DeviceManager? devices = null, AppUpdates? updates = null, string? key = null, WhatsNew? whatsNew = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port ?? ListenPort.Preferred}");
        if (port == null) builder.WebHost.UseSockets(o => o.CreateBoundListenSocket = ListenPort.Bind);
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.Use((ctx, next) =>
        {
            ctx.Response.Headers.ContentSecurityPolicy = PagePolicy(ctx.Connection.LocalPort);
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Guard(ctx, next, key);
        });
        RequestWatch.Use(app); // hung requests → fototeka.log
        RequestWatch.Map(app);
        Api.Map(app, library, window);
        if (devices != null) Api.MapDevices(app, devices, window);

        // UI files are embedded in the exe.
        var asm = typeof(Program).Assembly;
        app.MapGet("/i18n.js", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text(I18n.Script(), "text/javascript; charset=utf-8");
        });
        // the page reloads itself after this (its texts are put in place when it loads)
        // "Kindtools Fototeka 1.0.0" at the end of Settings (Kindtools naming rule)
        app.MapGet("/api/version", () => Results.Json(new { product = AppInfo.Product, version = AppInfo.Version }));
        app.MapPost("/api/support", () => { Shell.OpenUrl(I18n.SupportUrl); return Results.Ok(); });
        app.MapPost("/api/report", () => { ReportProblem.Open(); return Results.Ok(); });
        if (updates != null) Api.MapUpdates(app, updates);
        Api.MapWhatsNew(app, whatsNew ?? new WhatsNew(AppInfo.CurrentVersion, [], ""));
        app.MapPost("/api/lang", (LangRequest req) => { I18n.Set(req.Lang ?? ""); Task.Run(() => ExplorerMenu.Sync(DataDir)); return Results.Ok(); });
        app.MapGet("/{file?}", (string? file, HttpContext ctx) =>
        {
            file = string.IsNullOrEmpty(file) ? "index.html" : file;
            var s = asm.GetManifestResourceStream("www/" + file);
            if (s == null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-cache";
            return Results.Stream(s, Mime.ForFile(Path.GetExtension(file)));
        });
        return app;
    }

    /// <summary>
    /// What the page may load and run: only the program's own script files, pictures and films from this server (also
    /// under the name localhost, see OwnPicture). A second line behind escaping: a script smuggled in, e.g. in the name
    /// of a file, would not run, and nothing can be sent to another address. Style attributes set the size of tiles.
    /// </summary>
    internal static string PagePolicy(int port) =>
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self'; font-src 'self'; "
        + $"img-src 'self' data: blob: http://localhost:{port}; media-src 'self' blob: http://localhost:{port}; "
        + "object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>
    /// The server only listens on 127.0.0.1, but any web page open in a browser on this PC could still send it
    /// requests (or reach it through DNS rebinding). So: the Host must be the loopback address, requests coming
    /// from another site are refused, and every API POST must carry a custom header — which a foreign page cannot
    /// add without a CORS preflight that this server never approves.
    /// Other programs and other users of this PC can reach 127.0.0.1 too, so with a key (a new random one on every
    /// start) every API request must also carry it: as a cookie (set when the window opens "/?k=key") or as "k" in
    /// the address (pictures, which the page loads from http://localhost:port — another site, so no cookie).
    /// </summary>
    public const string KeyParam = "k";
    public static string KeyCookie(int port) => "fk" + port;

    static async Task Guard(HttpContext ctx, Func<Task> next, string? key)
    {
        var host = ctx.Request.Host.Host;
        bool loopback = host is "127.0.0.1" or "localhost";
        var site = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
        bool foreign = (site is "cross-site" or "same-site") && !OwnPicture(ctx);
        bool api = ctx.Request.Path.StartsWithSegments("/api");
        bool missingHeader = api && HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Headers[Api.ClientHeader] != "1";
        bool keyInAddress = key != null && SameKey(ctx.Request.Query[KeyParam].ToString(), key);
        bool missingKey = key != null && api && !keyInAddress && !SameKey(ctx.Request.Cookies[KeyCookie(ctx.Connection.LocalPort)], key);
        if (!loopback || foreign || missingHeader || missingKey)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        // the window's first request: from now on the page's own requests carry the key as a cookie
        // (readable by the page's script, which adds it to the addresses of pictures)
        if (keyInAddress && !api)
            ctx.Response.Cookies.Append(KeyCookie(ctx.Connection.LocalPort), key!, new CookieOptions { Path = "/", SameSite = SameSiteMode.Strict, HttpOnly = false, IsEssential = true });
        await next();
    }

    static bool SameKey(string? given, string key) =>
        !string.IsNullOrEmpty(given) && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// The page (http://127.0.0.1:port) loads its pictures from http://localhost:port — a separate connection pool, so
    /// slow thumbnails never hold up the page's own requests. To the browser that is another site, so such a request is
    /// let through only for picture GETs whose Referer is our own page on the same port (not some other web site).
    /// </summary>
    static bool OwnPicture(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) return false;
        if (!(path.StartsWithSegments("/api/thumb") || path.StartsWithSegments("/api/bigthumb") || path.StartsWithSegments("/api/fthumb") || path.StartsWithSegments("/api/view") || path.StartsWithSegments("/api/full")
              || path.StartsWithSegments("/api/motion") || path.StartsWithSegments("/api/tile"))) return false;
        if (!Uri.TryCreate(ctx.Request.Headers.Referer.ToString(), UriKind.Absolute, out var r)) return false;
        return r.Scheme == "http" && (r.Host is "127.0.0.1" or "localhost") && r.Port == ctx.Connection.LocalPort;
    }
}

public sealed record LangRequest(string? Lang);

/// <summary>Name and version from the exe (Directory.Build.props): "Kindtools Fototeka", "1.0.0".</summary>
public static class AppInfo
{
    static readonly System.Reflection.Assembly Asm = typeof(AppInfo).Assembly;
    public static string Product => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyProductAttribute), false)
        .OfType<System.Reflection.AssemblyProductAttribute>().FirstOrDefault()?.Product ?? "Fototeka";
    public static string Version => Asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
    public static Version CurrentVersion => Asm.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
}
