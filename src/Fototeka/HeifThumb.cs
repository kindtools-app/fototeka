using System.Buffers.Binary;
using System.Text;

namespace Fototeka;

/// <summary>
/// Phone HEIC files carry a small preview (Samsung: 512×384 HEVC) next to the full picture. Decoding the full
/// 12–50 Mpx image takes ~1.5 s of CPU per photo; this finds the embedded thumbnail item and wraps it as a tiny
/// stand-alone HEIC (same HEVC data and properties, including its rotation), which decodes in a few ms.
/// Returns null whenever the file has no usable thumbnail; the caller then decodes the full image.
/// </summary>
public static class HeifThumb
{
    public static byte[]? Extract(string path, int minShortSide)
    {
        try
        {
            using var f = File.OpenRead(path);
            var meta = FindTopBox(f, "meta");
            if (meta == null) return null;
            var m = meta.Value.data;
            var boxes = Children(m, 4); // full box: skip version/flags

            uint primary = 0;
            var types = new Dictionary<uint, string>();
            uint? thumb = null;
            byte[]? ipco = null, ipma = null, iloc = null;
            foreach (var (type, start, len, _) in boxes)
            {
                var b = m.AsSpan(start, len);
                switch (type)
                {
                    case "pitm": primary = b[0] == 0 ? BinaryPrimitives.ReadUInt16BigEndian(b[4..]) : BinaryPrimitives.ReadUInt32BigEndian(b[4..]); break;
                    case "iinf": ReadInfe(b, types); break;
                    case "iref": thumb = ReadThumbRef(b); break;
                    case "iloc": iloc = b.ToArray(); break;
                    case "iprp":
                        foreach (var (t2, s2, l2, _) in Children(m, 0, start, len))
                            if (t2 == "ipco") ipco = m.AsSpan(s2, l2).ToArray();
                            else if (t2 == "ipma") ipma = m.AsSpan(s2, l2).ToArray();
                        break;
                }
            }
            if (thumb is not { } id || !types.TryGetValue(id, out var it) || it != "hvc1" || ipco == null || ipma == null || iloc == null) return null;

            // properties of the thumbnail item (hvcC, ispe, irot, colr …), copied as raw boxes
            var all = Children(ipco, 0).Select(c => (c.type, raw: ipco.AsSpan(c.start - c.head, c.len + c.head).ToArray())).ToList();
            var props = new List<(string type, byte[] raw, bool essential)>();
            foreach (var (idx, essential) in ReadIpma(ipma, id))
                if (idx >= 1 && idx <= all.Count) props.Add((all[idx - 1].type, all[idx - 1].raw, essential));
            if (!props.Any(p => p.type == "hvcC") || props.Count > 127) return null; // the new ipma stores 7-bit indexes
            var ispe = props.FirstOrDefault(p => p.type == "ispe").raw;
            if (ispe != null && ispe.Length >= 20)
            {
                uint w = BinaryPrimitives.ReadUInt32BigEndian(ispe.AsSpan(12)), h = BinaryPrimitives.ReadUInt32BigEndian(ispe.AsSpan(16));
                if (Math.Min(w, h) < minShortSide) return null; // too small for this thumbnail size
            }

            var extents = ReadIloc(iloc, id);
            if (extents == null || extents.Count == 0) return null;
            // a broken file may list thousands of (overlapping) extents: the whole thumbnail is a few hundred KB at most
            const long MaxData = 8_000_000;
            long total = 0;
            using var data = new MemoryStream();
            foreach (var (off, len) in extents)
            {
                total += len;
                if (len <= 0 || total > MaxData || off < 0 || off > f.Length - len) return null; // no off + len overflow
                var buf = new byte[len];
                f.Seek(off, SeekOrigin.Begin);
                f.ReadExactly(buf);
                data.Write(buf);
            }
            return Build(props, data.ToArray());
        }
        catch { return null; }
    }

