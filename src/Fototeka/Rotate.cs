using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka;

/// <summary>
/// Rotating photos. JPEG: only the EXIF Orientation tag is changed (pixels untouched, fully lossless).
/// JPEG without that tag needs re-compression (asks the user first). PNG/BMP/TIFF/GIF/WebP are re-encoded losslessly
/// (WebP: Rotate.WebP.cs).
/// A re-encoded JPEG keeps everything around the picture: its APP segments (EXIF with Orientation set to 1, XMP, ICC,
/// MPF…) and whatever follows the end of the JPEG (Samsung motion photo video + SEF trailer, Google MVIMG / Ultra HDR
/// items), so a motion photo keeps its video. The file is replaced only when the new one is complete.
/// </summary>
public static partial class Rotate
{
    public enum Result { Done, NeedsReencode, Unsupported }

    static readonly HashSet<string> Lossless = new(StringComparer.OrdinalIgnoreCase) { ".png", ".bmp", ".tif", ".tiff", ".gif" };

    /// <summary>PNG, BMP, TIFF, GIF: turned by re-encoding without loss (one frame / page only).</summary>
    public static bool IsLosslessFormat(string ext) => Lossless.Contains(ext);

    // EXIF orientation as (clockwise rotation in quarter turns, mirrored first)
    static readonly (int Rot, bool Flip)[] Ori =
    [
        (0, false), // 0 (unused)
        (0, false), (0, true), (2, false), (2, true), (3, true), (1, false), (1, true), (3, false),
    ];

    public static int Compose(int orientation, bool clockwise)
    {
        if (orientation is < 1 or > 8) orientation = 1;
        var (r, f) = Ori[orientation];
        r = (r + (clockwise ? 1 : 3)) % 4;
        for (int o = 1; o <= 8; o++) if (Ori[o] == (r, f)) return o;
        return 1;
    }

