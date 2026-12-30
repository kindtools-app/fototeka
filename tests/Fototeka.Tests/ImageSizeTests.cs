using System.Buffers.Binary;
using System.IO.Compression;

namespace Fototeka.Tests;

/// <summary>A small file that unpacks into billions of points is refused by the size in its header, before it is decoded.</summary>
public class ImageSizeTests
{
    /// <summary>A PNG that says it is w × h, all black: a few hundred KB at most.</summary>
    static string Png(string path, int w, int h)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var body = new byte[4 + data.Length];
            System.Text.Encoding.ASCII.GetBytes(type, body);
            data.CopyTo(body, 4);
            var n = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(n, data.Length);
            ms.Write(n);
            ms.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(n, Crc(body));
            ms.Write(n);
        }
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, w);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 1; // 1 bit per point, grey
        Chunk("IHDR", head);
        using var z = new MemoryStream();
        using (var d = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) 
        {
            var row = new byte[1 + (w + 7) / 8];
            for (int i = 0; i < h; i++) d.Write(row);
        }
        Chunk("IDAT", z.ToArray());
        Chunk("IEND", []);
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }

    [Fact]
    public void A_picture_larger_than_any_photo_is_refused_before_decoding()
    {
        using var dir = new TempDir();
        var bomb = Png(Path.Combine(dir.Path, "bomba.png"), 60_000, 60_000);
        Assert.Throws<Imaging.TooLargeException>(() => Imaging.Thumbnail(bomb, 320, 1));
        var big = Png(Path.Combine(dir.Path, "duze.png"), 30_000, 30_000); // may be shown, but not turned in memory
        var bytes = File.ReadAllBytes(big);
        Assert.Throws<Imaging.TooLargeException>(() => Rotate.Apply(big, 1, clockwise: true, allowReencode: true));
        Assert.Equal(bytes, File.ReadAllBytes(big));
    }

    [Fact]
    public void Real_photos_and_panoramas_fit()
    {
        Imaging.CheckSize(16_320, 12_240, Rotate.MaxPixels); // a 200-megapixel phone
        Imaging.CheckSize(60_000, 12_000); // a stitched panorama
        Assert.Throws<Imaging.TooLargeException>(() => Imaging.CheckSize(70_000, 10));
    }

    [Fact]
    public void The_log_never_holds_searches_keys_or_map_places()
    {
        Assert.Equal("/api/tile", RequestWatch.LogPath("/api/tile/12/2286/1347"));
        Assert.Equal("/api/thumb/5", RequestWatch.LogPath("/api/thumb/5"));
        Assert.Equal("błąd http://localhost:1/api/thumb/5?v=1&k=… (x)", RequestWatch.LogMessage("błąd http://localhost:1/api/thumb/5?v=1&k=tajny123 (x)"));
    }
}
