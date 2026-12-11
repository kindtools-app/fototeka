using System.Buffers.Binary;
using System.Text.Json;

namespace Fototeka.Tests;

/// <summary>The grid's "Proporcje" view lays tiles out by the size as shown: rotation applied.</summary>
public class AspectTests
{
    /// <summary>MP4 with one video track of the given size; rotated = the matrix phones write for upright recordings (-90°).</summary>
    static byte[] Video(int w, int h, bool rotated)
    {
        var tkhd = new byte[84];
        tkhd[3] = 7; // flags: enabled, in movie, in preview
        int[] matrix = rotated ? [0, 0x10000, 0, -0x10000, 0, 0, 0, 0, 0x40000000] : [0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000];
        for (int k = 0; k < 9; k++) BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(40 + 4 * k), matrix[k]);
        BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(76), w << 16);
        BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(80), h << 16);
        var mvhd = new byte[100];
        BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(12), 1000); // time scale
        var moov = TestFiles.Box("moov", [.. TestFiles.Box("mvhd", mvhd), .. TestFiles.Box("trak", TestFiles.Box("tkhd", tkhd))]);
        return [.. TestFiles.Box("ftyp", "mp42\0\0\0\0mp42isom"u8.ToArray()), .. moov, .. TestFiles.Box("mdat", new byte[256])];
    }

    [Theory]
    [InlineData(true, 270, 1080, 1920)]   // phone held upright: stored 1920×1080, shown 1080×1920
    [InlineData(false, 0, 1920, 1080)]
    public void A_video_is_measured_as_it_is_shown(bool rotated, int rot, int w, int h)
    {
        using var t = new TempDir();
        var f = Path.Combine(t.Path, "v.mp4");
        File.WriteAllBytes(f, Video(1920, 1080, rotated));
        var m = Library.ReadVideoMeta(f, new FileInfo(f).Length, 0);
        Assert.Equal(rot, m.Rot);
        Assert.Equal((w, h), m.Shown);
    }

    [Fact]
    public void A_photo_turned_by_exif_is_measured_upright()
    {
        using var t = new TempDir();
        var f = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(t.Path, "a.jpg"), 64, 32), orientation: 6);
        var m = Library.ReadMeta(f, new FileInfo(f).Length, 0);
        Assert.Equal((32, 64), m.Shown); // stored 64×32, turned 90° by the tag
    }

    [Fact]
    public void Videos_from_an_older_metadata_cache_are_read_again_for_their_rotation()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var f = Path.Combine(lib.Path, "v.mp4");
        File.WriteAllBytes(f, Video(1920, 1080, rotated: true));
        var fi = new FileInfo(f);
        // what an older version cached: right size and date, so it would be reused, but without the rotation
        var old = new Dictionary<string, Meta> { [f] = new(fi.Length, fi.LastWriteTimeUtc.Ticks, null, null, null, null, 1, 1920, 1080) };
        File.WriteAllText(Path.Combine(data.Path, "meta-cache-v2.json"),
            JsonSerializer.Serialize(old, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        var l = new Library(data.Path);
        l.SetRoots([lib.Path]);
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (l.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);

        var p = Assert.Single(l.All);
        Assert.Equal(270, p.M.Rot);
        Assert.Equal((1080, 1920), p.M.Shown);
    }
}
