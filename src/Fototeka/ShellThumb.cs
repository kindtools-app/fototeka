using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Fototeka;

/// <summary>Video thumbnails from the Windows Shell (same frames Explorer shows; uses the system's installed codecs).</summary>
public static class ShellThumb
{
    static readonly SemaphoreSlim Gate = new(3);

    public static async Task<byte[]> GetJpegAsync(string path, int size)
    {
        await Gate.WaitAsync();
        try { return await Sta.RunAsync(() => Get(path, size)); }
        finally { Gate.Release(); }
    }

    static byte[] Get(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        Marshal.ThrowExceptionForHR(ShellInterop.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var obj));
        var factory = (IShellItemImageFactory)obj;
        try
        {
            // THUMBNAILONLY: fail instead of returning the generic file-type icon.
            factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF.BIGGERSIZEOK | SIIGBF.THUMBNAILONLY, out var hbmp);
            try
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                // HBITMAP alpha is unreliable; force opaque 24-bit.
                var bgr = new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgr24, null, 0);
                bgr.Freeze();
                var enc = new JpegBitmapEncoder { QualityLevel = 82 };
                enc.Frames.Add(BitmapFrame.Create(bgr));
                using var ms = new MemoryStream();
                enc.Save(ms);
                return ms.ToArray();
            }
            finally { DeleteObject(hbmp); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [Flags]
    enum SIIGBF { RESIZETOFIT = 0, BIGGERSIZEOK = 1, MEMORYONLY = 2, ICONONLY = 4, THUMBNAILONLY = 8, INCACHEONLY = 16 }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        void GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr h);
}