    // ------------------------------------------------------------ writing the stand-alone HEIC

    static byte[] Build(List<(string type, byte[] raw, bool essential)> props, byte[] data)
    {
        var ftyp = Box("ftyp", Cat(Ascii("heic"), U32(0), Ascii("mif1"), Ascii("heic")));
        var hdlr = Box("hdlr", Cat(U32(0), U32(0), Ascii("pict"), U32(0), U32(0), U32(0), new byte[] { 0 }));
        var pitm = Box("pitm", Cat(U32(0), U16(1)));
        var infe = Box("infe", Cat(new byte[] { 2, 0, 0, 0 }, U16(1), U16(0), Ascii("hvc1"), new byte[] { 0 }));
        var iinf = Box("iinf", Cat(U32(0), U16(1), infe));
        var ipco = Box("ipco", Cat(props.Select(p => p.raw).ToArray()));
        var assoc = props.Select((p, i) => (byte)((p.essential ? 0x80 : 0) | (i + 1))).ToArray();
        var ipma = Box("ipma", Cat(U32(0), U32(1), U16(1), new[] { (byte)assoc.Length }, assoc));
        var iprp = Box("iprp", Cat(ipco, ipma));
        // iloc v0, offset/length 4 bytes, no base offset: the data offset is known once the sizes are
        byte[] Iloc(uint offset) => Box("iloc", Cat(U32(0), new byte[] { 0x44, 0x00 }, U16(1), U16(1), U16(0), U16(1), U32(offset), U32((uint)data.Length)));
        int metaLen = 8 + 4 + hdlr.Length + pitm.Length + iinf.Length + Iloc(0).Length + iprp.Length;
        uint dataOffset = (uint)(ftyp.Length + metaLen + 8);
        var meta = Box("meta", Cat(U32(0), hdlr, pitm, iinf, Iloc(dataOffset), iprp));
        var mdat = Box("mdat", data);
        return Cat(ftyp, meta, mdat);
    }

