namespace Fototeka.Tests;

/// <summary>Half-made copies left beside the photos when a move or a copy was cut off by a power cut (fototeka#94).</summary>
public class LeftoverTests
{
    static readonly DateTime Now = DateTime.UtcNow;

    static string Make(TempDir dir, string name, double daysOld)
    {
        var f = Path.Combine(dir.Path, name);
        File.WriteAllText(f, name);
        File.SetCreationTimeUtc(f, Now.AddDays(-daysOld));
        File.SetLastWriteTimeUtc(f, Now.AddDays(-daysOld));
        return f;
    }

    [Theory]
    [InlineData("IMG_1.jpg.1a2b3c4d.fototeka.tmp", true)]
    [InlineData("film (2).MP4.00ff00ff.fototeka.tmp", true)]
    [InlineData("IMG_1.jpg", false)]
    [InlineData("IMG_1.jpg.fototeka.tmp", false)]             // no number of ours
    [InlineData("IMG_1.jpg.1a2b3c4.fototeka.tmp", false)]     // too short
    [InlineData("IMG_1.jpg.1a2b3c4d5.fototeka.tmp", false)]   // too long
    [InlineData("IMG_1.jpg.1a2b3c4g.fototeka.tmp", false)]    // not hexadecimal
    [InlineData("IMG_1.jpg.1a2b3c4d.fototeka.tmp.jpg", false)]
    [InlineData("IMG_1.jpg.1a2b3c4d.tmp", false)]
    [InlineData("praca.docx.1a2b3c4d.fototeka.tmp", false)]   // not a photo or a video
    public void Only_our_own_names_count(string name, bool ours) => Assert.Equal(ours, Leftovers.Is(name));

    [Fact]
    public void A_copy_cut_off_has_such_a_name()
    {
        using var dir = new TempDir();
        var from = Make(dir, "a.jpg", 400);
        string? seen = null;
        FileOps.CopyComplete(from, Path.Combine(dir.Path, "b.jpg"), _ => seen = Directory.GetFiles(dir.Path).Single(f => f.EndsWith(".tmp")), default);
        Assert.True(Leftovers.Is(seen!), seen);
    }

    [Fact]
    public void Old_ones_go_to_the_recycle_bin_and_nothing_else()
    {
        using var dir = new TempDir();
        var old = Make(dir, "a.jpg.1a2b3c4d.fototeka.tmp", 3);
        var today = Make(dir, "b.jpg.1a2b3c4d.fototeka.tmp", 0.5);
        var photo = Make(dir, "a.jpg", 3);
        var binned = new List<string>();
        Assert.Equal(1, Leftovers.Clean([old, today, photo], Now, binned.AddRange, _ => true));
        Assert.Equal([old], binned);
    }

    [Fact]
    public void Nothing_goes_from_a_drive_without_a_recycle_bin()
    {
        using var dir = new TempDir();
        var old = Make(dir, "a.jpg.1a2b3c4d.fototeka.tmp", 3);
        Assert.Equal(0, Leftovers.Clean([old], Now, _ => Assert.Fail("Windows would ask to delete it for good"), _ => false));
    }

    [Fact]
    public void The_scan_finds_them_and_never_shows_them()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var left = Make(lib, "a.jpg.1a2b3c4d.fototeka.tmp", 3);
        Make(lib, "a.tmp", 3);
        var l = new Library(data.Path);
        l.SetRoots([lib.Path]);
        var until = DateTime.UtcNow.AddSeconds(30);
        while ((l.ScanGen == 0 || l.Scanning) && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.Empty(l.All);
        Assert.Equal([left], l.LeftCopies);
    }
}

/// <summary>A copy made just now keeps the old date of its photo: its age is counted from when it was made.</summary>
[Collection("FileJobs")]
public class LeftoverRunningTests
{
    [Fact]
    public void A_fresh_copy_of_an_old_photo_stays()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "a.jpg.1a2b3c4d.fototeka.tmp");
        File.WriteAllText(f, "x");
        var now = DateTime.UtcNow;
        Assert.False(Leftovers.IsOld(created: now, written: now.AddYears(-3), now));
        Assert.False(Leftovers.IsOld(created: now.AddYears(-3), written: now, now));
        Assert.True(Leftovers.IsOld(created: now.AddDays(-2), written: now.AddYears(-3), now));
    }

    [Fact]
    public void Nothing_is_touched_while_files_are_being_moved()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "a.jpg.1a2b3c4d.fototeka.tmp");
        File.WriteAllText(f, "x");
        var later = DateTime.UtcNow.AddDays(5);
        using (FileJobs.TryEnter())
            Assert.Equal(0, Leftovers.Clean([f], later, _ => Assert.Fail("a move is running"), _ => true));
        var binned = new List<string>();
        Assert.Equal(1, Leftovers.Clean([f], later, binned.AddRange, _ => true));
        Assert.Equal([f], binned);
    }
}
