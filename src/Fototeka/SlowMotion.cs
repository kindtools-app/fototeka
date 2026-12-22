using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Fototeka;

/// <summary>Reads the boxes of an MP4 / MOV file.</summary>
internal static class Mp4Boxes
{
    /// <summary>(payload start, payload end) of the first child box of the given type inside [start, end).</summary>
    internal static (long Start, long End)? Find(Stream fs, long start, long end, string type)
    {
        foreach (var (t, s, e) in Children(fs, start, end)) if (t == type) return (s, e);
        return null;
    }

    internal static IEnumerable<(string Type, long Start, long End)> Children(Stream fs, long start, long end)
    {
        long pos = start;
        while (pos + 8 <= end)
        {
            var hdr = Read(fs, pos, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(hdr), hlen = 8;
            if (size == 1)
            {
                size = BinaryPrimitives.ReadInt64BigEndian(Read(fs, pos + 8, 8));
                hlen = 16;
            }
            else if (size == 0) size = end - pos;
            if (size < hlen || size > end - pos) yield break;
            yield return (Encoding.Latin1.GetString(hdr, 4, 4), pos + hlen, pos + size);
            pos += size;
        }
    }

    internal static byte[] Read(Stream fs, long pos, int count)
    {
        var b = new byte[count];
        fs.Position = pos;
        fs.ReadExactly(b);
        return b;
    }

    internal static uint Be32(Stream fs, long pos) => BinaryPrimitives.ReadUInt32BigEndian(Read(fs, pos, 4));
}

/// <summary>
/// Slow-motion videos whose sound the phone stretched together with the picture (a low rumble): they start muted.
/// Known by Samsung's SlowMotion_Data mark at the end of the file, or by a recording speed (com.android.capture.fps)
/// at least twice the speed the file plays at. A video with many frames per second that also plays at that speed
/// (iPhone, "120 fps") has normal sound and is not one of them.
/// </summary>
public static class SlowMotion
{
    public static bool HasStretchedSound(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 14);
            if (fs.Length < 16 || Encoding.Latin1.GetString(Mp4Boxes.Read(fs, 4, 4)) != "ftyp") return false;
            var tailLen = (int)Math.Min(fs.Length, 64 * 1024);
            var tail = Mp4Boxes.Read(fs, fs.Length - tailLen, tailLen).AsSpan();
            if (tail.IndexOf("SEFT"u8) >= 0 && tail.IndexOf("SlowMotion_Data"u8) >= 0) return true;

            if (Mp4Boxes.Find(fs, 0, fs.Length, "moov") is not var (ms, me)) return false;
            return CaptureFps(fs, ms, me) is { } recorded && PlaybackFps(fs, ms, me) is { } played && recorded >= 2 * played;
        }
        catch (Exception ex) { FileOps.LogQuiet("rozpoznanie zwolnionego tempa", ex); return false; }
    }

    /// <summary>moov/meta: "keys" lists the names, "ilst" the values under the names' numbers (from 1).</summary>
    static double? CaptureFps(Stream fs, long ms, long me)
    {
        if (Mp4Boxes.Find(fs, ms, me, "meta") is not var (s, e) || e - s < 16) return null;
        if (Encoding.Latin1.GetString(Mp4Boxes.Read(fs, s + 4, 4)) != "hdlr") s += 4; // the ISO form starts with a version
        if (Mp4Boxes.Find(fs, s, e, "keys") is not var (ks, ke) || Mp4Boxes.Find(fs, s, e, "ilst") is not var (vs, ve)) return null;
        int n = 0, wanted = 0;
        foreach (var (_, a, b) in Mp4Boxes.Children(fs, ks + 8, ke))
        {
            n++;
            if (b - a == 23 && Encoding.Latin1.GetString(Mp4Boxes.Read(fs, a, 23)) == "com.android.capture.fps") { wanted = n; break; }
        }
        if (wanted == 0) return null;
        foreach (var (type, a, b) in Mp4Boxes.Children(fs, vs, ve))
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(type)) != wanted) continue;
            if (Mp4Boxes.Find(fs, a, b, "data") is not var (ds, de) || de - ds is < 9 or > 64) return null;
            var kind = Mp4Boxes.Be32(fs, ds);
            var v = Mp4Boxes.Read(fs, ds + 8, (int)(de - ds - 8));
            return kind switch
            {
                23 when v.Length == 4 => BinaryPrimitives.ReadSingleBigEndian(v),
                1 when double.TryParse(Encoding.UTF8.GetString(v), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            };
        }
        return null;
    }

    /// <summary>Frames of the video track per second of its length.</summary>
    static double? PlaybackFps(Stream fs, long ms, long me)
    {
        foreach (var (type, s, e) in Mp4Boxes.Children(fs, ms, me))
        {
            if (type != "trak" || Mp4Boxes.Find(fs, s, e, "mdia") is not var (ds, de)) continue;
            if (Mp4Boxes.Find(fs, ds, de, "hdlr") is not var (hs, _) || Encoding.Latin1.GetString(Mp4Boxes.Read(fs, hs + 8, 4)) != "vide") continue;
            if (Mp4Boxes.Find(fs, ds, de, "mdhd") is not var (ts, _) || Mp4Boxes.Find(fs, ds, de, "minf") is not var (ns, ne)
                || Mp4Boxes.Find(fs, ns, ne, "stbl") is not var (bs, be) || Mp4Boxes.Find(fs, bs, be, "stsz") is not var (zs, _)) return null;
            bool wide = Mp4Boxes.Read(fs, ts, 1)[0] == 1; // version 1: 64-bit times
            double scale = Mp4Boxes.Be32(fs, ts + (wide ? 20 : 12));
            double length = wide ? BinaryPrimitives.ReadUInt64BigEndian(Mp4Boxes.Read(fs, ts + 24, 8)) : Mp4Boxes.Be32(fs, ts + 16);
            double frames = Mp4Boxes.Be32(fs, zs + 8);
            return scale > 0 && length > 0 && frames > 0 ? frames * scale / length : null;
        }
        return null;
    }
}