    public static bool IsJpeg(string ext) =>
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Turns the photo a quarter. The file keeps its modification date (moved by 2 seconds, so thumbnails and other
    /// programs see that it changed): a photo without a date inside is placed on the timeline by it.
    /// </summary>
    public static Result Apply(string path, int currentOrientation, bool clockwise, bool allowReencode)
    {
        var modified = File.GetLastWriteTimeUtc(path);
        var result = Turn(path, currentOrientation, clockwise, allowReencode);
        if (result == Result.Done)
            try { File.SetLastWriteTimeUtc(path, modified.AddSeconds(2)); } // 2 s: what FAT cards can store
            catch (Exception ex) { FileOps.LogQuiet("obrót: data pliku", ex); }
        return result;
    }

    static Result Turn(string path, int currentOrientation, bool clockwise, bool allowReencode)
    {
        var ext = Path.GetExtension(path);
        if (currentOrientation is < 1 or > 8) currentOrientation = 1;
        if (IsJpeg(ext))
        {
            int target = Compose(currentOrientation, clockwise);
            if (PatchJpegOrientation(path, target)) return Result.Done;
            // no Orientation tag to change (no EXIF at all: screenshots, pictures from messengers…): add one, as Windows does.
            // The picture itself stays untouched, so turning it again and again never costs quality.
            if (AddJpegOrientation(path, target)) return Result.Done;
            if (!allowReencode) return Result.NeedsReencode;
            ReencodeJpeg(path, currentOrientation, clockwise);
            return Result.Done;
        }
        if (IsWebP(ext)) return TurnWebP(path, currentOrientation, clockwise);
        if (Lossless.Contains(ext))
        {
            BitmapEncoder enc = ext.ToLowerInvariant() switch
            {
                ".png" => new PngBitmapEncoder(),
                ".bmp" => new BmpBitmapEncoder(),
                ".gif" => new GifBitmapEncoder(),
                _ => new TiffBitmapEncoder(),
            };
            // animated GIF / multi-page TIFF: re-encoding would keep only the first frame (and WPF drops GIF timing)
            if (FrameCount(path) != 1) return Result.Unsupported;
            var frame = Decode(File.ReadAllBytes(path));
            bool tiff = enc is TiffBitmapEncoder; // TIFF keeps EXIF (date, GPS) like JPEG
            Replace(path, EncodeWithMetadata(frame, Rotated(frame, currentOrientation, clockwise), enc, "/ifd/{ushort=274}", keepRequired: tiff));
            return Result.Done;
        }
        return Result.Unsupported;
    }

    static int FrameCount(string path)
    {
        using var fs = File.OpenRead(path);
        return BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames.Count;
    }

    /// <summary>Turning keeps the whole picture in memory several times over, so its limit is lower than for showing it.</summary>
    internal const long MaxPixels = 400_000_000;

    static BitmapFrame Decode(byte[] data)
    {
        using (var head = new MemoryStream(data))
        {
            var f = BitmapDecoder.Create(head, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            Imaging.CheckSize(f.PixelWidth, f.PixelHeight, MaxPixels);
        }
        using var ms = new MemoryStream(data);
        return BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }

    /// <summary>The picture as it is displayed now (stored pixels with the current orientation applied), turned a quarter.
    /// The result is written with orientation 1, so the old orientation must become part of the pixels.</summary>
    static BitmapSource Rotated(BitmapSource stored, int orientation, bool clockwise)
    {
        var g = new TransformGroup();
        if (Imaging.OrientationTransform(orientation) is { } o) g.Children.Add(o);
        g.Children.Add(new RotateTransform(clockwise ? 90 : 270));
        var t = new TransformedBitmap(stored, g);
        t.Freeze();
        return t;
    }

    static byte[] Encode(BitmapEncoder enc, BitmapFrame frame)
    {
        enc.Frames.Add(frame);
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static BitmapEncoder Fresh(BitmapEncoder like)
    {
        var enc = (BitmapEncoder)Activator.CreateInstance(like.GetType())!;
        if (enc is JpegBitmapEncoder j) j.QualityLevel = 95;
        return enc;
    }

    /// <summary>The photo can't be turned without losing its metadata (date taken, GPS, camera): the file stays as it is.</summary>
    public sealed class MetadataLostException(string message) : IOException(message);

    /// <summary>
    /// Re-encodes with the original metadata (its Orientation reset to 1). When the encoder can't write some block back:
    /// a format that keeps the date taken and GPS there (<paramref name="keepRequired"/>: JPEG, TIFF) is not rotated at
    /// all (<see cref="MetadataLostException"/>; a photo must never quietly move to another day and off the map), the
    /// others (PNG, BMP, GIF) are written without metadata as before.
    /// </summary>
    static byte[] EncodeWithMetadata(BitmapFrame original, BitmapSource rotated, BitmapEncoder enc, string orientationQuery, bool keepRequired)
    {
        BitmapMetadata? meta;
        try { meta = original.Metadata?.Clone() as BitmapMetadata; }
        catch (Exception ex) when (!keepRequired)
        {
            // e.g. BMP: the format has no metadata at all
            FileOps.LogQuiet("obrót: metadane nieczytelne", ex);
            meta = null;
        }
        catch (Exception ex) { throw Lost(ex); }
        if (meta == null) return Encode(enc, BitmapFrame.Create(rotated));
        try { if (meta.ContainsQuery(orientationQuery)) meta.SetQuery(orientationQuery, (ushort)1); } catch { }
        try { return Encode(enc, BitmapFrame.Create(rotated, null, meta, null)); }
        catch (Exception ex) when (!keepRequired)
        {
            FileOps.LogQuiet("obrót: zapis bez metadanych", ex);
            return Encode(Fresh(enc), BitmapFrame.Create(rotated));
        }
        catch (Exception ex) { throw Lost(ex); }
    }

    static MetadataLostException Lost(Exception cause)
    {
        FileOps.LogQuiet("obrót: metadanych nie da się zachować, plik bez zmian", cause);
        return new MetadataLostException(T("Tego zdjęcia nie da się obrócić bez utraty jego danych (data zrobienia, GPS, aparat). Plik został bez zmian."));
    }

    /// <summary>Writes the new file atomically (temp file next to it, then replace: nothing half-written, no temp file
    /// left on failure) and keeps the original's creation date and marks (e.g. hidden).</summary>
    static void Replace(string path, byte[] data)
    {
        var created = File.GetCreationTimeUtc(path);
        var marks = File.GetAttributes(path);
        FileOps.WriteAtomic(path, data);
        try { File.SetCreationTimeUtc(path, created); } catch { }
        try { File.SetAttributes(path, marks); } catch { }
    }

    // ------------------------------------------------------------ JPEG re-encode keeping the surrounding data

    internal static void ReencodeJpeg(string path, int orientation, bool clockwise)
    {
        var orig = File.ReadAllBytes(path);
        var frame = Decode(orig);
        var rotated = Rotated(frame, orientation, clockwise);
        var picture = Encode(new JpegBitmapEncoder { QualityLevel = 95 }, BitmapFrame.Create(rotated));
        // a structure that is not understood (or an Orientation tag that can't be set): WIC's own metadata copy,
        // without the data appended after the picture
        var data = Splice(orig, picture, rotated.PixelWidth, rotated.PixelHeight)
                   ?? EncodeWithMetadata(frame, rotated, new JpegBitmapEncoder { QualityLevel = 95 }, "/app1/ifd/{ushort=274}", keepRequired: true);
        Replace(path, data);
    }

    internal sealed record JpegLayout(List<(int Start, int Len)> Apps, int BodyStart, int End);

    /// <summary>
    /// Walks the JPEG's segments: APPn/COM segments before the picture data, where the first other segment starts, and
    /// where the image ends (after EOI; anything after that is appended data). Null when the structure is not understood.
    /// </summary>
    internal static JpegLayout? Layout(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        var apps = new List<(int, int)>();
        int bodyStart = -1;
        int pos = 2;
        while (pos + 1 < b.Length)
        {
            if (b[pos] != 0xFF) return null;
            if (b[pos + 1] == 0xFF) { pos++; continue; } // fill byte
            int m = b[pos + 1];
            if (m == 0xD9) return bodyStart < 0 ? null : new JpegLayout(apps, bodyStart, pos + 2);
            if (m is >= 0xD0 and <= 0xD7 or 0x01) { pos += 2; continue; } // markers without a length
            if (pos + 4 > b.Length) return null;
            int len = b[pos + 2] << 8 | b[pos + 3];
            int end = pos + 2 + len;
            if (len < 2 || end > b.Length) return null;
            bool app = m is >= 0xE0 and <= 0xEF or 0xFE;
            if (bodyStart < 0)
            {
                if (app) apps.Add((pos, end - pos));
                else bodyStart = pos;
            }
            pos = end;
            if (m == 0xDA)
            {
                // entropy-coded data: up to the next marker that is not a stuffed 0xFF00 or a restart marker
                while (true)
                {
                    if (pos + 1 >= b.Length) return null;
                    if (b[pos] == 0xFF && b[pos + 1] != 0x00 && b[pos + 1] is not (>= 0xD0 and <= 0xD7)) break;
                    pos++;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The new picture with the original's APP segments (EXIF Orientation → 1 and pixel dimensions updated, XMP
    /// orientation → 1) and the original's appended data. Null when it can't be done safely.
    /// </summary>
    internal static byte[]? Splice(byte[] orig, byte[] picture, int width, int height)
    {
        var o = Layout(orig);
        var n = Layout(picture);
        if (o == null || n == null) return null;
        using var ms = new MemoryStream(orig.Length + picture.Length);
        ms.Write([0xFF, 0xD8]);
        int oldMpf = -1, newMpf = -1;
        foreach (var (start, len) in o.Apps)
        {
            var seg = orig.AsSpan(start, len).ToArray();
            if (IsExif(seg) && !PatchExif(seg, 1, width, height)) return null; // never keep a stale orientation
            if (IsXmp(seg)) seg = XmpOrientationOne(seg);
            if (IsMpf(seg)) { oldMpf = start + 8; newMpf = (int)ms.Position + 8; }
            ms.Write(seg);
        }
        ms.Write(picture.AsSpan(n.BodyStart, n.End - n.BodyStart));
        int newEnd = (int)ms.Position;
        ms.Write(orig.AsSpan(o.End));
        var result = ms.ToArray();
        // MPF (Ultra HDR gain map, multi-picture): offsets of the appended images are counted from the MPF header
        if (oldMpf >= 0) PatchMpf(result, newMpf, newEnd, delta: (newEnd - o.End) - (newMpf - oldMpf), oldImageEndRel: o.End - oldMpf);
        return result;
    }

    static bool HasId(byte[] seg, int marker, string id) =>
        seg.Length >= 4 + id.Length && seg[1] == marker && Encoding.ASCII.GetString(seg, 4, id.Length) == id;

    static bool IsExif(byte[] seg) => seg.Length >= 18 && HasId(seg, 0xE1, "Exif\0");
    static bool IsXmp(byte[] seg) => HasId(seg, 0xE1, "http://ns.adobe.com/xap/1.0/\0");
    static bool IsMpf(byte[] seg) => seg.Length >= 16 && HasId(seg, 0xE2, "MPF\0");

    /// <summary>tiff:Orientation in XMP → 1 (one digit for another: the segment keeps its length).</summary>
    static byte[] XmpOrientationOne(byte[] seg)
    {
        var s = Encoding.Latin1.GetString(seg);
        var r = Regex.Replace(s, @"(tiff:Orientation\s*=\s*[""'])[1-8]([""'])", "${1}1$2");
        r = Regex.Replace(r, @"(<tiff:Orientation>\s*)[1-8](\s*</tiff:Orientation>)", "${1}1$2");
        return r.Length == s.Length ? Encoding.Latin1.GetBytes(r) : seg;
    }

    // ------------------------------------------------------------ EXIF / MPF (TIFF structures inside a segment)

    /// <summary>A TIFF block (EXIF, MPF) at <c>b[tiff..end)</c>; every offset is checked against these bounds.</summary>
    readonly struct Tiff(byte[] b, int tiff, int end)
    {
        public readonly bool Le = tiff < end && b[tiff] == (byte)'I';
        public int U16(int o) => Le ? b[o] | b[o + 1] << 8 : b[o] << 8 | b[o + 1];
        public long U32(int o) => Le ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24)
                                     : (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        public void W16(int o, int v) { if (Le) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); } else { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; } }
        public void W32(int o, long v)
        {
            if (Le) { W16(o, (int)(v & 0xFFFF)); W16(o + 2, (int)(v >> 16 & 0xFFFF)); }
            else { W16(o, (int)(v >> 16 & 0xFFFF)); W16(o + 2, (int)(v & 0xFFFF)); }
        }

        public bool Valid => tiff >= 0 && tiff + 8 <= end && end <= b.Length
                             && (b[tiff] == 'I' && b[tiff + 1] == 'I' || b[tiff] == 'M' && b[tiff + 1] == 'M');

        /// <summary>Absolute position of a TIFF-relative offset when [it, it+len) lies inside the block; else -1.</summary>
        public int At(long rel, long len) => rel >= 8 && len >= 0 && tiff + rel + len <= end ? (int)(tiff + rel) : -1;

        public int FirstIfd => At(U32(tiff + 4), 2);

        /// <summary>Absolute position of the 12-byte entry with this tag in the IFD at <paramref name="ifd"/>, or -1.</summary>
        public int Entry(int ifd, int tag)
        {
            if (ifd < 0 || ifd + 2 > end) return -1;
            int n = U16(ifd);
            for (int i = 0; i < n; i++)
            {
                int e = ifd + 2 + i * 12;
                if (e + 12 > end) return -1;
                if (U16(e) == tag) return e;
            }
            return -1;
        }

        /// <summary>
        /// Sets the Orientation entry, always written back as the SHORT the EXIF standard asks for: some programs (e.g.
        /// Facebook screenshots on Samsung phones) store it as a LONG, which the WebView, Windows and other viewers ignore
        /// (the preview stayed unturned while the thumbnail turned). Same 12 bytes, nothing else moves.
        /// </summary>
        public bool SetOrientation(int entry, int value)
        {
            if (U32(entry + 4) != 1 || U16(entry + 2) is not (3 or 4 or 8 or 9)) return false;
            W16(entry + 2, 3);
            W32(entry + 8, 0);
            W16(entry + 8, value);
            return true;
        }

        /// <summary>Sets a single SHORT / LONG (or signed) value stored in the entry itself. False if it is not one.</summary>
        public bool Set(int entry, long value)
        {
            if (U32(entry + 4) != 1) return false;
            switch (U16(entry + 2))
            {
                case 3 or 8: W16(entry + 8, (int)value); return true;
                case 4 or 9: W32(entry + 8, value); return true;
                default: return false;
            }
        }
    }

    /// <summary>EXIF segment (FF E1 len "Exif\0\0" TIFF…): Orientation and, when given, the pixel dimensions.
    /// False when there is an Orientation tag that can't be set.</summary>
    static bool PatchExif(byte[] seg, int orientation, int width = 0, int height = 0) => PatchTiff(seg, 10, orientation, width, height);

    /// <summary>The same for the TIFF block that starts at <paramref name="tiff"/> and ends with the array.</summary>
    static bool PatchTiff(byte[] seg, int tiff, int orientation, int width, int height)
    {
        var t = new Tiff(seg, tiff, seg.Length);
        if (!t.Valid) return false;
        int ifd0 = t.FirstIfd;
        int or = t.Entry(ifd0, 0x0112);
        if (or >= 0 && !t.SetOrientation(or, orientation)) return false;
        if (width > 0)
        {
            int ptr = t.Entry(ifd0, 0x8769);
            int exif = ptr >= 0 ? t.At(t.U32(ptr + 8), 2) : -1;
            int ew = t.Entry(exif, 0xA002), eh = t.Entry(exif, 0xA003);
            if (ew >= 0 && eh >= 0) { t.Set(ew, width); t.Set(eh, height); }
        }
        return true;
    }

    /// <summary>Moves the offsets of the images appended after the primary one by <paramref name="delta"/> and sets the
    /// primary image's new size (MP Entry list, tag 0xB002 of the MP Index IFD).</summary>
    static void PatchMpf(byte[] b, int tiff, int primaryEnd, int delta, int oldImageEndRel)
    {
        try
        {
            int segEnd = tiff - 8 + 2 + (b[tiff - 6] << 8 | b[tiff - 5]);
            var t = new Tiff(b, tiff, segEnd);
            if (!t.Valid) return;
            int e = t.Entry(t.FirstIfd, 0xB002);
            if (e < 0) return;
            long count = t.U32(e + 4);
            if (count < 16 || count % 16 != 0) return;
            int list = t.At(t.U32(e + 8), count);
            if (list < 0) return;
            for (int i = 0; i < count / 16; i++)
            {
                int item = list + i * 16;
                long off = t.U32(item + 8);
                if (off == 0) t.W32(item + 4, primaryEnd); // the primary image: from SOI to its EOI
                else if (off >= oldImageEndRel) t.W32(item + 8, off + delta);
            }
        }
        catch { /* leave it as it was */ }
    }

    /// <summary>
    /// Writes the Orientation tag into a JPEG that has none (or whose EXIF lies beyond the part read for the in-place
    /// patch), without touching the picture: a file without EXIF gets a small EXIF block with only the Orientation
    /// (after the JFIF block, if any); an EXIF block without the tag gets a new IFD0 = the old entries + Orientation,
    /// added at the end of the block (all other offsets stay valid, the date, GPS, camera… stay). False when the
    /// structure is not understood, an MPF block (multi-picture offsets) would move, or the block would grow too big.
    /// </summary>
    internal static bool AddJpegOrientation(string path, int orientation)
    {
        byte[] data;
        try
        {
            var b = File.ReadAllBytes(path);
            if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return false;
            int pos = 2, insertAt = 2, exifStart = -1, exifEnd = -1;
            bool mpfBefore = false;
            while (true)
            {
                if (pos + 4 > b.Length || b[pos] != 0xFF) return false;
                int m = b[pos + 1];
                if (m == 0xFF) { pos++; continue; }
                if (m is 0xDA or 0xD9) break; // picture data starts (tables and the frame header before it are walked too)
                int len = b[pos + 2] << 8 | b[pos + 3];
                int end = pos + 2 + len;
                if (len < 2 || end > b.Length) return false;
                if (m == 0xE0 && pos == 2) insertAt = end; // JFIF stays first
                if (m == 0xE1 && len >= 16 && b.AsSpan(pos + 4, 6).SequenceEqual("Exif\0\0"u8)) { exifStart = pos; exifEnd = end; break; }
                if (m == 0xE2 && len >= 8 && b.AsSpan(pos + 4, 4).SequenceEqual("MPF\0"u8)) mpfBefore = true;
                pos = end;
            }

            byte[] seg;
            int from, to;
            if (exifStart < 0)
            {
                // a new EXIF block (little-endian TIFF): header, IFD0 with one entry, no next IFD
                byte[] tiff = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
                seg = [0xFF, 0xE1, 0, (byte)(2 + 6 + tiff.Length), .. "Exif\0\0"u8, .. tiff];
                // at the very start (after JFIF): an MPF block comes later and moves together with its pictures (its
                // offsets count from the block itself)
                from = to = insertAt;
            }
            else
            {
                seg = b[exifStart..exifEnd];
                var t = new Tiff(seg, 10, seg.Length);
                if (!t.Valid) return false;
                int ifd0 = t.FirstIfd;
                if (ifd0 < 0) return false;
                int have = t.Entry(ifd0, 0x0112);
                if (have >= 0)
                {
                    if (!t.SetOrientation(have, orientation)) return false; // e.g. stored as text: leave it to the re-encode
                }
                else
                {
                    int n = t.U16(ifd0);
                    if (ifd0 + 2 + n * 12 + 4 > seg.Length) return false;
                    int pad = (seg.Length - 10) % 2; // IFDs start on a word boundary
                    int newIfd = seg.Length + pad;
                    int newEnd = newIfd + 2 + (n + 1) * 12 + 4;
                    if (newEnd - 2 > 0xFFFF) return false;
                    var g = new byte[newEnd];
                    seg.CopyTo(g, 0);
                    var nt = new Tiff(g, 10, g.Length);
                    nt.W16(newIfd, n + 1);
                    int w = newIfd + 2;
                    bool placed = false;
                    for (int i = 0; i < n; i++)
                    {
                        int e = ifd0 + 2 + i * 12;
                        if (!placed && t.U16(e) > 0x0112) { WriteOrientation(nt, w, orientation); w += 12; placed = true; }
                        Array.Copy(seg, e, g, w, 12);
                        w += 12;
                    }
                    if (!placed) { WriteOrientation(nt, w, orientation); w += 12; }
                    Array.Copy(seg, ifd0 + 2 + n * 12, g, w, 4); // the next IFD (thumbnail) as before
                    nt.W32(10 + 4, newIfd - 10);                // the header points to the new IFD0
                    g[2] = (byte)((newEnd - 2) >> 8);
                    g[3] = (byte)(newEnd - 2);
                    // the block grows: an MPF block after it would move away from its pictures
                    if (mpfBefore || MpfAfter(b, exifEnd)) return false;
                    seg = g;
                }
                from = exifStart;
                to = exifEnd;
            }
            data = [.. b.AsSpan(0, from), .. seg, .. b.AsSpan(to)];
        }
        catch (Exception logEx) { FileOps.LogQuiet("obrót: dopisanie orientacji do EXIF", logEx); return false; }
        Replace(path, data); // a file that can't be saved is an error, not a reason to compress it again
        return true;
    }

    static void WriteOrientation(Tiff t, int at, int orientation)
    {
        t.W16(at, 0x0112);
        t.W16(at + 2, 3);       // SHORT
        t.W32(at + 4, 1);       // one value
        t.W32(at + 8, 0);
        t.W16(at + 8, orientation);
    }

    /// <summary>An MPF block (APP2 "MPF\0") among the segments from <paramref name="pos"/> to the picture data (true
    /// also when the segments are not understood).</summary>
    static bool MpfAfter(byte[] b, int pos)
    {
        while (pos + 4 <= b.Length && b[pos] == 0xFF)
        {
            int m = b[pos + 1];
            if (m == 0xFF) { pos++; continue; }
            if (m is 0xDA or 0xD9) return false;
            int len = b[pos + 2] << 8 | b[pos + 3];
            if (m == 0xE2 && len >= 8 && pos + 8 <= b.Length && b.AsSpan(pos + 4, 4).SequenceEqual("MPF\0"u8)) return true;
            pos += 2 + len;
        }
        return true; // not understood: assume the worst
    }

    /// <summary>Changes only the Orientation value in IFD0 of the EXIF block. The file is written anew beside the original
    /// and put in its place, so a power cut can't leave it half-written. Returns false if there is no such tag that can be
    /// set (then the photo needs re-encoding); throws when the file can't be saved.</summary>
    static bool PatchJpegOrientation(string path, int orientation)
    {
        int at = -1;
        var entry = new byte[12];
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buf = new byte[(int)Math.Min(fs.Length, 256 * 1024)];
            fs.ReadExactly(buf);
            if (buf.Length < 4 || buf[0] != 0xFF || buf[1] != 0xD8) return false;
            int pos = 2;
            while (pos + 4 < buf.Length)
            {
                if (buf[pos] != 0xFF) return false;
                int marker = buf[pos + 1];
                if (marker == 0xFF) { pos++; continue; }
                if (marker is 0xDA or 0xD9) return false; // image data starts: no EXIF found
                int len = buf[pos + 2] << 8 | buf[pos + 3];
                int segEnd = pos + 2 + len;
                if (marker == 0xE1 && pos + 18 < buf.Length && Encoding.ASCII.GetString(buf, pos + 4, 4) == "Exif")
                {
                    if (segEnd > buf.Length) return false; // not all read: every offset must stay inside the segment
                    var t = new Tiff(buf, pos + 10, segEnd);
                    if (!t.Valid) return false;
                    int e = t.Entry(t.FirstIfd, 0x0112);
                    if (e < 0 || !t.SetOrientation(e, orientation)) return false;
                    at = e;
                    buf.AsSpan(e, 12).CopyTo(entry); // the whole entry: its type may have changed from LONG to SHORT
                    break;
                }
                pos = segEnd;
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("obrót: odczyt orientacji w EXIF", logEx); return false; }
        if (at < 0) return false;
        var data = File.ReadAllBytes(path);
        entry.CopyTo(data, at);
        Replace(path, data);
        return true;
    }
}
