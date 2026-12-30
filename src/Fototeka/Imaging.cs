using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka;

/// <summary>Thumbnail / preview generation via WIC (fast scaled JPEG decode, HEIC if the codec is installed).</summary>
public static class Imaging
{
    /// <summary>Formats a browser can display directly.</summary>
    public static readonly HashSet<string> BrowserNative = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".png", ".gif", ".bmp", ".webp", ".avif",
    };

    /// <param name="shortSide">Target length of the shorter side (thumbnails are cropped to squares in the UI).</param>
    public static byte[] Thumbnail(string path, int shortSide, int orientation) =>
        WithFallback(path, () => Render(path, orientation, (w, h, bi) =>
        {
            if (w >= h) bi.DecodePixelHeight = Math.Min(shortSide, h);
            else bi.DecodePixelWidth = Math.Min(shortSide, w);
        }, 80), () => MagickDecoder.Render(path, shortSide, shortSideTarget: true, quality: 80));

    /// <param name="longSide">Maximum length of the longer side.</param>
    public static byte[] Preview(string path, int longSide, int orientation) =>
        WithFallback(path, () => Render(path, orientation, (w, h, bi) =>
        {
            if (w >= h) bi.DecodePixelWidth = Math.Min(longSide, w);
            else bi.DecodePixelHeight = Math.Min(longSide, h);
        }, 90), () => MagickDecoder.Render(path, longSide, shortSideTarget: false, quality: 90));

    /// <summary>
    /// HEIC/HEIF always uses the built-in decoder: with the "HEIF Image Extension" but without the (paid/OEM) "HEVC Video
    /// Extensions", WIC does not fail — it returns a blank white image, which can't be told apart from a real one.
    /// Everything else uses Windows' own decoders (WIC, fastest) and falls back to the built-in decoder when WIC fails.
    /// </summary>
    static byte[] WithFallback(string path, Func<byte[]> wic, Func<byte[]> builtin)
    {
        if (MagickDecoder.IsHeif(path)) return builtin();
        try { return wic(); }
        catch (TooLargeException) { throw; } // the built-in decoder would only try the same picture again
        catch (Exception wicError)
        {
            try { return builtin(); }
            catch { throw wicError; }
        }
    }

    /// <summary>The picture is larger than any real photo (a few KB of a packed PNG can hold billions of points).</summary>
    public sealed class TooLargeException(string message) : IOException(message);

    /// <summary>Biggest side and number of points Fototeka decodes: far above real photos, large panoramas included.</summary>
    const int MaxSide = 65_000;
    const long MaxPixels = 1_000_000_000;

    /// <summary>Before decoding: the size from the file's header is one a photo can have. Windows' decoders have no limit
    /// of their own; <see cref="MagickDecoder"/> has a similar one.</summary>
    internal static void CheckSize(int w, int h, long maxPixels = MaxPixels)
    {
        if (w > MaxSide || h > MaxSide || (long)w * h > maxPixels)
            throw new TooLargeException(T("Zdjęcie jest za duże ({0} × {1} punktów).", w, h));
    }

    static byte[] Render(string path, int orientation, Action<int, int, BitmapImage> size, int quality)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);

        var probe = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int w = probe.Frames[0].PixelWidth, h = probe.Frames[0].PixelHeight;
        CheckSize(w, h);
        fs.Position = 0;

        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = fs;
        size(w, h, bi);
        bi.EndInit();
        bi.Freeze();

        BitmapSource src = bi;
        var t = OrientationTransform(orientation);
        if (t != null)
        {
            var tb = new TransformedBitmap(src, t);
            tb.Freeze();
            src = tb;
        }
        if (src.Format != PixelFormats.Bgr24 && src.Format != PixelFormats.Bgr32 && src.Format != PixelFormats.Gray8)
        {
            // Flatten alpha onto white so transparent PNGs don't turn black in JPEG.
            src = FlattenOnWhite(src);
        }

        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    internal static Transform? OrientationTransform(int o) => o switch
    {
        2 => new ScaleTransform(-1, 1),
        3 => new RotateTransform(180),
        4 => new ScaleTransform(1, -1),
        5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
        6 => new RotateTransform(90),
        7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
        8 => new RotateTransform(270),
        _ => null,
    };

    static BitmapSource FlattenOnWhite(BitmapSource src)
    {
        // Pure pixel math (no Visual/RenderTargetBitmap) so it is safe on thread-pool threads.
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        var outPx = new byte[w * h * 3];
        for (int i = 0, j = 0; i < px.Length; i += 4, j += 3)
        {
            int a = px[i + 3], ia = 255 - a;
            outPx[j] = (byte)((px[i] * a + 255 * ia) / 255);
            outPx[j + 1] = (byte)((px[i + 1] * a + 255 * ia) / 255);
            outPx[j + 2] = (byte)((px[i + 2] * a + 255 * ia) / 255);
        }
        var res = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, outPx, w * 3);
        res.Freeze();
        return res;
    }
}
