using System.Text;

namespace Fototeka;

/// <summary>
/// Motion photos: a JPEG with a short MP4 appended (Samsung "Motion photo", Google "Motion"/MVIMG, PXL_*.MP.jpg).
/// Detection reads only the file's head (XMP) and tail (Samsung SEF trailer); extraction finds the embedded MP4.
/// </summary>
public static class Motion
{
    public static bool LooksLikeMotionPhoto(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            if (fs.Length < 64 * 1024) return false;
            var head = new byte[(int)Math.Min(fs.Length, 128 * 1024)];
            fs.ReadExactly(head);
            var h = Encoding.Latin1.GetString(head);
            // Google / newer Samsung XMP: GCamera:MotionPhoto="1", GCamera:MicroVideo="1", Container items with video/mp4
            if (h.Contains("MotionPhoto=\"1\"") || h.Contains("MicroVideo=\"1\"") || h.Contains("<GCamera:MotionPhoto>1") ||
                h.Contains("MotionPhoto>1<") || (h.Contains("Container:Directory") && h.Contains("video/mp4")))
                return true;
            // Samsung SEF trailer at the end of the file lists "MotionPhoto_Data"
            var tailLen = (int)Math.Min(fs.Length, 64 * 1024);
            fs.Position = fs.Length - tailLen;
            var tail = new byte[tailLen];
            fs.ReadExactly(tail);
            var t = Encoding.Latin1.GetString(tail);
            return t.Contains("MotionPhoto_Data") && t.Contains("SEFT");
        }
        catch { return false; }
    }

    /// <summary>Returns the embedded MP4 as a cached file, or null if none is found.</summary>
    public static string? Extract(string path, string cacheDir, string key)
    {
        var dest = Path.Combine(cacheDir, key + ".mp4");
        if (File.Exists(dest)) { CacheCleaner.Used(dest); return dest; }
        var data = File.ReadAllBytes(path);
        var range = FindMp4(data);
        if (range == null) return null;
        // temp file + rename; a failed write leaves no temp file behind
        FileOps.WriteAtomic(dest, s => s.Write(data, (int)range.Value.Off, (int)range.Value.Len), durable: false);
        return dest;
    }

    static uint Be32(byte[] b, long i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);

    static bool Fourcc(byte[] b, long i)
    {
        for (int k = 0; k < 4; k++)
        {
            var c = b[i + k];
            if (!(c is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9' or (byte)' ' or 0xA9))
                return false;
        }
        return true;
    }

    /// <summary>Finds "....ftyp" after the JPEG data and walks the MP4 boxes to get the exact length.</summary>
    internal static (long Off, long Len)? FindMp4(byte[] b)
    {
        for (long i = 1024; i + 12 < b.Length; i++)
        {
            if (b[i] != 'f' || b[i + 1] != 't' || b[i + 2] != 'y' || b[i + 3] != 'p') continue;
            long off = i - 4;
            var size = Be32(b, off);
            if (size < 12 || size > 256 || !Fourcc(b, i + 4)) continue;

            long pos = off;
            bool moov = false;
            while (pos + 8 <= b.Length)
            {
                long sz = Be32(b, pos);
                if (!Fourcc(b, pos + 4)) break;
                if (sz == 1 && pos + 16 <= b.Length)
                {
                    sz = 0;
                    for (int k = 0; k < 8; k++) sz = sz << 8 | b[pos + 8 + k];
                }
                else if (sz == 0) sz = b.Length - pos;
                if (sz < 8 || sz > b.Length - pos) break; // not pos + sz: a damaged size could wrap round
                if (b[pos + 4] == 'm' && b[pos + 5] == 'o' && b[pos + 6] == 'o' && b[pos + 7] == 'v') moov = true;
                pos += sz;
            }
            if (moov) return (off, pos - off);
        }
        return null;
    }
}
