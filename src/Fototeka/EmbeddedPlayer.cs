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
        _surface.Clicked += () =>
        {
            // in the slideshow the page decides (it pauses the show); in the preview a click toggles the video
            if (_surface.HasHole) _send("window.fotoVlcMenuClose && window.fotoVlcMenuClose()");
            else if (_pageClicks) _send("window.fotoVlcClick && window.fotoVlcClick()");
            else Command("toggle");
            Clicked?.Invoke();
        };
        _surface.MouseMoved += () =>
        {
            // the page gets no mouse moves over the native picture: tell it (at most every 150 ms) to show its controls
            var now = Environment.TickCount64;
            if (now - _lastMove < 150) return;
            _lastMove = now;
            _send("window.fotoVlcMove && window.fotoVlcMove()");
        };
        // nor a right click: the page opens its menu there (a part of the picture's size, so the screen's scale does not matter)
        _surface.RightClicked += (x, y) =>
        {
            Clicked?.Invoke(); // the menu is worked with the keyboard too
            _send(string.Format(CultureInfo.InvariantCulture, "window.fotoVlcMenu && window.fotoVlcMenu({0:0.####},{1:0.####})", x, y));
        };
        // nor the wheel: in the preview it goes to the next / previous photo, also over a video
        _surface.Wheel += (deltaY) => _send($"window.fotoVlcWheel && window.fotoVlcWheel({deltaY})");
    }

    bool _pageClicks; // after "clicks:page", until the next play: a click on the picture goes to the page
    long _lastMove;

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

    // command thread only
    readonly SlowMotionMute _mute = new(Path.Combine(Program.DataDir, "film-wyciszony"), () => VlcSound.Muted, VlcSound.Mute);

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
        _surface.SetHole(null);
    }

    /// <summary>"play:&lt;id&gt;:&lt;token&gt;", "toggle", "seek:&lt;ms&gt;", "vol:&lt;0-100&gt;", "mute", "stop", "rect:x,y,w,h", "hole:x,y,w,h,r" (a menu of the page inside the picture, "hole:" = none), "hide", "alpha:&lt;0-255&gt;", "fade:&lt;0-255&gt;:&lt;ms&gt;" (UI thread)</summary>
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
                Fade(255, 0);
                _pageClicks = false;
                // the page learns whether the picture can fade (the slideshow falls back to a cut)
                _send($"window.fotoVlcLayered = {(_surface.Layered ? "true" : "false")}");
                Q(() =>
                {
                    _token = token;
                    _mute.Before(SlowMotion.HasStretchedSound(path));
                    // a path, not a URI: names with "%20", "#" etc. must reach VLC unchanged
                    using var media = new Media(_vlc!, path, FromType.FromPath);
                    _player!.Play(media);
                });
                break;
            }
            case "clicks":
                _pageClicks = arg == "page";
                break;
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
                Fade(255, 0); // the next video (e.g. in the preview) is opaque again
                Q(() => { _token = -1; _player?.Stop(); _mute.After(); });
                break;
            case "hide":
                Hide();
                break;
            // "alpha:<0-255>" at once, "fade:<0-255>:<ms>" step by step (the slideshow: a video in / out)
            case "alpha":
                if (byte.TryParse(arg, out var a)) Fade(a, 0);
                break;
            case "fade":
            {
                var parts = arg.Split(':');
                if (parts.Length == 2 && byte.TryParse(parts[0], out var to) && int.TryParse(parts[1], out var dur)) Fade(to, Math.Clamp(dur, 0, 5000));
                break;
            }
            case "hole":
            {
                var n = arg.Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
                _surface.SetHole(n.Length == 5 && n.All(double.IsFinite) && n[2] > 0 && n[3] > 0 ? n : null);
                break;
            }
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

    // ------------------------------------------------------------------ fading (UI thread)
    System.Windows.Threading.DispatcherTimer? _fadeTimer;
    double _alpha = 255, _fadeFrom = 255, _fadeTo = 255;
    long _fadeStart;
    int _fadeMs;

    void Fade(byte to, int ms)
    {
        _fadeTimer?.Stop();
        if (ms <= 0) { _alpha = to; _surface.SetAlpha(to); return; }
        _fadeFrom = _alpha; _fadeTo = to; _fadeMs = ms; _fadeStart = Environment.TickCount64;
        if (_fadeTimer == null)
        {
            _fadeTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _fadeTimer.Tick += FadeTick;
        }
        _fadeTimer.Start();
    }

    void FadeTick(object? sender, EventArgs e)
    {
        long el = Environment.TickCount64 - _fadeStart;
        double k = Math.Min(1, el / (double)_fadeMs);
        k = k < 0.5 ? 2 * k * k : 1 - Math.Pow(-2 * k + 2, 2) / 2; // ease-in-out
        _alpha = _fadeFrom + (_fadeTo - _fadeFrom) * k;
        _surface.SetAlpha((byte)Math.Round(_alpha));
        if (el >= _fadeMs) _fadeTimer!.Stop();
    }

    /// <summary>Runs on the UI thread at exit. libvlc's Stop with a window handle can deadlock when called from the UI
    /// thread, so it goes through the command thread like every other call; the window never waits more than ~3 s.</summary>
    public void Dispose()
    {
        Q(() => { _token = -1; _player?.Stop(); _mute.After(); });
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
        public event Action? MouseMoved;
        /// <summary>Right click on the picture: where, 0–1 of its width and height.</summary>
        public event Action<double, double>? RightClicked;
        /// <summary>The wheel turned over the picture, without Ctrl; positive = down, as deltaY in the page.</summary>
        public event Action<int>? Wheel;
        IntPtr _lastPos = -1;

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            // layered, so the slideshow can fade the picture in and out (SetAlpha). Child windows can be layered since
            // Windows 8, for programs whose manifest says so (app.manifest); otherwise a plain child window as before.
            const int style = WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | SS_NOTIFY | SS_BLACKRECT;
            var h = CreateWindowEx(WS_EX_LAYERED, "static", "", style, 0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (h != IntPtr.Zero && !SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA)) { DestroyWindow(h); h = IntPtr.Zero; }
            Layered = h != IntPtr.Zero;
            if (!Layered)
            {
                FileOps.Log("VLC: okno warstwowe niedostępne — film bez płynnego wprowadzania");
                h = CreateWindowEx(0, "static", "", style, 0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }
            return new HandleRef(this, h);
        }

        /// <summary>The picture can fade (see <see cref="SetAlpha"/>).</summary>
        public bool Layered { get; private set; }

        /// <summary>Opacity of the picture, 0–255 (255 = the normal, opaque player).</summary>
        public void SetAlpha(byte a)
        {
            if (Layered && Handle != IntPtr.Zero) SetLayeredWindowAttributes(Handle, 0, a, LWA_ALPHA);
        }

        double[]? _hole;
        public bool HasHole => _hole != null;

        /// <summary>Cuts a rounded rectangle (x, y, width, height, radius; page pixels from the picture's corner) out of the
        /// window: the page shows and gets the mouse there. null = whole again.</summary>
        public void SetHole(double[]? hole)
        {
            if (Handle == IntPtr.Zero || (hole == null ? _hole == null : _hole != null && hole.SequenceEqual(_hole))) return;
            _hole = hole;
            var region = IntPtr.Zero;
            if (hole != null)
            {
                var k = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
                int At(double v) => (int)Math.Round(v * k);
                int x = At(hole[0]), y = At(hole[1]), r = At(2 * hole[4]);
                region = CreateRectRgn(0, 0, 32000, 32000); // bigger than any picture, so a new size needs no new region
                var cut = CreateRoundRectRgn(x, y, x + At(hole[2]) + 1, y + At(hole[3]) + 1, r, r); // GDI leaves out the last row and column
                CombineRgn(region, region, cut, RGN_DIFF);
                DeleteObject(cut);
            }
            if (SetWindowRgn(Handle, region, true) == 0 && region != IntPtr.Zero) DeleteObject(region); // else Windows owns it
        }

        const int RGN_DIFF = 4;
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr to, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        const int WS_EX_LAYERED = 0x80000;
        const uint LWA_ALPHA = 0x2;

        [DllImport("user32.dll")]
        static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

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
            else if (msg == WM_RBUTTONUP)
            {
                var at = lParam.ToInt64();
                if (GetClientRect(hwnd, out var r) && r.Right > 0 && r.Bottom > 0)
                    RightClicked?.Invoke((short)at / (double)r.Right, (short)(at >> 16) / (double)r.Bottom);
                handled = true;
            }
            // Windows also sends a move when the window changes under a still cursor: only real moves count
            else if (msg == WM_MOUSEMOVE && lParam != _lastPos) { _lastPos = lParam; MouseMoved?.Invoke(); }
            else if (msg == WM_PAINT)
            {
                // until VLC draws: really black (the control's own "black" is the theme's dark grey)
                var dc = BeginPaint(hwnd, out var ps);
                FillRect(dc, ref ps.Paint, GetStockObject(BLACK_BRUSH));
                EndPaint(hwnd, ref ps);
                handled = true;
                return IntPtr.Zero;
            }
            else if (msg == WM_MOUSEWHEEL)
            {
                var w = wParam.ToInt64(); // low word: keys held, high word: signed delta, positive = away from the user
                if ((w & MK_CONTROL) == 0) Wheel?.Invoke(-(short)(w >> 16));
                handled = true;
            }
            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }

        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
        const int SS_NOTIFY = 0x100, SS_BLACKRECT = 0x4;
        const int WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSEMOVE = 0x200, WM_MOUSEWHEEL = 0x20A, MK_CONTROL = 0x8, WM_PAINT = 0xF, BLACK_BRUSH = 4;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct PAINTSTRUCT
        {
            public IntPtr Dc;
            public int Erase;
            public RECT Paint;
            public int Restore, IncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
        }

        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref RECT r, IntPtr brush);
        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    }
}
