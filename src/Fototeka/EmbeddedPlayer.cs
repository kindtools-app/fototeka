using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LibVLCSharp.Shared;

namespace Fototeka;

/// <summary>
/// Video player inside the window, using the installed VLC (libvlc): plays HEVC and everything else VLC
/// can, without Windows codecs. The picture is a native child window laid over the WebView2 at the
/// rectangle the page reports; the controls stay in the page (lightbox.js), which drives the player with
/// "vlc:…" messages and gets its state back through window.fotoVlc({...}).
/// </summary>
public sealed class EmbeddedPlayer : IDisposable
{
    readonly VideoSurface _surface = new();
    readonly Func<int, string?> _resolve;
    readonly Action<string> _send;     // runs a script in the page
    LibVLC? _vlc;
    MediaPlayer? _player;
    bool _failed;
    long _lastSent;                     // command thread only
    int _token = -1;                    // which play request the events belong to (command thread only)

    public FrameworkElement View => _surface;

    /// <summary>The picture was clicked (the host gives the keyboard back to the page).</summary>
    public event Action? Clicked;

    /// <param name="resolve">library id → video file path (only library videos can be played)</param>
    public EmbeddedPlayer(Func<int, string?> resolve, Action<string> send)
    {
        _resolve = resolve;
        _send = send;
        _surface.Visibility = Visibility.Collapsed;
        _surface.HorizontalAlignment = HorizontalAlignment.Left;
        _surface.VerticalAlignment = VerticalAlignment.Top;
        _surface.Clicked += () => { Command("toggle"); Clicked?.Invoke(); };
    }

    /// <summary>The libvlc folder: an installed 64-bit VLC (all its formats), else the VLC built into the program
    /// (unpacked on first use). FOTOTEKA_VLC=bundled always takes the built-in one (tests).</summary>
    public static string? VlcDir() => ForceBundled ? BundledVlc.Dir() : InstalledVlcDir() ?? BundledVlc.Dir();

    /// <summary>Can videos go through libvlc, without unpacking anything yet?</summary>
    public static bool VlcAvailable() => BundledVlc.Available || !ForceBundled && InstalledVlcDir() != null;

    static bool ForceBundled => Environment.GetEnvironmentVariable("FOTOTEKA_VLC") == "bundled";

    /// <summary>Is a 64-bit VLC installed (libvlc must match the app's bitness)?</summary>
    static string? InstalledVlcDir()
    {
        var exe = Shell.FindVlc();
        var dir = exe == null ? null : Path.GetDirectoryName(exe);
        if (dir == null || !File.Exists(Path.Combine(dir, "libvlc.dll"))) return null;
        return Is64Bit(Path.Combine(dir, "libvlc.dll")) ? dir : null;
    }

    static bool Is64Bit(string dll)
    {
        try
        {
            using var f = File.OpenRead(dll);
            using var r = new BinaryReader(f);
            f.Seek(0x3C, SeekOrigin.Begin);
            f.Seek(r.ReadInt32() + 4, SeekOrigin.Begin);
            return r.ReadUInt16() == 0x8664; // IMAGE_FILE_MACHINE_AMD64
        }
        catch { return false; }
    }

    bool Ensure()
    {
        if (_player != null) return true;
        if (_failed) return false;
        try
        {
            if (!VlcCore.Initialize()) throw new InvalidOperationException("brak 64-bitowego VLC");
            _vlc = new LibVLC("--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet");
            _player = new MediaPlayer(_vlc) { EnableHardwareDecoding = true, EnableMouseInput = false, EnableKeyInput = false };
            if (_surface.Handle == IntPtr.Zero)
            {
                // WPF creates the native window only once the element takes part in layout
                _surface.Width = _surface.Height = 1;
                _surface.Visibility = Visibility.Visible;
                _surface.UpdateLayout();
            }
            if (_surface.Handle == IntPtr.Zero) throw new InvalidOperationException("brak okna wideo");
            _player.Hwnd = _surface.Handle;
            // libvlc raises events on its own threads and must not be called back from there: hand them to our queue
            _player.TimeChanged += (_, _) => Q(() => State(throttle: true));
            _player.LengthChanged += (_, _) => Q(() => State());
            _player.Playing += (_, _) => Q(() => State());
            _player.Paused += (_, _) => Q(() => State());
            _player.EndReached += (_, _) => Q(() => State(ended: true));
            _player.EncounteredError += (_, _) => Ui(() => { Hide(); _send("window.fotoVlc && window.fotoVlc({error:true})"); });
            _worker = new Thread(Work) { IsBackground = true, Name = "vlc-commands" };
            _worker.Start();
            return true;
        }
        catch (Exception ex)
        {
            _failed = true;
            _send("window.fotoVlc && window.fotoVlc({error:true,init:true,msg:" + System.Text.Json.JsonSerializer.Serialize(ex.Message) + "})");
            return false;
        }
    }

    // All libvlc calls run one after another on this thread, in the order they were asked for: a slow Stop
    // (the decoder shutting down) can neither block the window nor overtake the Play of the next video.
    readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = new();
    Thread? _worker;

