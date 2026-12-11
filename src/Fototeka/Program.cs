using System.Net;
using System.Net.Sockets;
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
    const int PreferredPort = 47815;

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

        // "Dodaj do Fototeki" in Explorer: a running Fototeka takes the folder and comes to the front; this start ends here
        var toAdd = ExplorerMenu.FoldersToAdd(args).Where(Directory.Exists).ToList();
        if (toAdd.Count > 0 && ExplorerMenu.SendToRunning(DataDir, toAdd)) return;

        // first start with the portable folder: bring the old data over (copied, the old folder stays)
        bool portable = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA"))
                        && !DataDir.Equals(DataLocation.LegacyDir, StringComparison.OrdinalIgnoreCase);
        if (portable) FileOps.LogDir = DataDir; // the copy's progress goes to the new log
        try { if (portable) _ = DataLocation.Migrate(DataLocation.LegacyDir, DataDir); } // thumbnails go on in the background
        catch (Exception ex) { FileOps.Log($"przenoszenie danych nie powiodło się: {ex}"); }
        Directory.CreateDirectory(DataDir);
        FileOps.LogDir = DataDir;
        I18n.Init(DataDir);
        FileOps.Log($"start: {Environment.ProcessPath} (zbudowano {File.GetLastWriteTime(Environment.ProcessPath ?? ""):yyyy-MM-dd HH:mm}), dane: {DataDir}");
        // VLC frame grabs go to the data folder's own temp folder, not %TEMP% on (a nearly full) C:
        VideoFrame.TempRoot = Path.Combine(DataDir, "temp");
        Task.Run(VideoFrame.CleanTemp);
        var library = new Library(DataDir);
        MainWindow? window = null;
        AppUpdates.CleanUpInBackground();
        using var updates = new AppUpdates(DataDir, AppUpdates.ShouldEnable(), AppInfo.CurrentVersion);
        if (AppUpdates.UpdatedFrom != null) FileOps.Log($"aktualizacje: uruchomiono po aktualizacji z {AppUpdates.UpdatedFrom}");

        // Automatic backups from phones / cards / cameras when they are plugged in.
        using var devices = new DeviceManager(DataDir, new WindowsDeviceProvider(), library);
        devices.Start();
        // backup reminder in the Task Scheduler (real profile only); kept in step when its settings change
        Reminder.SyncTaskInBackground(DataDir);
        devices.ReminderChanged = () => Reminder.SyncTaskInBackground(DataDir);
        // "Dodaj do Fototeki" in the folder menu: written again with this exe's path and language (real profile only)
        Task.Run(() => ExplorerMenu.Sync(DataDir));

        updates.Blocked = () => devices.AnyRunning ? T("Poczekaj na koniec kopiowania z urządzenia, potem zainstaluj aktualizację.") : null;
        var web = BuildServer(library, () => window, devices: devices, updates: updates);
        web.StartAsync().GetAwaiter().GetResult();
        var url = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        library.ScanFinished += () => library.Ai?.OnScanFinished(); // AI search in use: index new photos now (else when idle)

        // From the folder menu: added to the list. Other folders on the command line replace the saved list; otherwise
        // rescan the last used folders.
        var argRoots = args.Where(Directory.Exists).ToList();
        string? addedNotice = null;
        if (toAdd.Count > 0) addedNotice = AddFromMenu(library, toAdd);
        else if (argRoots.Count > 0) library.SetRoots(argRoots);
        else if (library.Roots.Count > 0) library.StartScan();

        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        // a crash leaves its cause in fototeka.log (Windows' own log only says "unhandled .NET exception")
        app.DispatcherUnhandledException += (_, e) => FileOps.Log($"błąd w oknie: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => FileOps.Log($"nieobsłużony błąd: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => FileOps.Log($"nieobsłużony błąd zadania: {e.Exception.GetBaseException()}");
        // "Otwórz Fototekę" in the reminder: start with the Devices window open
        if (args.Contains(Reminder.OpenDevicesArg, StringComparer.OrdinalIgnoreCase)) url = url.TrimEnd('/') + "/?urzadzenia=1";
        window = new MainWindow(url, id => library.Get(id) is { Video: true } v ? v.Path : null, id => library.Get(id)?.Path);
        var notices = new List<string>();
        if (addedNotice != null) notices.Add(addedNotice);
        if (AppUpdates.UpdatedFrom != null) notices.Add($"window.fotoUpdated && window.fotoUpdated({System.Text.Json.JsonSerializer.Serialize(AppInfo.Version)})");
        if (notices.Count > 0) window.ShowWhenLoaded(string.Join(";", notices));
        var shown = window;
        updates.Found = v => shown.RunScript($"window.fotoUpdateFound && window.fotoUpdateFound({System.Text.Json.JsonSerializer.Serialize(v)})");
        updates.Restart = () => shown.Dispatcher.BeginInvoke(shown.Close);
        updates.Start();
        using var menuCts = new CancellationTokenSource();
        ExplorerMenu.Listen(DataDir, folders =>
        {
            var notice = AddFromMenu(library, folders.Where(Directory.Exists).ToList());
            window.Dispatcher.BeginInvoke(() => window.BringToFront(notice));
        }, menuCts.Token);
        app.Run(window);
        menuCts.Cancel();

        web.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token).GetAwaiter().GetResult();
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

    /// <summary>A fixed port keeps the WebView's localStorage (view settings) between runs; falls back to any free port.</summary>
    static int PickPort()
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, PreferredPort);
            l.Start();
            l.Stop();
            return PreferredPort;
        }
        catch { return 0; }
    }

    public static WebApplication BuildServer(Library library, Func<MainWindow?> window, int? port = null, DeviceManager? devices = null, AppUpdates? updates = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port ?? PickPort()}");
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.Use(Guard);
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
        if (updates != null) Api.MapUpdates(app, updates);
        app.MapPost("/api/lang", (LangRequest req) => { I18n.Set(req.Lang ?? ""); Task.Run(() => ExplorerMenu.Sync(DataDir)); return Results.Ok(); });
        // "Dodaj do Fototeki" in Explorer's folder menu: on / off (Settings)
        app.MapGet("/api/explorer-menu", () => Results.Json(new { enabled = ExplorerMenu.Enabled(DataDir) }));
        app.MapPost("/api/explorer-menu", (MenuRequest req) => { ExplorerMenu.SetEnabled(DataDir, req.Enabled); return Results.Ok(); });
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
    /// The server only listens on 127.0.0.1, but any web page open in a browser on this PC could still send it
    /// requests (or reach it through DNS rebinding). So: the Host must be the loopback address, requests coming
    /// from another site are refused, and every API POST must carry a custom header — which a foreign page cannot
    /// add without a CORS preflight that this server never approves.
    /// </summary>
    static async Task Guard(HttpContext ctx, Func<Task> next)
    {
        var host = ctx.Request.Host.Host;
        bool loopback = host is "127.0.0.1" or "localhost";
        var site = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
        bool foreign = (site is "cross-site" or "same-site") && !OwnPicture(ctx);
        bool api = ctx.Request.Path.StartsWithSegments("/api");
        bool missingHeader = api && HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Headers[Api.ClientHeader] != "1";
        if (!loopback || foreign || missingHeader)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next();
    }

    /// <summary>
    /// The page (http://127.0.0.1:port) loads its pictures from http://localhost:port — a separate connection pool, so
    /// slow thumbnails never hold up the page's own requests. To the browser that is another site, so such a request is
    /// let through only for picture GETs whose Referer is our own page on the same port (not some other web site).
    /// </summary>
    static bool OwnPicture(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) return false;
        if (!(path.StartsWithSegments("/api/thumb") || path.StartsWithSegments("/api/fthumb") || path.StartsWithSegments("/api/view")
              || path.StartsWithSegments("/api/motion") || path.StartsWithSegments("/api/tile"))) return false;
        if (!Uri.TryCreate(ctx.Request.Headers.Referer.ToString(), UriKind.Absolute, out var r)) return false;
        return r.Scheme == "http" && (r.Host is "127.0.0.1" or "localhost") && r.Port == ctx.Connection.LocalPort;
    }
}

public sealed record LangRequest(string? Lang);
public sealed record MenuRequest(bool Enabled);

/// <summary>Name and version from the exe (Directory.Build.props): "Kindtools Fototeka", "1.0.0".</summary>
public static class AppInfo
{
    static readonly System.Reflection.Assembly Asm = typeof(AppInfo).Assembly;
    public static string Product => Asm.GetCustomAttributes(typeof(System.Reflection.AssemblyProductAttribute), false)
        .OfType<System.Reflection.AssemblyProductAttribute>().FirstOrDefault()?.Product ?? "Fototeka";
    public static string Version => Asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
    public static Version CurrentVersion => Asm.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
}
