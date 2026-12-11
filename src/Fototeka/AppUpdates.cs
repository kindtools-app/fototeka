using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Kindtools.Common.Updates;

namespace Fototeka;

/// <summary>Saved in updates.json in the data folder: the user's switch, the last check and a skipped version.</summary>
public sealed class UpdateSettings
{
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string? SkippedVersion { get; set; }
}

/// <summary>
/// Updates of the exe from GitHub (kindtools-app/fototeka releases), as in the other Kindtools apps
/// (Kindtools.Common.Updates): once a day an anonymous request for the latest release; a newer one is announced in the
/// page (toast, Settings → Updates) and installed only when the user clicks "Install and restart": the exe is
/// downloaded, checked (SHA-256 from the release and GitHub's digest, version resource) and swapped in, and the new
/// one starts with --updated-from. The Store build never checks (the Store updates it), and neither do test profiles.
/// </summary>
public sealed class AppUpdates : IUpdateCheckState, IDisposable
{
    public const string Repository = "fototeka";
    public const string ExeAssetName = "Fototeka.exe";

    readonly string _file;
    readonly object _lock = new();
    UpdateSettings _settings;
    readonly UpdateChecker? _checker;
    readonly HttpClient? _http;
    readonly Version _current;
    Timer? _timer;
    UpdateCheckResult? _last;
    string _phase = "idle"; // idle, checking, downloading, installing
    double _progress;
    string? _installError;
    int _busy;

    /// <summary>Called when an automatic check finds a new version (version text).</summary>
    public Action<string>? Found { get; set; }

    /// <summary>Called after the new exe has been started: the app should close now.</summary>
    public Action? Restart { get; set; }

    /// <summary>A reason not to install now (e.g. a backup is copying), or null.</summary>
    public Func<string?>? Blocked { get; set; }

    public AppUpdates(string dataDir, bool enabled, Version current, ReleaseSource? source = null, Func<CancellationToken, Task<string?>>? fetch = null)
    {
        _file = Path.Combine(dataDir, "updates.json");
        _settings = Load(_file);
        _current = current;
        Enabled = enabled;
        if (!enabled) return;
        source ??= TestSource() ?? ReleaseSource.GitHub(Repository);
        if (fetch == null)
        {
            _http = UpdateChecker.CreateHttpClient("Fototeka", current);
            var http = _http;
            fetch = ct => UpdateChecker.FetchLatestAsync(http, source, ct);
        }
        _checker = new UpdateChecker(source, fetch, this, current, ExeAssetName);
    }

    /// <summary>The exe build on the real profile (not the Store package, not a test profile).</summary>
    public bool Enabled { get; }

    public static bool ShouldEnable() =>
        !AppPackage.IsPackaged && (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA")) || TestSource() != null);

    /// <summary>Test builds only (-p:UpdateTest=true): releases from a local server named in FOTOTEKA_UPDATE_TEST_URL.</summary>
    static ReleaseSource? TestSource()
    {
#if UPDATE_TEST
        if (Environment.GetEnvironmentVariable("FOTOTEKA_UPDATE_TEST_URL") is { Length: > 0 } url)
            return ReleaseSource.LocalTest(Repository, new Uri(url));
#endif
        return null;
    }

    static UpdateSettings Load(string file)
    {
        try { if (File.Exists(file)) return JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(file)) ?? new(); }
        catch (Exception ex) { FileOps.Log($"updates.json: {ex.Message}"); }
        return new();
    }

