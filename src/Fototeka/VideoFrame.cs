using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka;

/// <summary>Loads libvlc (installed VLC or the built-in one) once for the whole program (frame grabs here, the built-in player).</summary>
public static class VlcCore
{
    static readonly Lazy<bool> Loaded = new(() =>
    {
        try
        {
            var dir = EmbeddedPlayer.VlcDir();
            if (dir == null) return false;
            LibVLCSharp.Shared.Core.Initialize(dir);
            return true;
        }
        catch (Exception ex)
        {
            FileOps.Log($"VLC: nie udało się załadować libvlc: {ex.Message}");
            return false;
        }
    });

    /// <summary>True when libvlc (installed 64-bit VLC or the built-in one) is loaded.</summary>
    public static bool Initialize() => Loaded.Value;
}

/// <summary>
/// Thumbnail of a video Windows cannot decode (HEVC/H.265 without the HEVC extension): libvlc (an installed VLC,
/// else the one built into the program) grabs one frame, which is then scaled like a photo. Hardware decoding is off: with a dummy video output
/// VLC 3 crashes in D3D11. About 1 s per video, the result is cached with the other thumbnails.
/// </summary>
public static class VideoFrame
{
    // A screen of the "Filmy" view asks for ~30 thumbnails at once: three are made at the same time.
    static readonly SemaphoreSlim Gate = new(3);

    const string TempPrefix = "fototeka-frame-";

    /// <summary>Where the VLC program saves its frames: the data folder's own temp folder (set by the program — C: may be
    /// full), else the system temp folder.</summary>
    public static string TempRoot { get; set; } = Path.GetTempPath();