    static byte[] Box(string type, byte[] body) => Cat(U32((uint)(8 + body.Length)), Ascii(type), body);
    static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
    static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }
    static byte[] U16(ushort v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); return b; }
    static byte[] Cat(params byte[][] parts)
    {
        var r = new byte[parts.Sum(p => p.Length)];
        int o = 0;
        foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
        return r;
    }

    // ------------------------------------------------------------ reading

    static (byte[] data, long pos)? FindTopBox(Stream f, string want)
    {
        var hdr = new byte[16];
        long pos = 0;
        while (pos + 8 <= f.Length)
        {
            f.Seek(pos, SeekOrigin.Begin);
            f.ReadExactly(hdr, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(hdr);
            var type = Encoding.ASCII.GetString(hdr, 4, 4);
            int head = 8;
            if (size == 1) { f.ReadExactly(hdr, 8, 8); size = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8)); head = 16; }
            else if (size == 0) size = f.Length - pos;
            if (size < head) return null;
            if (type == want)
            {
                if (size > 4_000_000) return null;
                var data = new byte[size - head];
                f.ReadExactly(data);
                return (data, pos);
            }
            pos += size;
        }
        return null;
    }

    /// <summary>Child boxes of buf[start .. start+len) after <paramref name="skip"/> bytes: (type, body start, body length).</summary>
    static List<(string type, int start, int len, int head)> Children(byte[] buf, int skip, int start = 0, int len = -1)
    {
        if (len < 0) len = buf.Length - start;
        var r = new List<(string, int, int, int)>();
        int p = start + skip, end = start + len;
        while (p + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(p));
            var type = Encoding.ASCII.GetString(buf, p + 4, 4);
            int head = 8;
            if (size == 1) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(buf.AsSpan(p + 8)); head = 16; }
            else if (size == 0) size = end - p;
            if (size < head || size > end - p) break; // not p + size: a size near the largest number would wrap round
            r.Add((type, p + head, (int)size - head, head));
            p += (int)size;
        }
        return r;
    }

    static void ReadInfe(ReadOnlySpan<byte> iinf, Dictionary<uint, string> types)
    {
        int p = 4 + (iinf[0] == 0 ? 2 : 4);
        while (p + 8 <= iinf.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(iinf[p..]);
            if (size < 8 || p + size > iinf.Length) break;
            var b = iinf.Slice(p + 8, (int)size - 8);
            if (Encoding.ASCII.GetString(iinf.Slice(p + 4, 4)) == "infe" && b[0] >= 2)
            {
                int q = 4;
                uint id = b[0] == 2 ? BinaryPrimitives.ReadUInt16BigEndian(b[q..]) : BinaryPrimitives.ReadUInt32BigEndian(b[q..]);
                q += b[0] == 2 ? 2 : 4;
                q += 2; // protection index
                types[id] = Encoding.ASCII.GetString(b.Slice(q, 4));
            }
            p += (int)size;
        }
    }

    static uint? ReadThumbRef(ReadOnlySpan<byte> iref)
    {
        bool wide = iref[0] != 0;
        int p = 4;
        while (p + 8 <= iref.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(iref[p..]);
            if (size < 8 || p + size > iref.Length) break;
            if (Encoding.ASCII.GetString(iref.Slice(p + 4, 4)) == "thmb")
                return wide ? BinaryPrimitives.ReadUInt32BigEndian(iref[(p + 8)..]) : BinaryPrimitives.ReadUInt16BigEndian(iref[(p + 8)..]);
            p += (int)size;
        }
        return null;
    }

    static List<(int index, bool essential)> ReadIpma(byte[] ipma, uint item)
    {
        var r = new List<(int, bool)>();
        int version = ipma[0];
        bool bigIndex = (ipma[3] & 1) != 0;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(ipma.AsSpan(4));
        int p = 8;
        for (uint i = 0; i < count && p < ipma.Length; i++)
        {
            uint id = version < 1 ? BinaryPrimitives.ReadUInt16BigEndian(ipma.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(ipma.AsSpan(p));
            p += version < 1 ? 2 : 4;
            int n = ipma[p++];
            for (int k = 0; k < n; k++)
            {
                int v = bigIndex ? BinaryPrimitives.ReadUInt16BigEndian(ipma.AsSpan(p)) : ipma[p];
                p += bigIndex ? 2 : 1;
                bool essential = (v & (bigIndex ? 0x8000 : 0x80)) != 0;
                int index = v & (bigIndex ? 0x7FFF : 0x7F);
                if (id == item) r.Add((index, essential));
            }
        }
        return r;
    }

    static List<(long off, long len)>? ReadIloc(byte[] b, uint item)
    {
        int version = b[0];
        int offSize = b[4] >> 4, lenSize = b[4] & 15, baseSize = b[5] >> 4, idxSize = version >= 1 ? b[5] & 15 : 0;
        int p = 6;
        uint count = version < 2 ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p));
        p += version < 2 ? 2 : 4;
        long Read(int size)
        {
            long v = size switch
            {
                0 => 0,
                4 => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p)),
                8 => (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p)),
                _ => throw new InvalidDataException(),
            };
            p += size;
            return v;
        }
        for (uint i = 0; i < count; i++)
        {
            uint id = version < 2 ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p));
            p += version < 2 ? 2 : 4;
            int method = 0;
            if (version >= 1) { method = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)) & 15; p += 2; }
            p += 2; // data reference index
            long baseOff = Read(baseSize);
            int n = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)); p += 2;
            var ext = new List<(long, long)>();
            for (int k = 0; k < n; k++)
            {
                if (idxSize > 0) Read(idxSize);
                long off = Read(offSize), len = Read(lenSize);
                ext.Add((baseOff + off, len));
            }
            if (id == item) return method == 0 ? ext : null; // data inside the meta box (idat): not supported
        }
        return null;
    }
}
