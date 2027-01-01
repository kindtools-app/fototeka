using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fototeka.WindowTest;

/// <summary>What the user sees: pixels of the screen (a video is a native window, page screenshots leave it out) and
/// the program's windows.</summary>
static class Screen
{
    public readonly record struct Rgb(byte R, byte G, byte B)
    {
        public bool Near(int r, int g, int b, int d = 40) => Math.Abs(R - r) <= d && Math.Abs(G - g) <= d && Math.Abs(B - b) <= d;
        public double Luminance
        {
            get
            {
                static double L(byte c) { var v = c / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
                return 0.2126 * L(R) + 0.7152 * L(G) + 0.0722 * L(B);
            }
        }
        public override string ToString() => $"{R},{G},{B}";
    }

    public sealed class Shot(int w, int h, byte[] bgra)
    {
        public int W => w;
        public int H => h;
        public Rgb this[int x, int y] { get { int i = (Math.Clamp(y, 0, h - 1) * w + Math.Clamp(x, 0, w - 1)) * 4; return new(bgra[i + 2], bgra[i + 1], bgra[i]); } }
        public IEnumerable<Rgb> Pixels() { for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) yield return this[x, y]; }

        public void Save(string bmp)
        {
            using var f = new BinaryWriter(File.Create(bmp));
            f.Write("BM"u8); f.Write(54 + bgra.Length); f.Write(0); f.Write(54);
            f.Write(40); f.Write(w); f.Write(-h); f.Write((short)1); f.Write((short)32); f.Write(0); f.Write(bgra.Length);
            f.Write(0L); f.Write(0L);
            f.Write(bgra);
        }
    }

    /// <summary>Copies a piece of the screen (screen pixels).</summary>
    public static unsafe Shot Grab(int x, int y, int w, int h)
    {
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bi = new BITMAPINFOHEADER { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
        var bmp = CreateDIBSection(dc, ref bi, 0, out var bits, 0, 0);
        try
        {
            if (bmp == 0) throw new InvalidOperationException("nie można skopiować ekranu");
            var old = SelectObject(dc, bmp);
            const int SRCCOPY = 0xCC0020;
            BitBlt(dc, 0, 0, w, h, screen, x, y, SRCCOPY);
            GdiFlush();
            var data = new byte[w * h * 4];
            Marshal.Copy(bits, data, 0, data.Length);
            SelectObject(dc, old);
            return new Shot(w, h, data);
        }
        finally { if (bmp != 0) DeleteObject(bmp); DeleteDC(dc); ReleaseDC(0, screen); }
    }

    /// <summary>The visible top-level windows of a process, with their titles.</summary>
    public static List<(nint Hwnd, string Title, int W, int H)> Windows(int pid)
    {
        var list = new List<(nint, string, int, int)>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            if (p == pid && IsWindowVisible(h) && GetWindowRect(h, out var r) && r.Right - r.Left > 50 && r.Bottom - r.Top > 50)
                list.Add((h, Text(h), r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, 0);
        return list;
    }

    /// <summary>The window the built-in player draws into: the visible "static" child window (EmbeddedPlayer.cs).</summary>
    public static nint VideoWindow(nint main)
    {
        nint found = 0;
        EnumChildWindows(main, (h, _) =>
        {
            var c = new StringBuilder(64);
            GetClassName(h, c, 64);
            if (c.ToString().Equals("static", StringComparison.OrdinalIgnoreCase) && IsWindowVisible(h)) found = h;
            return found == 0;
        }, 0);
        return found;
    }

    /// <summary>One notch of the wheel over a native window, as Windows sends it to the window under the cursor
    /// (sent as a message, so the test never takes over the user's mouse).</summary>
    public static void Wheel(nint hwnd, bool down)
    {
        GetWindowRect(hwnd, out var r);
        int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
        PostMessage(hwnd, 0x20A, (nint)((down ? -120 : 120) << 16), (nint)((y << 16) | (x & 0xFFFF)));
    }

    /// <summary>Is a part of the window cut out (SetWindowRgn)?</summary>
    public static bool HasRegion(nint hwnd)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        try { return GetWindowRgn(hwnd, region) != 0; } finally { DeleteObject(region); }
    }
    [DllImport("user32.dll")] static extern int GetWindowRgn(nint h, nint region);
    [DllImport("gdi32.dll")] static extern nint CreateRectRgn(int l, int t, int r, int b);

    public static void RightClick(nint hwnd, int x, int y)
    {
        PostMessage(hwnd, 0x204, 2, (nint)((y << 16) | (x & 0xFFFF)));
        PostMessage(hwnd, 0x205, 0, (nint)((y << 16) | (x & 0xFFFF)));
    }

    public static void Click(nint hwnd)
    {
        PostMessage(hwnd, 0x201, 1, 0x00200020);
        PostMessage(hwnd, 0x202, 0, 0x00200020);
    }

    /// <summary>Keeps the window above the others while its pixels are read. Windows says "done" but does nothing for a
    /// window started from the background (the second start of a longer run): minimized and restored, it comes to the front
    /// like a newly started program and then may stay on top.</summary>
    public static void OnTop(nint hwnd)
    {
        SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
        if ((GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0) return;
        ShowWindow(hwnd, 6 /* SW_MINIMIZE */);
        Thread.Sleep(150);
        ShowWindow(hwnd, 9 /* SW_RESTORE */);
        Thread.Sleep(300);
        SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
    }

    /// <summary>The window of another program that lies over this one, or null. Looked for where the checks read pixels:
    /// the middle, the arrows, the buttons in the corner and the lower part of the picture.</summary>
    public static string? Cover(nint hwnd, int pid)
    {
        if (IsIconic(hwnd)) return "nic, jest zminimalizowane";
        GetClientRect(hwnd, out var r);
        var (ox, oy) = Origin(hwnd);
        foreach (var (fx, fy) in new[] { (0.03, 0.5), (0.35, 0.3), (0.35, 0.5), (0.35, 0.74), (0.5, 0.74), (0.7, 0.5), (0.7, 0.06), (0.5, 0.95) })
        {
            var at = GetAncestor(WindowFromPoint(new POINT { X = ox + (int)(r.Right * fx), Y = oy + (int)(r.Bottom * fy) }), 2 /* GA_ROOT */);
            GetWindowThreadProcessId(at, out var p);
            if (p != pid) { try { return $"„{Text(at)}” ({Process.GetProcessById(p).ProcessName})"; } catch (ArgumentException) { return "inne okno"; } }
        }
        return null;
    }

    /// <summary>The corner of the window's client area on the screen: the page starts there.</summary>
    public static (int X, int Y) Origin(nint hwnd) { var p = new POINT(); ClientToScreen(hwnd, ref p); return (p.X, p.Y); }

    public static bool Maximized(nint hwnd) => IsZoomed(hwnd);
    public static (int Left, int Top, int W, int H) Place(nint hwnd) { GetWindowRect(hwnd, out var r); return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top); }
    public static void Move(nint hwnd, int x, int y, int w, int h) => SetWindowPos(hwnd, 0, x, y, w, h, 0x14 /* no z-order, no focus */);

    public static void UseRealPixels() => SetProcessDpiAwarenessContext(-4);

    static string Text(nint h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }

    delegate bool EnumProc(nint hwnd, nint l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPpm, YPpm, Used, Important, Colors; }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, nint l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint h, EnumProc f, nint l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int how);
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint h, uint what);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint h, ref POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessage(nint h, int msg, nint w, nint l);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint c);
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER bi, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, int rop);
}
