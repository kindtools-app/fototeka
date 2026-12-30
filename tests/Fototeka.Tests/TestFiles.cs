using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka.Tests;

/// <summary>Builds small test images / videos on disk in a per-test temp folder.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"));

    /// <summary>&lt;repo&gt;\.test-tmp\tests (C: is nearly full); the system temp folder when the repo is not found.</summary>
    public static readonly string Root = FindRoot();

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(System.IO.Path.Combine(d.FullName, "Fototeka.slnx")))
                return System.IO.Path.Combine(d.FullName, ".test-tmp", "tests");
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fototeka-tests");
    }

    public TempDir() => Directory.CreateDirectory(Path);

    public string Sub(params string[] parts)
    {
        var p = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

public static class TestFiles
{
    /// <summary>A folder with copies as Fototeka up to 1.6.1 made it, with its marker file.</summary>
    public static string OldCopies(string parent, string name, params string[] photos)
    {
        var dir = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(dir, Albums.Marker), "Kopie zdjęć zrobione w Fototece.");
        foreach (var p in photos) File.Copy(p, Path.Combine(dir, Path.GetFileName(p)));
        return dir;
    }

    /// <summary>A JPEG (w × h, solid colour) with EXIF date / camera / optional GPS written by WIC.</summary>
    public static string Jpeg(string path, int w = 64, int h = 32, DateTime? taken = null, (double Lat, double Lon)? gps = null, byte shade = 120)
    {
        var px = new byte[w * h * 3];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(shade + i % 7);
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, px, w * 3);
        var md = new BitmapMetadata("jpg");
        md.SetQuery("/app1/ifd/{ushort=271}", "TestMake");
        md.SetQuery("/app1/ifd/{ushort=272}", "Cam 1");
        if (taken is { } t) md.SetQuery("/app1/ifd/exif/{ushort=36867}", t.ToString("yyyy:MM:dd HH:mm:ss"));
        if (gps is { } g)
        {
            md.SetQuery("/app1/ifd/gps/{ushort=0}", new byte[] { 2, 2, 0, 0 });
            md.SetQuery("/app1/ifd/gps/{ushort=1}", g.Lat >= 0 ? "N" : "S");
            md.SetQuery("/app1/ifd/gps/{ushort=2}", Rat(g.Lat));
            md.SetQuery("/app1/ifd/gps/{ushort=3}", g.Lon >= 0 ? "E" : "W");
            md.SetQuery("/app1/ifd/gps/{ushort=4}", Rat(g.Lon));
        }
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(src, null, md, null));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    static ulong[] Rat(double v)
    {
        v = Math.Abs(v);
        int d = (int)v;
        double mf = (v - d) * 60;
        int m = (int)mf;
        double s = (mf - m) * 60;
        return [(ulong)(uint)d | (1UL << 32), (ulong)(uint)m | (1UL << 32), (ulong)(uint)Math.Round(s * 1000) | (1000UL << 32)];
    }

    /// <summary>Inserts an extra EXIF APP1 with only IFD0/Orientation right after SOI (like phone cameras write it).</summary>
    public static string WithOrientationTag(string jpegPath, int orientation = 1, bool bigEndian = false)
    {
        var d = File.ReadAllBytes(jpegPath);
        using var ms = new MemoryStream();
        void U16(int v) { if (bigEndian) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); } else { ms.WriteByte((byte)v); ms.WriteByte((byte)(v >> 8)); } }
        void U32(int v) { if (bigEndian) { U16(v >> 16); U16(v & 0xFFFF); } else { U16(v & 0xFFFF); U16(v >> 16); } }
        ms.Write(bigEndian ? "MM"u8 : "II"u8);
        U16(42); U32(8); U16(1);
        U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);
        U32(0);
        var tiff = ms.ToArray();
        var app1 = new List<byte> { 0xFF, 0xE1 };
        int len = 2 + 6 + tiff.Length;
        app1.Add((byte)(len >> 8)); app1.Add((byte)len);
        app1.AddRange("Exif\0\0"u8.ToArray());
        app1.AddRange(tiff);
        var outBytes = d.Take(2).Concat(app1).Concat(d.Skip(2)).ToArray();
        File.WriteAllBytes(jpegPath, outBytes);
        return jpegPath;
    }

    public static byte[] Box(string type, byte[] payload)
    {
        var b = new byte[8 + payload.Length];
        int size = b.Length;
        b[0] = (byte)(size >> 24); b[1] = (byte)(size >> 16); b[2] = (byte)(size >> 8); b[3] = (byte)size;
        Encoding.Latin1.GetBytes(type).CopyTo(b, 4);
        payload.CopyTo(b, 8);
        return b;
    }

    /// <summary>Minimal MP4 structure: ftyp + moov(udta(©xyz)) + mdat.</summary>
    public static byte[] Mp4(string? iso6709 = null)
    {
        var udta = Array.Empty<byte>();
        if (iso6709 != null)
        {
            var s = Encoding.ASCII.GetBytes(iso6709);
            var xyz = new byte[4 + s.Length];
            xyz[0] = (byte)(s.Length >> 8); xyz[1] = (byte)s.Length; xyz[2] = 0x15; xyz[3] = 0xC7;
            s.CopyTo(xyz, 4);
            udta = Box("udta", Box("©xyz", xyz));
        }
        var moov = Box("moov", udta.Length > 0 ? udta : Box("mvhd", new byte[100]));
        return [.. Box("ftyp", "mp42\0\0\0\0mp42isom"u8.ToArray()), .. moov, .. Box("mdat", new byte[256])];
    }
}
