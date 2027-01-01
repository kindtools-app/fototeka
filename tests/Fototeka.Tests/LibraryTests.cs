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

    /// <summary>1.7.1: a photo held by another program during a scan stayed without its date and place for good.</summary>
    [Fact]
    public void A_photo_that_could_not_be_read_is_read_by_the_next_scan()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var f = Path.Combine(lib.Path, "a.jpg");
        TestFiles.Jpeg(f, taken: new DateTime(2022, 7, 1, 10, 20, 30), gps: (50.0614, 19.9366));
        Library l;
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) l = Scan(data.Path, lib.Path);
        Assert.Null(Assert.Single(l.All).M.Taken);           // it is shown anyway

        l = Scan(data.Path, lib.Path);                       // the program started again: what it remembered comes from the disk
        Assert.Equal("2022-07-01T10:20:30", Assert.Single(l.All).M.Taken);
        Assert.Equal(50.0614, l.All.Single().M.Lat!.Value, 3);
    }

    /// <summary>Photos that lost their date this way in 1.7.0 get it back; a damaged file is not read again at every scan.</summary>
    [Fact]
    public void An_empty_entry_of_an_older_version_is_read_once_more()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        string good = Path.Combine(lib.Path, "a.jpg"), bad = Path.Combine(lib.Path, "b.jpg");
        TestFiles.Jpeg(good, taken: new DateTime(2022, 7, 1, 10, 20, 30));
        File.WriteAllText(bad, "to nie jest zdjęcie");
        Meta Old(string f) => new(new FileInfo(f).Length, File.GetLastWriteTimeUtc(f).Ticks, null, null, null, null, 1, 0, 0);
        File.WriteAllText(Path.Combine(data.Path, "meta-cache-v3.json"), System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, Meta> { [good] = Old(good), [bad] = Old(bad) },
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));

        var l = Scan(data.Path, lib.Path);
        Assert.Equal("2022-07-01T10:20:30", l.All.Single(p => p.Name == "a.jpg").M.Taken);
        var m = l.All.Single(p => p.Name == "b.jpg").M;
        l.StartScan();
        WaitScan(l);
        Assert.Same(m, l.All.Single(p => p.Name == "b.jpg").M); // from memory, not read again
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
    public void A_folder_kept_for_good_is_remembered_also_after_a_restart_and_the_drives_return()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var drive = lib.Sub("drive");
        var other = lib.Sub("other");
        TestFiles.Jpeg(Path.Combine(drive, "IMG.jpg"));
        var l = Scan(data.Path, drive, other);
        var hidden = drive + "-unplugged";
        Directory.Move(drive, hidden); // "unplug" the drive
        Assert.Empty(l.KeptRoots());

        l.KeepRoots([drive.ToUpperInvariant(), Path.Combine(lib.Path, "not-selected")]);
        Assert.Equal(new[] { drive }, l.KeptRoots());

        var again = new Library(data.Path);
        Assert.Equal(new[] { drive }, again.KeptRoots());
        Assert.Equal(new[] { drive }, again.CheckMissingRoots()); // still reported: Settings shows it as away

        Directory.Move(hidden, drive);
        again.StartScan();
        WaitScan(again);
        Assert.Single(again.All);
        Assert.Equal(new[] { drive }, again.KeptRoots()); // the next unplugging is quiet too

        again.SetRoots([other]);
        Assert.Empty(again.KeptRoots());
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

    static string? TakenOf(string path) => Library.ReadMeta(path, 1, 1).Taken;

    // a scan of an old print keeps the date written in it; only 1 January 1970 (an empty clock) is no date, and then the next one
    // in the file counts: taken → digitized → changed
    [Theory]
    [InlineData("1955:07:14 00:00:00", null, null, "1955-07-14T00:00:00")]
    [InlineData("1899:12:31 10:00:00", null, null, "1899-12-31T10:00:00")]
    [InlineData("1970:01:02 00:00:00", null, null, "1970-01-02T00:00:00")]
    [InlineData("1970:01:01 00:00:00", null, null, null)]
    [InlineData("1970:01:01 01:00:00", "2015:06:01 12:00:00", "2020:01:01 08:00:00", "2015-06-01T12:00:00")]
    [InlineData("1970:01:01 00:00:00", "1970:01:01 00:00:00", "2020:02:03 08:00:00", "2020-02-03T08:00:00")]
    [InlineData("0001:01:01 00:00:00", "2015:06:01 12:00:00", null, "2015-06-01T12:00:00")]
    [InlineData("0000:00:00 00:00:00", "2015:06:01 12:00:00", null, "2015-06-01T12:00:00")]
    [InlineData("1955:07:14 00:00:00", "2019:03:03 09:00:00", "2020:01:01 08:00:00", "1955-07-14T00:00:00")]
    [InlineData("2099:01:01 00:00:00", "2015:06:01 12:00:00", null, "2015-06-01T12:00:00")]
    public void The_date_taken_is_the_first_one_that_makes_sense(string? original, string? digitized, string? changed, string? expected)
    {
        using var dir = new TempDir();
        var ex = new ImageMagick.ExifProfile();
        if (original != null) ex.SetValue(ImageMagick.ExifTag.DateTimeOriginal, original);
        if (digitized != null) ex.SetValue(ImageMagick.ExifTag.DateTimeDigitized, digitized);
        if (changed != null) ex.SetValue(ImageMagick.ExifTag.DateTime, changed);
        using var img = new ImageMagick.MagickImage(ImageMagick.MagickColors.Gray, 32, 32);
        img.SetProfile(ex);
        var f = Path.Combine(dir.Path, "a.jpg");
        File.WriteAllBytes(f, img.ToByteArray(ImageMagick.MagickFormat.Jpeg));
        Assert.Equal(expected, TakenOf(f));
    }

    // the clock in a film's header: zero (1904, in some time zone 1903) is no date
    [Theory]
    [InlineData(0u, false)]
    [InlineData(2082844800u, false)] // 1 January 1970
    [InlineData(3700000000u, true)]  // 2021
    public void An_empty_clock_in_a_film_is_no_date(uint seconds, bool dated)
    {
        using var dir = new TempDir();
        var mvhd = new byte[100];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(4), seconds);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 1000);
        var f = Path.Combine(dir.Path, "a.mp4");
        File.WriteAllBytes(f, [.. TestFiles.Box("ftyp", System.Text.Encoding.ASCII.GetBytes("mp42\0\0\0\0mp42isom")), .. TestFiles.Box("moov", TestFiles.Box("mvhd", mvhd))]);
        Assert.Equal(dated, Library.ReadVideoMeta(f, 1, 1).Taken != null);
    }

    // two identical photos: one turned is no copy any more; turned back (the same bytes again) it is one, without a new scan
    [Fact]
    public void Copy_turned_and_turned_back_is_a_copy_again()
    {
        using var lib = new TempDir();
        using var data = new TempDir();
        var a = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(lib.Path, "a.jpg"), 64, 32));
        var b = Path.Combine(lib.Path, "b.jpg");
        File.Copy(a, b);
        var l = Scan(data.Path, lib.Path);
        System.Text.Json.JsonElement Hashed()
        {
            l.StartHashing();
            var until = DateTime.UtcNow.AddSeconds(60);
            while (true)
            {
                var st = System.Text.Json.JsonSerializer.SerializeToElement(l.HashState());
                if (st.GetProperty("ready").GetBoolean()) return st.GetProperty("groups");
                Assert.True(DateTime.UtcNow < until, "hashing did not finish");
                Thread.Sleep(20);
            }
        }
        void Turn(string f, bool right)
        {
            var p = l.All.Single(x => x.Path == f);
            Rotate.Apply(f, p.M.Or, right, false);
            l.Refresh(p.Id);
        }
        Assert.Equal(1, Hashed().GetArrayLength());
        Turn(b, true);
        Assert.Equal(0, Hashed().GetArrayLength());
        Turn(b, false);
        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
        Assert.Equal(1, Hashed().GetArrayLength());
        Turn(a, true);
        Turn(b, true); // both turned the same way
        Assert.Equal(1, Hashed().GetArrayLength());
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