    void Save()
    {
        try { FileOps.WriteAtomic(_file, JsonSerializer.SerializeToUtf8Bytes(_settings, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { FileOps.Log($"updates.json: {ex.Message}"); }
    }

    // ---- IUpdateCheckState
    public bool CheckForUpdates { get { lock (_lock) return _settings.CheckForUpdates; } }
    public DateTimeOffset? LastUpdateCheck { get { lock (_lock) return _settings.LastUpdateCheck; } }
    public string? SkippedVersion { get { lock (_lock) return _settings.SkippedVersion; } }
    public void MarkChecked(DateTimeOffset checkedAt) { lock (_lock) { _settings.LastUpdateCheck = checkedAt; Save(); } }
    public void Skip(string version) { lock (_lock) { _settings.SkippedVersion = version; Save(); } }

    public void SetAutomatic(bool on) { lock (_lock) { _settings.CheckForUpdates = on; Save(); } }

    /// <summary>First look a minute after start, then every hour whether a day has passed.</summary>
    public void Start()
    {
        if (_checker == null) return;
        _timer = new Timer(_ => _ = AutoCheckAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));
    }

    async Task AutoCheckAsync()
    {
        if (_checker == null || !_checker.IsDue()) return;
        var result = await CheckAsync(manual: false);
        if (result?.Update is { } u) Found?.Invoke(UpdateChecker.Format(u.Version));
    }

    /// <summary>Asks GitHub now (a manual check also shows a skipped version). Null when another step is running.</summary>
    public async Task<UpdateCheckResult?> CheckAsync(bool manual)
    {
        if (_checker == null || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null;
        try
        {
            lock (_lock) { _phase = "checking"; _installError = null; }
            var result = await _checker.CheckAsync(includeSkipped: manual);
            FileOps.Log($"aktualizacje: sprawdzenie — {result.Status}{(result.Update is { } u ? " " + UpdateChecker.Format(u.Version) : "")}");
            lock (_lock)
            {
                // an automatic check that failed or found nothing keeps a version found earlier
                if (manual || result.Status == UpdateCheckStatus.UpdateAvailable || _last?.Update == null) _last = result;
            }
            return result;
        }
        finally { lock (_lock) _phase = "idle"; Volatile.Write(ref _busy, 0); }
    }

    public void SkipFound()
    {
        lock (_lock)
        {
            if (_checker == null || _last?.Update is not { } u) return;
            _checker.Skip(u);
            _last = new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }
    }

    /// <summary>Downloads, checks and swaps in the new exe, starts it and asks the app to close. Returns an error text or null.</summary>
    public async Task<string?> InstallAsync()
    {
        UpdateInfo? update;
        lock (_lock) update = _last?.Update;
        string? refuse = _checker == null || update == null || !update.CanInstall || Environment.ProcessPath == null
            ? ErrorText(UpdateInstallError.NotAvailable) : Blocked?.Invoke();
        if (refuse != null) { lock (_lock) _installError = refuse; return refuse; }
        var exe = Environment.ProcessPath!;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null;
        try
        {
            lock (_lock) { _phase = "downloading"; _progress = 0; _installError = null; }
            using var http = UpdateInstaller.CreateHttpClient("Fototeka", _current);
            var installer = new UpdateInstaller(update!, _checker!.Source, exe, _current, AppPackage.IsPackaged, http);
            FileOps.Log($"aktualizacje: pobieranie {UpdateChecker.Format(update!.Version)}");
            var result = await installer.DownloadAndVerifyAsync(new Progress<double>(p => { lock (_lock) _progress = p; }));
            FileOps.Log($"aktualizacje: pobranie — {result}");
            if (result.Succeeded)
            {
                lock (_lock) _phase = "installing";
                result = installer.ApplyAndRestart([]);
                FileOps.Log($"aktualizacje: instalacja — {result}");
                if (result.Succeeded) { Restart?.Invoke(); return null; }
            }
            var text = ErrorText(result.Error);
            lock (_lock) _installError = text;
            return text;
        }
        catch (Exception ex)
        {
            FileOps.Log($"aktualizacje: {ex}");
            var text = ErrorText(UpdateInstallError.Apply);
            lock (_lock) _installError = text;
            return text;
        }
        finally { lock (_lock) _phase = "idle"; Volatile.Write(ref _busy, 0); }
    }

    public static string ErrorText(UpdateInstallError error) => error switch
    {
        UpdateInstallError.FolderNotWritable => T("Nie można zapisywać w folderze programu. Pobierz nową wersję ze strony wydania."),
        UpdateInstallError.Download or UpdateInstallError.Canceled => T("Pobieranie nie powiodło się. Sprawdź połączenie z internetem i spróbuj ponownie."),
        UpdateInstallError.Verification => T("Pobrany plik nie przeszedł kontroli bezpieczeństwa i został usunięty. Pobierz nową wersję ze strony wydania."),
        _ => T("Nie udało się zainstalować aktualizacji. Pobierz nową wersję ze strony wydania."),
    };

    /// <summary>What Settings → Updates shows.</summary>
    public object State()
    {
        lock (_lock)
        {
            var u = _last?.Update;
            return new
            {
                enabled = Enabled,
                auto = _settings.CheckForUpdates,
                current = UpdateChecker.Format(_current),
                phase = _phase,
                progress = (int)Math.Round(_progress * 100),
                status = _last?.Status switch
                {
                    UpdateCheckStatus.UpToDate => "uptodate",
                    UpdateCheckStatus.Failed => "failed",
                    UpdateCheckStatus.UpdateAvailable => "available",
                    _ => "none",
                },
                version = u == null ? null : UpdateChecker.Format(u.Version),
                canInstall = u?.CanInstall == true,
                page = u?.PageUrl ?? _checker?.ReleasesPage,
                error = _installError,
            };
        }
    }

    /// <summary>A link from the page may only open this app's own release pages.</summary>
    public bool IsReleasePage(string url) =>
        _checker != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && _checker.Source.IsReleasePage(u);

    /// <summary>
    /// Started by an update (--updated-from): waits until the old instance has closed, so this one gets the usual port
    /// (the page's saved view settings belong to it) and the data folder to itself. Then removes the old exe.
    /// </summary>
    public static void AfterUpdateStart(string[] args)
    {
        if (!UpdateInstaller.TryGetUpdatedFrom(args, out var from) || Environment.ProcessPath is not { } exe) return;
        var me = Environment.ProcessId;
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until)
        {
            bool other = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Any(p =>
            {
                try { return p.Id != me && string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
                finally { p.Dispose(); }
            });
            if (!other) break;
            Thread.Sleep(250);
        }
        UpdatedFrom = from;
    }

    /// <summary>The version this start was updated from (for the "updated" notice), or null.</summary>
    public static string? UpdatedFrom { get; private set; }

    /// <summary>Removes what an earlier update left (the old exe, the download folder), in the background.</summary>
    public static void CleanUpInBackground()
    {
        if (AppPackage.IsPackaged || Environment.ProcessPath is not { } exe) return;
        _ = Task.Run(async () =>
        {
            try { await UpdateInstaller.CleanUpAsync(exe); }
            catch (Exception ex) { FileOps.Log($"aktualizacje: sprzątanie po aktualizacji: {ex.Message}"); }
        });
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _http?.Dispose();
    }
}
