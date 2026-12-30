using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Fototeka;

/// <summary>
/// Borderless window: the Windows title bar is removed and the page header acts as the title bar.
/// The page asks the host (chrome.webview.postMessage) to drag, resize, minimize, maximize or close the window;
/// the host sends the window state back so the page can switch the maximize/restore icon.
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    WebView2 _web = NewWebView(); // replaced by a new one when the WebView2 browser process dies
    readonly Grid _layers = new();
    readonly Border _root = new();
    readonly string _url;
    CoreWebView2Environment? _env;
    readonly List<DateTime> _restarts = [];
    readonly EmbeddedPlayer _player;

    /// <param name="videoPath">library id → path of a video (for the built-in VLC player), null if not a video</param>
    readonly Func<int, string?> _filePath;

    /// <param name="filePath">library id → file path (dragging tiles out of the window gives Windows the files)</param>
    public MainWindow(string url, Func<int, string?>? videoPath = null, Func<int, string?>? filePath = null)
    {
        _filePath = filePath ?? (_ => null);
        _url = url;
        Title = "Fototeka";
        Icon = AppIcon.Get();
        Width = 1400;
        Height = 900;
        MinWidth = MinW;
        MinHeight = MinH;
        var place = WindowPlace.Load(Program.DataDir);
        WindowStartupLocation = place == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1c, 0x1c, 0x1c));
        _player = new EmbeddedPlayer(videoPath ?? (_ => null), js =>
        {
            try { _ = _web.CoreWebView2?.ExecuteScriptAsync(js); }
            catch (Exception ex) { FileOps.Log($"WebView2: odtwarzacz: {ex.Message}"); } // WebView2 just crashed
        });
        _player.Clicked += () => _web.Focus(); // keys (arrows, Esc) must keep going to the page
        _layers.Children.Add(_web);
        _layers.Children.Add(_player.View); // native video window above the page, at the rectangle the page reports
        _root.Child = _layers;
        Closed += (_, _) => Dispose();
        Content = _root;

        // Client area covers the whole window (no caption). The standard window style stays, so Aero Snap,
        // Win+arrows, the minimize/maximize animations and the drop shadow keep working.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0), // the page reports its edges (WebView2 covers the whole window)
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _openState = WindowState;
            FitMaximized();
            SendState();
            // back from maximized / minimized: the size to return to may come from a larger screen
            if (WindowState == WindowState.Normal) FitSoon();
        };
        LocationChanged += (_, _) => { if (!_dragging && !_fullScreen && CurrentMonitor() != _monitor) FitSoon(); }; // Win+Shift+arrow
        SizeChanged += (_, _) => FitMaximized();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(MaxInfoHook);
            HwndSource.FromHwnd(hwnd)?.AddHook(ScreenHook);
            NoTransitions(hwnd);
            // before the window is shown: as it was when it closed
            if (place != null) PlaceWindow(hwnd, place);
            FitToScreen();
            if (place is { Maximized: true })
            {
                HideUntilDrawn(hwnd);
                WindowState = WindowState.Maximized;
            }
        };
        Closing += (_, _) => SavePlace();

        Loaded += async (_, _) =>
        {
            try { await InitWeb(); }
            catch (Exception ex)
            {
                // Without WebView2 there is no header to drag: give the window its normal title bar back.
                WindowChrome.SetWindowChrome(this, null);
                MessageBox.Show(this,
                    T("Nie udało się uruchomić WebView2 ({0}).", ex.Message) + "\n" + T("Aplikacja otworzy się w domyślnej przeglądarce; zamknij to okno, aby ją wyłączyć."),
                    "Fototeka", MessageBoxButton.OK, MessageBoxImage.Warning);
                Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
            }
        };
    }

    static WebView2 NewWebView() => new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1c, 0x1c, 0x1c) };

    /// <summary>Starts WebView2 in the current control and opens our page (throws when WebView2 cannot start).</summary>
    async Task InitWeb()
    {
        _env ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataDir, "WebView2"));
        await _web.EnsureCoreWebView2Async(_env);
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.IsStatusBarEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsZoomControlEnabled = false;
        // F12 only on test profiles (the smoke test drives the page through its debugging port)
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("FOTOTEKA_DATA") != null;
        // the window shows our own page only: any other address (a link, a redirect) is not opened in it
        var own = new Uri(_url).GetLeftPart(UriPartial.Authority);
        bool Own(string? u) => u != null && (u == own || u.StartsWith(own + "/", StringComparison.OrdinalIgnoreCase));
        core.NavigationStarting += (_, e) => { if (!Own(e.Uri)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => { if (!Own(e.Uri) && e.Uri != "about:blank") e.Cancel = true; };
        // External links (map attribution etc.) open in the default browser.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            // only web links (map attribution etc.): never hand other schemes / file paths to the shell
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var link) && (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp))
                Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true });
        };
        core.DocumentTitleChanged += (_, _) => Title = core.DocumentTitle;
        // window commands only from our own page
        core.WebMessageReceived += (_, e) => { if (Own(e.Source)) OnPageMessage(e.TryGetWebMessageAsString()); };
        // a reloaded page (WebView2 crash) has no slideshow running: no full screen either
        core.NavigationCompleted += (_, _) => { SetFullScreen(false); SendState(); RunPending(); };
        core.ProcessFailed += OnProcessFailed;
        _web.Source = new Uri(_url);
    }

    // ------------------------------------------------------------------ WebView2 process crashes

    /// <summary>
    /// A WebView2 process died (e.g. Windows ran out of memory): without this the window kept showing the last picture
    /// and reacted to nothing. The page's process → reload the page; the browser process → a new WebView2 control.
    /// </summary>
    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        FileOps.Log($"WebView2: proces przestał działać: {kind}, powód {e.Reason}, kod {e.ExitCode}");
        var step = Recovery(kind);
        if (step == RecoveryStep.None) return;
        // several times in a short while will not get better: stop trying (the window can still be closed)
        var now = DateTime.UtcNow;
        _restarts.RemoveAll(t => now - t > TimeSpan.FromMinutes(2));
        if (_restarts.Count >= 3)
        {
            FileOps.Log("WebView2: 3 awarie w 2 minuty — bez kolejnej próby");
            Dispatcher.BeginInvoke(ShowDead);
            return;
        }
        _restarts.Add(now);
        // after the event handler returns (WebView2 must not be torn down inside its own event)
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (step == RecoveryStep.Reload) { _web.Reload(); FileOps.Log("WebView2: strona wczytana ponownie"); return; }
                await RecreateWeb();
                FileOps.Log("WebView2: uruchomiony ponownie");
            }
            catch (Exception ex) { FileOps.Log($"WebView2: ponowne uruchomienie nie powiodło się: {ex}"); ShowDead(); }
        });
    }

    UIElement? _dead;

    /// <summary>
    /// The page can't be brought back: a message drawn by the window itself (there is no page to draw it) with "start
    /// again" and "close", instead of a picture that reacts to nothing. The header went with the page, so this also has
    /// the window's own buttons and can be dragged by its top.
    /// </summary>
    void ShowDead()
    {
        if (_dead != null) return;
        SetFullScreen(false);
        _player.Command("stop");
        _player.Command("hide");
        _layers.Children.Remove(_web); // a native window: it would cover the message
        _dead = DeadPanel(async () =>
        {
            FileOps.Log("WebView2: ponowne uruchomienie na życzenie");
            _layers.Children.Remove(_dead);
            _dead = null;
            _restarts.Clear();
            try { await RecreateWeb(); }
            catch (Exception ex) { FileOps.Log($"WebView2: ponowne uruchomienie nie powiodło się: {ex}"); ShowDead(); }
        });
        _layers.Children.Add(_dead);
    }

    UIElement DeadPanel(Action restart)
    {
        static System.Windows.Media.Brush Color(byte v) => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(v, v, v));
        System.Windows.Controls.Button Button(string text, bool primary, Action click)
        {
            var b = new System.Windows.Controls.Button
            {
                Content = text, Padding = new Thickness(20, 9, 20, 9), Margin = new Thickness(5), FontSize = 14,
                Foreground = System.Windows.Media.Brushes.White, IsDefault = primary, BorderBrush = Color(0x66),
                Background = primary ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x60, 0xc0)) : Color(0x33),
            };
            b.Click += (_, _) => click();
            return b;
        }
        System.Windows.Controls.Button Caption(string glyph, string name, Action click)
        {
            var b = Button(glyph, false, click);
            (b.FontFamily, b.FontSize, b.Padding, b.Margin) = (new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), 10, new Thickness(17, 10, 17, 10), new Thickness(0));
            (b.Background, b.BorderThickness) = (System.Windows.Media.Brushes.Transparent, new Thickness(0));
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            return b;
        }
        var text = new StackPanel { MaxWidth = 480, Margin = new Thickness(20, 0, 20, 60), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = T("Okno Fototeki przestało działać"), FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Color(0xee), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = T("Zdjęcia i Twoje ustawienia są bezpieczne. Zawiódł składnik Windows, który rysuje okno (WebView2), najczęściej z braku pamięci. Zamknij kilka innych programów i spróbuj ponownie."),
            FontSize = 14, LineHeight = 22, Foreground = Color(0xcc), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 18),
        });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(Button(T("Uruchom ponownie"), true, restart));
        buttons.Children.Add(Button(T("Zamknij Fototekę"), false, Close));
        text.Children.Add(buttons);

        var bar = new DockPanel { Height = 40, VerticalAlignment = VerticalAlignment.Top, Background = System.Windows.Media.Brushes.Transparent, LastChildFill = false };
        foreach (var b in new[]
        {
            Caption("\uE8BB", T("Zamknij"), Close),
            Caption("\uE922", T("Maksymalizuj"), () => OnPageMessage("max")),
            Caption("\uE921", T("Minimalizuj"), () => OnPageMessage("min")),
        }) { DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        bar.MouseLeftButtonDown += (_, _) => OnPageMessage("drag");

        var panel = new Grid { Background = Color(0x1c) };
        panel.Children.Add(text);
        panel.Children.Add(bar);
        return panel;
    }

    public enum RecoveryStep { None, Reload, Recreate }

    /// <summary>What to do after a WebView2 process failure (GPU and helper processes are restarted by WebView2 itself).</summary>
    public static RecoveryStep Recovery(CoreWebView2ProcessFailedKind kind) => kind switch
    {
        CoreWebView2ProcessFailedKind.BrowserProcessExited => RecoveryStep.Recreate,
        CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive => RecoveryStep.Reload,
        _ => RecoveryStep.None,
    };

    async Task RecreateWeb()
    {
        var old = _web;
        _web = NewWebView();
        _layers.Children.Remove(old);
        _layers.Children.Insert(0, _web); // under the video window, as at the start
        try { old.Dispose(); } catch (Exception ex) { FileOps.Log($"WebView2: zamykanie starego: {ex.Message}"); }
        try { await InitWeb(); }
        catch (Exception ex)
        {
            // the old environment may be unusable too: one more try with a fresh one
            FileOps.Log($"WebView2: pierwsza próba nieudana ({ex.Message}), nowe środowisko");
            _env = null;
            await InitWeb();
        }
    }

    // ------------------------------------------------------------------ folders from Explorer's menu

    string? _pendingScript;

    /// <summary>The page's WebView2, or null when there is none now: not started yet, or its process has died (asking
    /// the control for it then throws).</summary>
    CoreWebView2? Core { get { try { return _web.CoreWebView2; } catch (Exception) { return null; } } }

    /// <summary>A script for the page once it has loaded (the toast about a folder added at start).</summary>
    public void ShowWhenLoaded(string script) => _pendingScript = script;

    void RunPending()
    {
        if (_pendingScript is not { } js || Core == null) return;
        _pendingScript = null;
        try { _ = _web.CoreWebView2.ExecuteScriptAsync(js); } catch (Exception ex) { FileOps.Log($"WebView2: {ex.Message}"); }
    }

    /// <summary>Runs a script in the page now, from any thread (the update notice).</summary>
    public void RunScript(string script) => Dispatcher.BeginInvoke(() =>
    {
        if (Core == null) return;
        try { _ = _web.CoreWebView2.ExecuteScriptAsync(script); } catch (Exception ex) { FileOps.Log($"WebView2: {ex.Message}"); }
    });

    /// <summary>A folder came from Explorer's menu while Fototeka runs: the window comes to the front and the page says so.</summary>
    public void BringToFront(string? script)
    {
        if (WindowState == WindowState.Minimized) WindowState = _openState;
        Show();
        Activate();
        Topmost = true; Topmost = false; // to the front also when Windows would only flash the taskbar button
        _web.Focus();
        if (script != null) _pendingScript = script;
        RunPending();
    }

    // ------------------------------------------------------------------ window commands from the page

    const int WM_NCLBUTTONDOWN = 0xA1;
    const int HTCAPTION = 2;

    void OnPageMessage(string? msg)
    {
        switch (msg)
        {
            case "drag": NcMouseDown(HTCAPTION); break;
            case "min": WindowState = WindowState.Minimized; break;
            case "max": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
            case "close": Close(); break;
            // the slideshow (slideshow.js): the window over the whole monitor while it runs
            case "full:1": SetFullScreen(true); break;
            case "full:0": SetFullScreen(false); break;
            default:
                if (msg != null && msg.StartsWith("vlc:", StringComparison.Ordinal)) { _player.Command(msg[4..]); break; }
                // after the message handler returns: the drag loop must not run inside a WebView2 event
                if (msg != null && msg.StartsWith("files:", StringComparison.Ordinal)) { var ids = msg[6..]; Dispatcher.BeginInvoke(() => DragFiles(ids)); break; }
                // "resize:<hit-test code>" HTLEFT(10) … HTBOTTOMRIGHT(17)
                if (msg != null && msg.StartsWith("resize:", StringComparison.Ordinal) && int.TryParse(msg.AsSpan(7), out int ht) && ht is >= 10 and <= 17
                    && WindowState == WindowState.Normal)
                    NcMouseDown(ht);
                break;
        }
    }

    /// <summary>
    /// A tile dragged out of the window: a real Windows file drag with the original files (the page's own drag would
    /// only give the thumbnail picture). Copy only: Explorer would otherwise move files dropped on the same drive.
    /// </summary>
    void DragFiles(string idList)
    {
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0) return; // button already released: no drag
        var paths = idList.Split(',')
            .Select(s => int.TryParse(s, out var id) ? _filePath(id) : null)
            .Where(p => p != null && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0) return;
        try { DragDrop.DoDragDrop(this, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy); }
        catch (Exception ex) { FileOps.Log($"przeciąganie plików: {ex.Message}"); }
    }

    /// <summary>Hands the pressed mouse button to Windows as if it were on the title bar / a border: native move and resize loop.</summary>
    void NcMouseDown(int hitTest)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || (GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0) return; // button already released
        ReleaseCapture();
        if (hitTest == HTCAPTION) SendMessage(hwnd, WM_NCLBUTTONDOWN, hitTest, IntPtr.Zero);
        // resizing: start the system size loop directly (WMSZ_LEFT=1 … WMSZ_BOTTOMRIGHT=8 = HTLEFT-9 … HTBOTTOMRIGHT-9)
        else SendMessage(hwnd, WM_SYSCOMMAND, SC_SIZE + (hitTest - 9), IntPtr.Zero);
    }

    const int WM_SYSCOMMAND = 0x112;
    const int SC_SIZE = 0xF000;

    bool _fullScreen;
    WindowState _fullPrevState;
    Rect _fullPrevBounds;

    /// <summary>
    /// Full screen = a normal (not maximized) window over the whole monitor, taskbar included: maximized, the
    /// WM_NCCALCSIZE hook would keep it to the work area. Leaving it gives back the window's earlier state and place.
    /// </summary>
    void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (on)
        {
            _fullPrevState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _fullPrevBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return;
            _fullScreen = true;
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            var m = mi.rcMonitor;
            SetWindowPos(hwnd, IntPtr.Zero, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
        }
        else
        {
            _fullScreen = false;
            if (!_fullPrevBounds.IsEmpty)
            {
                Left = _fullPrevBounds.Left; Top = _fullPrevBounds.Top;
                Width = _fullPrevBounds.Width; Height = _fullPrevBounds.Height;
            }
            if (_fullPrevState == WindowState.Maximized) WindowState = WindowState.Maximized;
            else FitSoon(); // the screen may have changed during the slideshow
        }
    }

    // ------------------------------------------------------------------ the same place on the next start

    WindowState _openState; // the last state that was not minimized

    void PlaceWindow(IntPtr hwnd, WindowPlace saved)
    {
        var s = saved.Rect;
        var r = new RECT { Left = s.Left, Top = s.Top, Right = s.Right, Bottom = s.Bottom };
        // the screen it was on, or the nearest one there is now
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromRect(ref r, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return;
        var p = WindowFit.Inside(saved, new ScreenRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
            System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX, MinW, MinH);
        SetWindowPos(hwnd, IntPtr.Zero, p.Left, p.Top, p.Width, p.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    void SavePlace()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        ScreenRect rect;
        if (!_fullScreen && WindowState == WindowState.Normal)
        {
            if (!GetWindowRect(hwnd, out var r)) return;
            rect = new ScreenRect(r.Left, r.Top, r.Right, r.Bottom);
        }
        else
        {
            var b = _fullScreen ? _fullPrevBounds : RestoreBounds; // units, not pixels
            if (b.IsEmpty) return;
            rect = new ScreenRect((int)Math.Round(b.Left * dpi.DpiScaleX), (int)Math.Round(b.Top * dpi.DpiScaleY),
                (int)Math.Round(b.Right * dpi.DpiScaleX), (int)Math.Round(b.Bottom * dpi.DpiScaleY));
        }
        new WindowPlace((_fullScreen ? _fullPrevState : _openState) == WindowState.Maximized, rect, dpi.DpiScaleX).Save(Program.DataDir);
    }

    // ------------------------------------------------------------------ never larger than the screen

    const double MinW = 900, MinH = 520;
    const int WM_DISPLAYCHANGE = 0x7E, WM_SIZING = 0x214, WM_ENTERSIZEMOVE = 0x231, WM_EXITSIZEMOVE = 0x232;
    const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    IntPtr _monitor;                 // the screen the window was last fitted to
    bool _dragging, _sized, _fitAfterDrag;
    System.Windows.Threading.DispatcherTimer? _fitTimer;

    IntPtr CurrentMonitor() => MonitorFromWindow(new WindowInteropHelper(this).Handle, 2 /* MONITOR_DEFAULTTONEAREST */);

    /// <summary>
    /// Another screen under the window: a resolution, scale or monitor change, or a drag to the other monitor. While
    /// the button is held nothing changes size; pulling the window's edge over two monitors is the user's own choice.
    /// </summary>
    IntPtr ScreenHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_DISPLAYCHANGE: FitSoon(); break;
            case WM_ENTERSIZEMOVE: _dragging = true; _sized = false; break;
            case WM_SIZING: _sized = true; break;
            case WM_EXITSIZEMOVE:
                _dragging = false;
                if (_fitAfterDrag || !_sized && CurrentMonitor() != _monitor) FitSoon();
                else _monitor = CurrentMonitor();
                _fitAfterDrag = false;
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>A moment later: Windows first moves the windows itself, and one change comes as several messages.</summary>
    void FitSoon()
    {
        if (_dragging) { _fitAfterDrag = true; return; }
        if (_fitTimer == null)
        {
            _fitTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
            _fitTimer.Tick += (_, _) => { _fitTimer.Stop(); if (_dragging) _fitAfterDrag = true; else FitToScreen(); };
        }
        _fitTimer.Stop();
        _fitTimer.Start();
    }

    void FitToScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || WindowState != WindowState.Normal) return;
        var mon = CurrentMonitor();
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return;
        _monitor = mon;
        if (_fullScreen)
        {
            var m = mi.rcMonitor; // the slideshow covers the whole screen, also after its resolution changed
            SetWindowPos(hwnd, IntPtr.Zero, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_NOZORDER | SWP_NOACTIVATE);
            return;
        }
        var work = new ScreenRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
        // the smallest allowed size must fit too (720p at 150 % has 853 units)
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        MinWidth = Math.Min(MinW, work.Width / dpi.DpiScaleX);
        MinHeight = Math.Min(MinH, work.Height / dpi.DpiScaleY);
        if (!GetWindowRect(hwnd, out var r)) return;
        if (WindowFit.Fit(new ScreenRect(r.Left, r.Top, r.Right, r.Bottom), work) is { } f)
            SetWindowPos(hwnd, IntPtr.Zero, f.Left, f.Top, f.Width, f.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    const uint SWP_NOOWNERZORDER = 0x200, SWP_FRAMECHANGED = 0x20;

    void SendState()
    {
        if (Core == null) return;
        bool max = WindowState == WindowState.Maximized;
        // after a WebView2 crash the call itself throws: that must not take the window down
        try { _ = _web.CoreWebView2.ExecuteScriptAsync($"window.fotoWinState && window.fotoWinState({(max ? "true" : "false")})"); }
        catch (Exception ex) { FileOps.Log($"WebView2: stan okna: {ex.Message}"); }
    }

    /// <summary>
    /// No DWM animation on maximize / restore for this window: the animation showed the page's picture stretched
    /// before WebView2 had drawn it in the new size (the flicker, fototeka#5); the window now jumps to its new size.
    /// </summary>
    static void NoTransitions(IntPtr hwnd)
    {
        try
        {
            int on = 1;
            int hr = DwmSetWindowAttribute(hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
        catch (Exception ex) { FileOps.LogQuiet("Okno: animacje DWM", ex); }
    }

    /// <summary>
    /// A window that starts maximized gets its size only while it is shown, so for a moment Windows showed it white,
    /// before the first drawing in that size. It stays cloaked (there, but not on the screen) until it is drawn.
    /// </summary>
    void HideUntilDrawn(IntPtr hwnd)
    {
        if (!Cloak(hwnd, true)) return;
        var limit = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // never stays hidden
        void Show()
        {
            limit.Stop();
            PaintDark(hwnd); // WPF's first picture may still be on its way: 1 start in 5 was white for 50 ms
            Cloak(hwnd, false);
        }
        limit.Tick += (_, _) => Show();
        limit.Start();
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(Show, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>The whole window in the color of its background, at once (WPF draws on a thread of its own).</summary>
    static void PaintDark(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var r)) return;
        var dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) return;
        var brush = CreateSolidBrush(0x1c1c1c);
        FillRect(dc, ref r, brush);
        DeleteObject(brush);
        ReleaseDC(hwnd, dc);
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    static bool Cloak(IntPtr hwnd, bool on)
    {
        try
        {
            int v = on ? 1 : 0;
            return DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref v, sizeof(int)) == 0;
        }
        catch (Exception ex) { FileOps.LogQuiet("Okno: ukrycie do narysowania", ex); return false; }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    const int WM_NCCALCSIZE = 0x83;

    /// <summary>
    /// Maximized: the client area (WebView2) = exactly the work area of the monitor. Windows places a maximized window
    /// larger than the screen by its invisible resize frame (it overrides WM_GETMINMAXINFO for that), and WindowChrome
    /// makes the whole window the client area, so the page was first laid out over the frame, cut off at the edges, and
    /// only then padded in by FitMaximized (the jerk on maximize / restore). Here the frame is left out of the client
    /// area before the first layout. Not maximized: WindowChrome handles the message as before.
    /// </summary>
    IntPtr MaxInfoHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_NCCALCSIZE || wParam == IntPtr.Zero || !IsZoomed(hwnd)) return IntPtr.Zero;
        var p = Marshal.PtrToStructure<RECT>(lParam); // NCCALCSIZE_PARAMS.rgrc[0]: the proposed window rectangle
        var mon = MonitorFromRect(ref p, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return IntPtr.Zero;
        var w = mi.rcWork;
        var m = mi.rcMonitor;
        // an auto-hide taskbar leaves the work area = the whole monitor: keep 1 px free, or the taskbar can't be shown
        bool full = w.Bottom == m.Bottom && w.Top == m.Top && w.Left == m.Left && w.Right == m.Right;
        var c = new RECT
        {
            Left = Math.Max(p.Left, w.Left), Top = Math.Max(p.Top, w.Top),
            Right = Math.Min(p.Right, w.Right), Bottom = Math.Min(p.Bottom, full ? w.Bottom - 1 : w.Bottom),
        };
        if (c.Right <= c.Left || c.Bottom <= c.Top) return IntPtr.Zero;
        Marshal.StructureToPtr(c, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }
    /// <summary>
    /// A maximized window without a caption still has its (invisible) resize frame outside the screen,
    /// so the content would be cut off at the edges: pad it by exactly the part that sticks out.
    /// </summary>
    void FitMaximized()
    {
        if (WindowState != WindowState.Maximized) { _root.Padding = new Thickness(0); return; }
        var hwnd = new WindowInteropHelper(this).Handle;
        // the client area in screen pixels: the whole window under WindowChrome, the work area after WM_NCCALCSIZE above
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var cr)) return;
        var o = new POINT();
        if (!ClientToScreen(hwnd, ref o)) return;
        var r = new RECT { Left = o.X, Top = o.Y, Right = o.X + cr.Right, Bottom = o.Y + cr.Bottom };
        var mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var w = mi.rcWork;
        _root.Padding = new Thickness(
            Math.Max(0, w.Left - r.Left) / dpi.DpiScaleX,
            Math.Max(0, w.Top - r.Top) / dpi.DpiScaleY,
            Math.Max(0, r.Right - w.Right) / dpi.DpiScaleX,
            Math.Max(0, r.Bottom - w.Bottom) / dpi.DpiScaleY);
    }

    /// <summary>Folder picker with multi-select (Ctrl/Shift+click several folders).</summary>
    public string[] PickFolders(string? initial, bool multi = true)
    {
        var d = new Microsoft.Win32.OpenFolderDialog
        {
            Title = multi ? T("Dodaj foldery ze zdjęciami (Ctrl+klik = kilka)") : T("Wybierz folder docelowy"),
            Multiselect = multi,
        };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) d.InitialDirectory = Path.GetDirectoryName(initial) ?? initial;
        return d.ShowDialog(this) == true ? d.FolderNames : [];
    }

    // ------------------------------------------------------------------ Win32

    const int VK_LBUTTON = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    /// <summary>Runs when the window is closed.</summary>
    public void Dispose()
    {
        _fitTimer?.Stop();
        _player.Dispose();
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
}
