namespace Fototeka.Tests;

/// <summary>Similar photos / bursts (Similar.cs).</summary>
public class SimilarTests
{
    static Photo P(int id, string time, int w = 4000, int h = 3000, long size = 1000) =>
        new(id, $@"C:\x\{id}.jpg", $"{id}.jpg", @"C:\x", false, new Meta(size, 1, time, null, null, "Canon", 1, w, h));

    [Fact]
    public void Close_hashes_taken_minutes_apart_form_a_series_with_the_best_shot_suggested()
    {
        ulong a = 0xF0F0_F0F0_F0F0_F0F0UL;
        var items = new List<(Photo, ulong)>
        {
            (P(1, "2025-09-20T14:34:00", size: 900), a),
            (P(2, "2025-09-20T14:34:05", size: 1500), a ^ 0b111),          // 3 bits different: same series, biggest file
            (P(3, "2025-09-20T14:36:00", size: 800), a ^ 0b1),
            (P(4, "2025-09-20T14:34:10"), ~a),                              // taken in between, but a different picture
            (P(5, "2025-09-20T15:30:00"), a),                               // same picture an hour later: not a series
        };
        var g = Assert.Single(SimilarIndex.GroupPhotos(items));
        Assert.Equal([1, 2, 3], g.Ids.Order());
        Assert.Equal(2, g.Best);
    }

    [Fact]
    public void Difference_hash_reacts_to_the_picture_not_to_brightness()
    {
        var ramp = new byte[72];
        for (int y = 0; y < 8; y++) for (int x = 0; x < 9; x++) ramp[y * 9 + x] = (byte)(200 - x * 20);
        var brighter = ramp.Select(v => (byte)Math.Min(255, v + 40)).ToArray();
        var mirrored = new byte[72];
        for (int y = 0; y < 8; y++) for (int x = 0; x < 9; x++) mirrored[y * 9 + x] = ramp[y * 9 + 8 - x];
        Assert.Equal(SimilarIndex.DHash(ramp), SimilarIndex.DHash(brighter));
        Assert.Equal(ulong.MaxValue, SimilarIndex.DHash(ramp));
        Assert.Equal(0UL, SimilarIndex.DHash(mirrored));
    }

    [Fact]
    public void Hash_of_a_real_jpeg_is_stable()
    {
        using var dir = new TempDir();
        var f = TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"), 640, 480, shade: 90);
        var h1 = SimilarIndex.Hash(f);
        Assert.NotNull(h1);
        Assert.Equal(h1, SimilarIndex.Hash(f));
    }
}
