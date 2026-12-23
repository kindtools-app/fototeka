namespace Fototeka.Tests;

public class LibraryTests
{
    static Library Scan(string dataDir, params string[] roots)
    {
        var lib = new Library(dataDir);
        lib.SetRoots(roots);
        WaitScan(lib);
        return lib;
    }

    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }

    [Fact]
    public void Scan_reads_exif_date_gps_and_camera()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(lib.Path, "a.jpg"), taken: new DateTime(2022, 7, 1, 10, 20, 30), gps: (50.0614, 19.9366));
        var l = Scan(data.Path, lib.Path);

        var p = Assert.Single(l.All);
        Assert.Equal("2022-07-01T10:20:30", p.M.Taken);
        Assert.Equal(50.0614, p.M.Lat!.Value, 3);
        Assert.Equal(19.9366, p.M.Lon!.Value, 3);
        Assert.Equal("TestMake Cam 1", p.M.Cam);
        Assert.False(p.Video);
    }

    [Fact]
    public void Multiple_roots_nested_roots_and_duplicates_folder()
    {
        using var lib = new TempDir();
        using var other = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(lib.Sub("2020"), "IMG_1.jpg"));
        TestFiles.Jpeg(Path.Combine(lib.Sub("duplicates"), "IMG_1.jpg")); // already moved aside: must be skipped
        TestFiles.Jpeg(Path.Combine(other.Path, "IMG_2.jpg"));
        File.WriteAllText(Path.Combine(other.Path, "notes.txt"), "not a photo");

        // the nested root (lib\2020) must not produce the same file twice
        var l = Scan(data.Path, lib.Path, Path.Combine(lib.Path, "2020"), other.Path);

        Assert.Equal(new[] { "IMG_1.jpg", "IMG_2.jpg" }, l.All.Select(p => p.Name).OrderBy(n => n));
    }

    [Fact]
    public void Missing_roots_are_reported_and_kept()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var gone = Path.Combine(lib.Path, "gone");
        Directory.CreateDirectory(gone);
        var l = Scan(data.Path, lib.Path, gone);
        Directory.Delete(gone);

        var again = new Library(data.Path); // settings are persisted
        Assert.Equal(2, again.Roots.Count);
        // the state poll answers from a cache checked in the background (never waits for an offline network share)
        var until = DateTime.UtcNow.AddSeconds(10);
        while (again.MissingRoots().Length == 0 && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.Equal(new[] { gone }, again.MissingRoots());
        Assert.Equal(new[] { gone }, again.CheckMissingRoots());
        // a scan refreshes it too
        Directory.CreateDirectory(gone);
        again.StartScan();
        WaitScan(again);
        Assert.Empty(again.MissingRoots());
    }

    [Fact]
    public void A_missing_folder_that_comes_back_is_scanned_again_by_itself()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var drive = lib.Sub("drive");
        TestFiles.Jpeg(Path.Combine(drive, "IMG.jpg"));
        Scan(data.Path, drive);
        var hidden = drive + "-unplugged";
        Directory.Move(drive, hidden); // "unplug" the drive

        var l = new Library(data.Path);
        l.StartScan();
        WaitScan(l);
        Assert.Empty(l.All);
        Assert.Equal(new[] { drive }, l.CheckMissingRoots());

        Directory.Move(hidden, drive); // plugged in again: no click on "Odśwież"
        var gen = l.ScanGen;
        var until = DateTime.UtcNow.AddSeconds(30);
        while ((l.ScanGen == gen || l.Scanning) && DateTime.UtcNow < until) { l.MissingRoots(); Thread.Sleep(100); }
        Assert.Empty(l.MissingRoots());
        Assert.Single(l.All);
    }

    [Fact]
    public void Duplicate_rules_and_stable_ids_after_remove()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var a = TestFiles.Jpeg(Path.Combine(lib.Sub("a"), "IMG.jpg"), shade: 10);
        File.Copy(a, Path.Combine(lib.Sub("b"), "IMG.jpg"));        // same name + size + content
        File.Copy(a, Path.Combine(lib.Sub("c"), "kopia.jpg"));      // same content, other name
        TestFiles.Jpeg(Path.Combine(lib.Sub("d"), "IMG.jpg"), 80, 40, shade: 200); // same name, other size
        var l = Scan(data.Path, lib.Path);

        var first = l.All.First(p => p.Dir.EndsWith("\\a"));
        Assert.Equal(2, l.GroupLookup("name")(first).Count);

        l.StartHashing();
        var until = DateTime.UtcNow.AddSeconds(60); // below-normal priority: slow while the computer is busy
        while (l.Hashing && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(l.Hashing, "hashing did not finish");
        var group = Assert.Single(l.ContentGroups());
        Assert.Equal(3, group.Count);
        Assert.Equal(3, l.GroupLookup("content")(first).Count);

        // removing an item keeps the other ids valid
        var ids = l.All.Select(p => p.Id).ToList();
        var gen = l.Gen;
        l.Remove([first.Id]);
        Assert.Null(l.Get(first.Id));
        Assert.NotEqual(gen, l.Gen);
        foreach (var id in ids.Where(i => i != first.Id)) Assert.Equal(id, l.Get(id)!.Id);
    }

    [Fact]
    public void Favorites_persist_and_follow_moves()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var f = TestFiles.Jpeg(Path.Combine(lib.Path, "fav.jpg"));
        var l = Scan(data.Path, lib.Path);
        var p = Assert.Single(l.All);
        l.SetFavorite([p], true);

        var moved = Path.Combine(lib.Sub("x"), "fav.jpg");
        File.Move(f, moved);
        l.MovedFile(f, moved);

        var again = Scan(data.Path, lib.Path);
        var q = Assert.Single(again.All);
        Assert.Equal(moved, q.Path);
        Assert.Contains("f = True", again.ClientItem(q).ToString());
    }

    [Fact]
    public void Refresh_picks_up_rotation()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var f = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(lib.Path, "r.jpg"), 64, 32));
        var l = Scan(data.Path, lib.Path);
        var p = Assert.Single(l.All);
        Assert.Equal(1, p.M.Or);
        Rotate.Apply(f, p.M.Or, true, false);
        var np = l.Refresh(p.Id)!;
        Assert.Equal(6, np.M.Or);
        Assert.Equal(p.Id, np.Id);
        Assert.NotEqual(Library.CacheKey(p), Library.CacheKey(np)); // new thumbnail
    }
}
