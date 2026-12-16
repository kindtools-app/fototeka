using ImageMagick;

namespace Fototeka;

/// <summary>
/// Built-in image decoder (ImageMagick with libheif): HEIC/HEIF from phones, AVIF and anything else Windows can't decode.
/// Used when WIC fails, so the photos open without installing codecs from the Microsoft Store.
/// </summary>
public static class MagickDecoder
{
    static readonly HashSet<string> HeifExtensions = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif", ".hif" };

    public static bool IsHeif(string path) => HeifExtensions.Contains(Path.GetExtension(path));

    // One thread per image: by default ImageMagick (OpenMP) uses every core for each picture, and with several
    // thumbnails being made at once that kept the CPU at 100%. Parallelism comes from Work.Gate instead.
    // Limits against "decompression bombs" (e.g. a 50 000 × 50 000 PNG in a scanned folder): over the memory limit
    // ImageMagick moves pixels to a disk cache, over the disk limit (or the size limits) the read fails and the file
    // simply has no thumbnail. Real photos, panoramas included, stay far below these.
    static MagickDecoder()
    {
        ResourceLimits.Thread = 1;
        ResourceLimits.Width = 65_000;
        ResourceLimits.Height = 65_000;
        ResourceLimits.Memory = 2UL * 1024 * 1024 * 1024;
        ResourceLimits.Disk = 4UL * 1024 * 1024 * 1024;
    }

    /// <summary>JPEG scaled so that the shorter (<paramref name="shortSideTarget"/>) or longer side is at most <paramref name="target"/> px.</summary>
    public static byte[] Render(string path, int target, bool shortSideTarget, int quality)
    {
        // thumbnails of phone HEIC: decode the small embedded preview instead of the full picture (~100× less CPU)
        if (shortSideTarget && IsHeif(path) && HeifThumb.Extract(path, target) is { } small)
        {
            try
            {
                using var t = new MagickImage(small, new MagickReadSettings { Format = MagickFormat.Heic });
                return Finish(t, target, shortSideTarget, quality);
            }
            catch { /* fall back to the full image */ }
        }
        using var img = Open(path);
        return Finish(img, target, shortSideTarget, quality);
    }

    /// <summary>
    /// Opens a photo with the reader its first bytes call for — only photo formats. ImageMagick on its own picks the
    /// reader from the content, whatever the extension: an SVG, PostScript or MSL file named "IMG.jpg" would be drawn or
    /// run, reaching for other files and web addresses. Throws <see cref="NotSupportedException"/> for anything else.
    /// </summary>
    public static MagickImage Open(string path) =>
        new(path, new MagickReadSettings { Format = PhotoFormat(path) ?? throw new NotSupportedException("to nie jest plik zdjęcia: " + Path.GetFileName(path)) });

    /// <summary>The photo format by the file's signature, or null.</summary>
    internal static MagickFormat? PhotoFormat(string path)
    {
        var b = new byte[64];
        int n;
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            n = f.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
        var h = b.AsSpan(0, n);
        bool At(int i, ReadOnlySpan<byte> s) => n >= i + s.Length && b.AsSpan(i, s.Length).SequenceEqual(s);

        if (At(0, [0xFF, 0xD8, 0xFF])) return MagickFormat.Jpeg;
        if (At(0, [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return MagickFormat.Png;
        if (At(0, "GIF87a"u8) || At(0, "GIF89a"u8)) return MagickFormat.Gif;
        if (At(0, "BM"u8) && h.Length >= 26) return MagickFormat.Bmp;
        if (At(0, "RIFF"u8) && At(8, "WEBP"u8)) return MagickFormat.WebP;
        if (At(0, "II*\0"u8) || At(0, "MM\0*"u8) || At(0, "II+\0"u8) || At(0, "MM\0+"u8)) return MagickFormat.Tiff;
        if (At(4, "ftyp"u8))
        {
            // ISO media: the major brand, then the compatible ones (up to the end of the ftyp box)
            int end = Math.Min(h.Length, h.Length >= 4 ? (h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]) : 0);
            bool avif = false, heif = false;
            for (int i = 8; i + 4 <= end; i += 4)
            {
                if (i == 12) continue; // minor version
                var brand = System.Text.Encoding.ASCII.GetString(h.Slice(i, 4));
                if (brand is "avif" or "avis") avif = true;
                else if (brand is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis" or "mif1" or "msf1") heif = true;
            }
            if (avif) return MagickFormat.Avif;
            if (heif) return MagickFormat.Heic;
        }
        return null;
    }

    static byte[] Finish(MagickImage img, int target, bool shortSideTarget, int quality)
    {
        // Rotation: libheif already applies the HEIC transform boxes and resets the orientation, other formats carry
        // the EXIF orientation — AutoOrient handles both without rotating twice.
        img.AutoOrient();
        uint w = img.Width, h = img.Height;
        uint side = shortSideTarget ? Math.Min(w, h) : Math.Max(w, h);
        if (side > target)
        {
            double k = (double)target / side;
            img.Thumbnail(new MagickGeometry(Math.Max(1u, (uint)Math.Round(w * k)), Math.Max(1u, (uint)Math.Round(h * k))));
        }
        if (img.HasAlpha) img.ColorAlpha(MagickColors.White); // transparent areas -> white (JPEG has no alpha)
        img.Strip();
        img.Quality = (uint)quality;
        return img.ToByteArray(MagickFormat.Jpeg);
    }
}