    /// <summary>Removes frame folders left behind (e.g. the program was closed during a grab).</summary>
    public static void CleanTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var d in new DirectoryInfo(TempRoot).EnumerateDirectories(TempPrefix + "*"))
                if (DateTime.UtcNow - d.LastWriteTimeUtc > TimeSpan.FromHours(1))
                    try { d.Delete(true); } catch { }
        }
        catch (Exception logEx) { FileOps.LogQuiet("sprzątanie folderu tymczasowego VLC", logEx); }
    }

    public static async Task<byte[]?> GrabAsync(string path, double? duration, int shortSide, CancellationToken ct = default)
    {
        var vlcExe = Shell.FindVlc(); // the VLC program (fallback), if installed
        if (vlcExe == null && !EmbeddedPlayer.VlcAvailable()) return null;
        try { await Gate.WaitAsync(ct); } catch (OperationCanceledException) { return null; } // tile scrolled away
        try
        {
            var at = duration is > 0 and < 2 ? duration.Value / 2 : 1.0;
            // in-process libvlc (~0.2–0.4 s: no new process, plugins loaded once); the VLC program is the fallback (~1 s)
            return await Task.Run(() => GrabInProcess(path, at, shortSide, ct), ct)
                ?? (vlcExe != null ? await GrabWithVlcExe(vlcExe, path, at, shortSide, ct) : null);
        }
        catch { return null; }
        finally { Gate.Release(); }
    }

    // ------------------------------------------------------------ in-process frame grab (libvlc, memory output)

    static LibVLCSharp.Shared.LibVLC? _lib;
    static bool _libFailed;
    static readonly object LibLock = new();

    static LibVLCSharp.Shared.LibVLC? Lib()
    {
        lock (LibLock)
        {
            if (_lib != null || _libFailed) return _lib;
            try
            {
                if (!VlcCore.Initialize()) throw new InvalidOperationException("no 64-bit VLC");
                // software decoding: libvlc's hardware decoders need a real video output
                _lib = new LibVLCSharp.Shared.LibVLC("--no-audio", "--avcodec-hw=none", "--no-spu", "--no-osd",
                    "--no-video-title-show", "--no-snapshot-preview", "--no-sub-autodetect-file", "--quiet");
            }
            catch { _libFailed = true; }
            return _lib;
        }
    }

    /// <summary>Decodes the frame at <paramref name="at"/> s into memory (RV32, short side ≤ 640) and returns a thumbnail JPEG.</summary>
    static byte[]? GrabInProcess(string path, double at, int shortSide, CancellationToken ct)
    {
        var lib = Lib();
        if (lib == null) return null;
        uint w = 0, h = 0;
        byte[]? buf = null;
        GCHandle pin = default;
        var pinLock = new object();
        IntPtr ptr = IntPtr.Zero;
        using var ready = new ManualResetEventSlim();

        void Unpin()
        {
            lock (pinLock) if (pin.IsAllocated) pin.Free();
        }

        // callbacks run on libvlc threads: they only hand over the buffer and signal; no libvlc calls in them
        LibVLCSharp.Shared.MediaPlayer.LibVLCVideoFormatCb format = (ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines) =>
        {
            double k = Math.Min(1.0, 640.0 / Math.Max(1, Math.Min(width, height)));
            w = Math.Max(2u, (uint)(width * k)) & ~1u;
            h = Math.Max(2u, (uint)(height * k)) & ~1u;
            Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
            width = w; height = h; pitches = w * 4; lines = h;
            // called again when the format changes: the previous buffer is no longer used, its pin is released
            Unpin();
            var b = new byte[w * h * 4];
            lock (pinLock)
            {
                pin = GCHandle.Alloc(b, GCHandleType.Pinned);
                ptr = pin.AddrOfPinnedObject();
            }
            buf = b;
            return 1;
        };
        LibVLCSharp.Shared.MediaPlayer.LibVLCVideoCleanupCb cleanup = (ref IntPtr opaque) => { };
        LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb lockCb = (opaque, planes) => { Marshal.WriteIntPtr(planes, ptr); return IntPtr.Zero; };
        LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb display = (opaque, picture) => ready.Set();

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        byte[]? frame = null;
        try
        {
            using var media = new LibVLCSharp.Shared.Media(lib, path, LibVLCSharp.Shared.FromType.FromPath,
                ":start-time=" + at.ToString("0.###", inv), ":no-audio", ":avcodec-threads=2");
            using var mp = new LibVLCSharp.Shared.MediaPlayer(media);
            mp.SetVideoFormatCallbacks(format, cleanup);
            mp.SetVideoCallbacks(lockCb, null, display);
            mp.Play();
            if (ready.Wait(TimeSpan.FromSeconds(8), ct) && buf != null) frame = (byte[])buf.Clone();
            mp.Stop(); // returns when the decoder has stopped: nothing writes into the buffer after this
        }
        catch { frame = null; }
        finally
        {
            Unpin();
            GC.KeepAlive(format); GC.KeepAlive(cleanup); GC.KeepAlive(lockCb); GC.KeepAlive(display);
        }
        if (frame == null || w == 0) return null;

        // libvlc's memory output is already rotated (VLC applies the track's rotation itself, unlike the VLC program's
        // scene snapshot below) — so no extra orientation here; scaled in memory like Imaging.Thumbnail
        BitmapSource bmp = BitmapSource.Create((int)w, (int)h, 96, 96, PixelFormats.Bgr32, null, frame, (int)w * 4);
        double s = Math.Min(1.0, (double)shortSide / Math.Min(w, h));
        if (s < 1) bmp = new TransformedBitmap(bmp, new ScaleTransform(s, s));
        var enc = new JpegBitmapEncoder { QualityLevel = 80 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // ------------------------------------------------------------ fallback: the VLC program saves one frame

    static async Task<byte[]?> GrabWithVlcExe(string vlc, string path, double at, int shortSide, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        var dir = Path.Combine(TempRoot, TempPrefix + Guid.NewGuid().ToString("N"));
        Process? proc = null;
        try
        {
            Directory.CreateDirectory(dir);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var psi = new ProcessStartInfo(vlc) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[]
            {
                "-I", "dummy", "--dummy-quiet", "--no-audio", "--no-osd", "--vout=dummy", "--avcodec-hw=none", "--avcodec-threads=2",
                "--no-one-instance", "--no-playlist-enqueue", "--no-qt-error-dialogs", "--no-crashdump",
                "--video-filter=scene", "--scene-format=jpg", "--scene-replace", "--scene-prefix=f", "--scene-ratio=1",
                "--scene-path=" + dir,
                "--start-time=" + at.ToString("0.###", inv), "--stop-time=" + (at + 0.3).ToString("0.###", inv),
                "--play-and-exit", path,
            }) psi.ArgumentList.Add(a);

            proc = Process.Start(psi)!;
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            // at most 20 s; sooner when the tile is no longer wanted
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { Stop(proc); return null; }

            var frame = Path.Combine(dir, "f.jpg");
            if (!File.Exists(frame) || new FileInfo(frame).Length == 0) return null;
            return await Task.Run(() => Imaging.Thumbnail(frame, shortSide, Orientation(path)));
        }
        catch { return null; }
        finally
        {
            if (proc != null) { Stop(proc); proc.Dispose(); }
            // a killed VLC may hold its file for a moment: retry, then CleanTemp gets it at the next start
            for (int i = 0; i < 5 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, true); }
                catch { Thread.Sleep(100); }
            }
        }
    }

    static void Stop(Process proc)
    {
        try
        {
            if (proc.HasExited) return;
            proc.Kill(true);
            proc.WaitForExit(3000);
        }
        catch { }
    }

    /// <summary>Phones record portrait video as landscape frames plus a rotation in the video track header;
    /// VLC's frame snapshot ignores it, so it is applied as the matching EXIF orientation.</summary>
    internal static int Orientation(string path)
    {
        try
        {
            foreach (var d in MetadataExtractor.ImageMetadataReader.ReadMetadata(path)
                         .OfType<MetadataExtractor.Formats.QuickTime.QuickTimeTrackHeaderDirectory>())
            {
                if (!MetadataExtractor.DirectoryExtensions.TryGetDouble(d, MetadataExtractor.Formats.QuickTime.QuickTimeTrackHeaderDirectory.TagWidth, out var w) || w <= 0) continue; // audio track
                if (!MetadataExtractor.DirectoryExtensions.TryGetDouble(d, MetadataExtractor.Formats.QuickTime.QuickTimeTrackHeaderDirectory.TagRotation, out var r)) return 1;
                var quarter = ((int)Math.Round(r / 90.0) % 4 + 4) % 4;
                // MetadataExtractor reports the angle counter-clockwise (checked on Galaxy portrait videos)
                return quarter switch { 1 => 8, 2 => 3, 3 => 6, _ => 1 };
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("orientacja filmu", logEx); }
        return 1;
    }
}
