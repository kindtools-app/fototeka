using ImageMagick;

namespace Fototeka;

/// <summary>
/// Rotating WebP. An EXIF orientation alone would leave the pixels untouched, but browsers (the app's own window too)
/// ignore it in WebP files, so the picture itself is turned and written as lossless WebP: not a single pixel changes,
/// also after many turns. A file saved with loss before gets bigger once. The colour profile, EXIF and XMP stay.
/// </summary>
public static partial class Rotate
{
    public static bool IsWebP(string ext) => ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);

    static Result TurnWebP(string path, int orientation, bool clockwise)
    {
        if (TurnWebP(File.ReadAllBytes(path), orientation, clockwise) is not { } data) return Result.Unsupported;
        Replace(path, data);
        return Result.Done;
    }

    /// <summary>The turned file, or null for an animation or a file that is not understood.</summary>
    internal static byte[]? TurnWebP(byte[] file, int orientation, bool clockwise)
    {
        var chunks = WebPChunks(file);
        if (chunks == null || chunks.Any(c => c.Id is "ANIM" or "ANMF") || !chunks.Any(c => c.Id is "VP8 " or "VP8L")) return null;
        byte[] encoded;
        int w, h;
        bool alpha;
        using (var img = new MagickImage(file, new MagickReadSettings { Format = MagickFormat.WebP }))
        {
            img.Orientation = (Orientation)orientation;
            img.AutoOrient();
            img.Rotate(clockwise ? 90 : 270);
            (w, h, alpha) = ((int)img.Width, (int)img.Height, img.HasAlpha);
            img.Strip(); // written back below exactly as they were
            img.Settings.SetDefine(MagickFormat.WebP, "lossless", true);
            img.Settings.SetDefine(MagickFormat.WebP, "exact", true); // also the colours under transparent pixels
            // the quickest way to pack: about 7 times faster than the default for a file some 15% bigger, still without loss
            img.Settings.SetDefine(MagickFormat.WebP, "method", "0");
            img.Quality = 20;
            encoded = img.ToByteArray(MagickFormat.WebP);
        }
        var picture = WebPChunks(encoded)?.FirstOrDefault(c => c.Id == "VP8L").Data;
        if (picture == null) return null;

        var icc = chunks.FirstOrDefault(c => c.Id == "ICCP").Data;
        var exif = chunks.FirstOrDefault(c => c.Id == "EXIF").Data;
        var xmp = chunks.FirstOrDefault(c => c.Id == "XMP ").Data;
        if (exif != null)
        {
            // some programs keep JPEG's "Exif\0\0" in front of the TIFF block
            exif = (byte[])exif.Clone();
            int tiff = exif.AsSpan().StartsWith("Exif\0\0"u8) ? 6 : 0;
            if (!PatchTiff(exif, tiff, 1, w, h)) return null; // never keep a stale orientation
        }
        if (xmp != null) xmp = XmpOrientationOne(xmp);

        using var ms = new MemoryStream();
        void Chunk(string id, byte[]? data)
        {
            if (data == null) return;
            ms.Write(System.Text.Encoding.ASCII.GetBytes(id));
            ms.Write(BitConverter.GetBytes(data.Length));
            ms.Write(data);
            if (data.Length % 2 == 1) ms.WriteByte(0);
        }
        ms.Write("RIFF\0\0\0\0WEBP"u8);
        if (icc != null || exif != null || xmp != null)
        {
            int flags = (icc != null ? 0x20 : 0) | (alpha ? 0x10 : 0) | (exif != null ? 0x08 : 0) | (xmp != null ? 0x04 : 0);
            Chunk("VP8X", [(byte)flags, 0, 0, 0, (byte)(w - 1), (byte)((w - 1) >> 8), (byte)((w - 1) >> 16), (byte)(h - 1), (byte)((h - 1) >> 8), (byte)((h - 1) >> 16)]);
        }
        Chunk("ICCP", icc);
        Chunk("VP8L", picture);
        Chunk("EXIF", exif);
        Chunk("XMP ", xmp);
        var data = ms.ToArray();
        BitConverter.GetBytes(data.Length - 8).CopyTo(data, 4);
        return data;
    }

    /// <summary>The chunks of a WebP file; null when it is not one or is cut short.</summary>
    internal static List<(string Id, byte[] Data)>? WebPChunks(byte[] b)
    {
        if (b.Length < 20 || !b.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !b.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return null;
        var list = new List<(string, byte[])>();
        for (long pos = 12; pos + 8 <= b.Length;)
        {
            long len = BitConverter.ToUInt32(b, (int)pos + 4);
            if (len > b.Length - pos - 8) return null;
            list.Add((System.Text.Encoding.ASCII.GetString(b, (int)pos, 4), b.AsSpan((int)pos + 8, (int)len).ToArray()));
            pos += 8 + len + len % 2;
        }
        return list;
    }
}