    void Q(Action a) { if (!_queue.IsAddingCompleted) try { _queue.Add(a); } catch (InvalidOperationException) { } }

    void Work()
    {
        foreach (var a in _queue.GetConsumingEnumerable())
            try { a(); } catch { /* a failed command must not stop the player thread */ }
    }

    void Ui(Action a) => _surface.Dispatcher.BeginInvoke(a);

    // runs on the command thread
    void State(bool throttle = false, bool ended = false)
    {
        var now = Environment.TickCount64;
        if (throttle && now - _lastSent < 200) return;
        _lastSent = now;
        var p = _player;
        if (p == null || _token < 0) return;
        var js = string.Format(CultureInfo.InvariantCulture,
            "window.fotoVlc && window.fotoVlc({{token:{0},t:{1},len:{2},playing:{3},ended:{4},vol:{5},mute:{6}}})",
            _token, ended ? p.Length : p.Time, p.Length, p.IsPlaying ? "true" : "false", ended ? "true" : "false",
            p.Volume, p.Mute ? "true" : "false");
        Ui(() => _send(js));
    }

    void Hide()
    {
        _surface.Visibility = Visibility.Collapsed;
    }

    /// <summary>"play:&lt;id&gt;:&lt;token&gt;", "toggle", "seek:&lt;ms&gt;", "vol:&lt;0-100&gt;", "mute", "stop", "rect:x,y,w,h", "hide" (UI thread)</summary>
    public void Command(string cmd)
    {
        var (name, arg) = cmd.IndexOf(':') is var i and >= 0 ? (cmd[..i], cmd[(i + 1)..]) : (cmd, "");
        switch (name)
        {
            case "play":
            {
                var parts = arg.Split(':');
                if (parts.Length < 2 || !int.TryParse(parts[0], out var id) || !int.TryParse(parts[1], out var token)) return;
                var path = _resolve(id);
                if (path == null || !Ensure()) return; // Ensure needs the UI thread (native window)
                Q(() =>
                {
                    _token = token;
                    // a path, not a URI: names with "%20", "#" etc. must reach VLC unchanged
                    using var media = new Media(_vlc!, path, FromType.FromPath);
                    _player!.Play(media);
                });
                break;
            }
            case "toggle":
                Q(() =>
                {
                    if (_player == null) return;
                    if (_player.State == VLCState.Ended) { _player.Stop(); _player.Play(); }
                    else _player.SetPause(_player.IsPlaying);
                    State();
                });
                break;
            case "seek":
                if (long.TryParse(arg, out var ms)) Q(() => { if (_player != null) { _player.Time = Math.Max(0, ms); State(); } });
                break;
            case "vol":
                if (int.TryParse(arg, out var v)) Q(() => { if (_player != null) { _player.Volume = Math.Clamp(v, 0, 100); _player.Mute = false; State(); } });
                break;
            case "mute":
                Q(() => { if (_player != null) { _player.Mute = !_player.Mute; State(); } });
                break;
            case "stop":
                Hide();
                Q(() => { _token = -1; _player?.Stop(); });
                break;
            case "hide":
                Hide();
                break;
            case "rect":
            {
                var n = arg.Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : -1).ToArray();
                if (n.Length != 4 || n.Any(d => d < 0) || n[2] < 1 || n[3] < 1) { Hide(); return; }
                _surface.Margin = new Thickness(n[0], n[1], 0, 0);
                _surface.Width = n[2];
                _surface.Height = n[3];
                _surface.Visibility = Visibility.Visible;
                _surface.BringToTop();
                break;
            }
        }
    }

    /// <summary>Runs on the UI thread at exit. libvlc's Stop with a window handle can deadlock when called from the UI
    /// thread, so it goes through the command thread like every other call; the window never waits more than ~3 s.</summary>
    public void Dispose()
    {
        Q(() => { _token = -1; _player?.Stop(); });
        _queue.CompleteAdding();
        if (_worker != null && !_worker.Join(3000))
        {
            FileOps.Log("odtwarzacz VLC nie zatrzymał się w 3 s — zamykanie bez czekania");
            return; // the process is ending: don't block the window on a hung decoder (nor touch the player it uses)
        }
        try { _player?.Dispose(); } catch { }
        try { _vlc?.Dispose(); } catch { }
    }
    // ------------------------------------------------------------------ native surface

    /// <summary>A plain child window VLC renders into. A click on it toggles pause.</summary>
    sealed class VideoSurface : HwndHost
    {
        public event Action? Clicked;

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            var h = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | SS_NOTIFY | SS_BLACKRECT,
                0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return new HandleRef(this, h);
        }

        protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

        /// <summary>Sibling native windows keep their creation order: the WebView2 window would stay on top.</summary>
        public void BringToTop()
        {
            if (Handle != IntPtr.Zero) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_LBUTTONUP) { Clicked?.Invoke(); handled = true; }
            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }

        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
        const int SS_NOTIFY = 0x100, SS_BLACKRECT = 0x4;
        const int WM_LBUTTONUP = 0x202;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    }
}
