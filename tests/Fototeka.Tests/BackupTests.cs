namespace Fototeka.Tests;

/// <summary>Automatic backup: a temp folder plays the memory card / phone.</summary>
public class BackupTests
{
    sealed class FakeProvider : IDeviceProvider
    {
        public List<DeviceInfo> Devices { get; } = [];
        public List<DeviceInfo> List() => [.. Devices];
        public IMediaSource Open(DeviceInfo device, bool forMove) => new DriveSource(device.Root);
    }

    static (TempDir card, string a, string b) Card()
    {
        var card = new TempDir();
        var a = Path.Combine(card.Sub("DCIM", "Camera"), "IMG_A.jpg");
        TestFiles.Jpeg(a, taken: new DateTime(2023, 5, 4, 10, 0, 0), shade: 10);
        var b = Path.Combine(card.Sub("DCIM", "Camera"), "IMG_B.jpg");
        TestFiles.Jpeg(b, shade: 90);
        File.SetLastWriteTime(b, new DateTime(2021, 2, 3, 12, 0, 0));
        File.WriteAllText(Path.Combine(card.Sub("DCIM"), "notes.txt"), "not a photo");
        TestFiles.Jpeg(Path.Combine(card.Sub("Other"), "outside_dcim.jpg"), shade: 150);
        return (card, a, b);
    }

    static BackupProgress Run(string root, BackupConfig cfg, Dictionary<string, string> index)
    {
        var prog = new BackupProgress();
        Backup.Run(new DriveSource(root), cfg, index, () => { }, prog, CancellationToken.None);
        return prog;
    }

    /// <summary>A device where every copy fails (e.g. unplugged) — and which records any delete attempt.</summary>
    sealed class BrokenSource(int files) : IMediaSource
    {
        public int Deletes;
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) =>
            Enumerable.Range(0, files).Select(i => new SourceFile($"DCIM\\IMG_{i}.jpg", $"IMG_{i}.jpg", 10, DateTime.Now, $"h{i}"));
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct) => throw new IOException("urządzenie odłączone");
        public void Delete(SourceFile file) => Deletes++;
    }

    /// <summary>A device that records the order of listing, copying and deleting. <paramref name="storage"/>: a phone's storage
    /// (the first folder of every path), named by the phone.</summary>
    sealed class RecordingSource(int files, string? storage = null) : IMediaSource
    {
        public List<string> Log { get; } = [];
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct)
        {
            for (int i = 0; i < files; i++)
            {
                Log.Add($"list {i}");
                var rel = (storage == null ? "" : storage + "\\") + $"DCIM\\IMG_{i}.jpg";
                yield return new SourceFile(rel, $"IMG_{i}.jpg", 3, new DateTime(2024, 1, 1).AddDays(i), $"{i}");
            }
        }
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
        {
            Log.Add("copy " + file.Handle);
            File.WriteAllBytes(destPath, [1, 2, byte.Parse(file.Handle)]);
        }
        public void Delete(SourceFile file) => Log.Add("delete " + file.Handle);
    }

    [Fact]
    public void The_whole_device_is_listed_before_copying_so_the_size_can_be_checked_first()
    {
        using var dest = new TempDir();
        var src = new RecordingSource(3);
        var prog = new BackupProgress();
        Backup.Run(src, new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None);
        Assert.Equal(["list 0", "list 1", "list 2", "copy 0", "copy 1", "copy 2"], src.Log);
        Assert.Equal(("done", 3, 3, 3), (prog.Phase, prog.Total, prog.Done, prog.Copied));
        Assert.Equal(9, prog.ReadBytes);
        // progress by bytes (the bar moves during one big video): all new bytes known up front, all dealt with at the end
        Assert.Equal((9L, 9L), (prog.TotalBytes, prog.DoneBytes));
        Assert.Null(prog.CurrentTemp);
        Assert.Equal(0, prog.CurrentBytes());
    }

    [Fact]
    public void Move_mode_lists_the_whole_device_before_deleting_anything()
    {
        using var dest = new TempDir();
        var src = new RecordingSource(3);
        Backup.Run(src, new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" }, new(), () => { }, new BackupProgress(), CancellationToken.None);
        // each file is read twice: the copy, then once more to compare bytes before deleting it from the device
        Assert.Equal(["list 0", "list 1", "list 2", "copy 0", "copy 0", "delete 0", "copy 1", "copy 1", "delete 1", "copy 2", "copy 2", "delete 2"], src.Log);
    }

    [Fact]
    public void Files_already_backed_up_do_not_rewrite_the_index()
    {
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        var index = new Dictionary<string, string>();
        Backup.Run(new RecordingSource(45), cfg, index, () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal(45, index.Count);
        int saves = 0;
        var p = new BackupProgress();
        Backup.Run(new RecordingSource(45), cfg, index, () => saves++, p, CancellationToken.None);
        Assert.Equal(45, p.Skipped);
        Assert.Equal(1, saves); // once at the end (it was written every 20 files, skipped ones too)
        Assert.False(Directory.Exists(Path.Combine(dest.Path, Backup.TempFolder)));
    }

    [Fact]
    public void A_phone_that_renames_its_storage_is_not_read_again()
    {
        // the phone names its storage in its own language: "Internal storage" one day, "Pamięć wewnętrzna" the next
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        var index = new Dictionary<string, string>();
        Backup.Run(new RecordingSource(3, "Internal storage"), cfg, index, () => { }, new BackupProgress(), CancellationToken.None);
        var renamed = new RecordingSource(3, "Pamięć wewnętrzna");
        var p = new BackupProgress();
        Backup.Run(renamed, cfg, index, () => { }, p, CancellationToken.None);
        Assert.Equal(["list 0", "list 1", "list 2"], renamed.Log); // nothing read from the phone again
        Assert.Equal((3, 0), (p.Skipped, p.Copied));
        Assert.Equal(3, index.Count); // the index does not grow either
    }

    [Fact]
    public void After_a_storage_rename_move_mode_still_compares_the_bytes_before_deleting()
    {
        using var dest = new TempDir();
        var index = new Dictionary<string, string>();
        Backup.Run(new RecordingSource(2, "Internal storage"), new BackupConfig { Dest = dest.Path, Layout = "flat" }, index, () => { }, new BackupProgress(), CancellationToken.None);
        // a backed-up copy that no longer matches the phone's file: that original must stay on the phone
        File.WriteAllBytes(Path.Combine(dest.Path, index.Values.Single(v => v.Contains("IMG_1"))), [9, 9, 9]);
        var renamed = new RecordingSource(2, "Pamięć wewnętrzna");
        var p = new BackupProgress();
        Backup.Run(renamed, new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" }, index, () => { }, p, CancellationToken.None);
        Assert.Equal(["list 0", "list 1", "copy 0", "delete 0", "copy 1"], renamed.Log);
        Assert.Equal((1, 2, 1), (p.Moved, p.Skipped, p.Failed));
    }

    [Fact]
    public void After_a_storage_rename_the_backed_up_copy_that_still_exists_is_used()
    {
        using var dest = new TempDir();
        var first = new Dictionary<string, string>();
        Backup.Run(new RecordingSource(1, "Internal storage"), new BackupConfig { Dest = dest.Path, Layout = "flat" }, first, () => { }, new BackupProgress(), CancellationToken.None);
        var index = new Dictionary<string, string>
        {
            // an older entry of the same file, first in the index, whose copy is gone (moved away by hand)
            [Backup.Key(new SourceFile("Old name\\DCIM\\IMG_0.jpg", "IMG_0.jpg", 3, new DateTime(2024, 1, 1), "0"))] = "gone\\IMG_0.jpg",
        };
        foreach (var (k, v) in first) index[k] = v;
        var renamed = new RecordingSource(1, "Pamięć wewnętrzna");
        Backup.Run(renamed, new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" }, index, () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal(["list 0", "copy 0", "delete 0"], renamed.Log); // compared with the copy that exists, then moved
    }

    [Fact]
    public void A_card_is_matched_by_its_whole_path()
    {
        // drive letters have no storage name in their paths: a file in another top folder is another file
        using var card = new TempDir();
        using var dest = new TempDir();
        var a = Path.Combine(card.Sub("DCIM", "100CANON"), "IMG_1.jpg");
        TestFiles.Jpeg(a, shade: 40);
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat", Scope = "all" };
        var index = new Dictionary<string, string>();
        Run(card.Path, cfg, index);
        var b = Path.Combine(card.Sub("PRIVATE", "100CANON"), "IMG_1.jpg");
        File.Copy(a, b);
        File.SetLastWriteTime(b, File.GetLastWriteTime(a));
        Run(card.Path, cfg, index);
        Assert.Equal(2, index.Count);
    }

    sealed class LockedPhone : IMediaSource
    {
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) => throw new IOException("Nie można otworzyć urządzenia");
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct) => throw new InvalidOperationException();
        public void Delete(SourceFile file) => throw new InvalidOperationException();
    }

    [Fact]
    public void A_device_that_cannot_be_read_leaves_no_folder_behind()
    {
        using var d = new TempDir();
        var dest = Path.Combine(d.Path, "Kopie");
        Assert.Throws<IOException>(() => Backup.Run(new LockedPhone(), new BackupConfig { Dest = dest }, new(), () => { }, new BackupProgress(), CancellationToken.None));
        Assert.False(Directory.Exists(dest));
    }

    [Fact]
    public void Move_never_deletes_when_destination_has_a_different_file_of_same_name_and_size()
    {
        var (card, a, _) = Card();
        using var _c = card;
        using var dest = new TempDir();
        // same name, same byte length, different pixels
        var other = Path.Combine(dest.Path, "IMG_A.jpg");
        File.WriteAllBytes(other, new byte[new FileInfo(a).Length]);
        var p = Run(card.Path, new BackupConfig { Dest = dest.Path, Mode = "move", Scope = "dcim", Layout = "flat" }, new());
        Assert.Equal(2, p.Copied);                                   // IMG_A copied as "IMG_A (2).jpg", not treated as already there
        Assert.True(File.Exists(Path.Combine(dest.Path, "IMG_A (2).jpg")));
        Assert.True(FileOps.SameContent(Path.Combine(dest.Path, "IMG_A (2).jpg"), Path.Combine(dest.Path, "IMG_A (2).jpg")));
        Assert.Equal(new byte[new FileInfo(other).Length], File.ReadAllBytes(other)); // the other file is untouched
    }

    [Fact]
    public void Many_failures_in_a_row_stop_the_backup_and_delete_nothing()
    {
        using var dest = new TempDir();
        var src = new BrokenSource(500);
        var prog = new BackupProgress();
        int saves = 0;
        var cfg = new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" };
        var ex = Assert.Throws<IOException>(() => Backup.Run(src, cfg, new(), () => saves++, prog, CancellationToken.None));
        Assert.Contains("błędach z rzędu", ex.Message);
        Assert.Equal(20, prog.Done);       // stopped early instead of trying all 500
        Assert.Equal(20, prog.Failed);
        Assert.Equal(0, src.Deletes);      // nothing is deleted from the device when copying fails
        Assert.True(saves >= 1);           // the index is saved even when the backup stops with an error
        Assert.Empty(Directory.GetFiles(dest.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void SameContent_compares_bytes()
    {
        using var d = new TempDir();
        var x = Path.Combine(d.Path, "x"); var y = Path.Combine(d.Path, "y"); var z = Path.Combine(d.Path, "z");
        var data = new byte[200_000]; new Random(1).NextBytes(data);
        File.WriteAllBytes(x, data); File.WriteAllBytes(y, data);
        data[150_000] ^= 1; File.WriteAllBytes(z, data);
        Assert.True(FileOps.SameContent(x, y));
        Assert.False(FileOps.SameContent(x, z));
        Assert.False(FileOps.SameContent(x, Path.Combine(d.Path, "missing")));
    }

    [Fact]
    public void Copies_new_photos_by_date_and_skips_them_next_time()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Mode = "copy", Scope = "dcim", Layout = "month" };
        var index = new Dictionary<string, string>();

        var p1 = Run(card.Path, cfg, index);
        Assert.Equal("done", p1.Phase);
        Assert.Equal(2, p1.Copied);                       // notes.txt and the file outside DCIM are not copied
        Assert.True(File.Exists(Path.Combine(dest.Path, "2023", "2023-05", "IMG_A.jpg"))); // EXIF date
        Assert.True(File.Exists(Path.Combine(dest.Path, "2021", "2021-02", "IMG_B.jpg"))); // no EXIF: file date
        Assert.True(File.Exists(a) && File.Exists(b));   // copy keeps the originals
        Assert.False(Directory.Exists(Path.Combine(dest.Path, Backup.TempFolder)));

        var p2 = Run(card.Path, cfg, index);
        Assert.Equal(0, p2.Copied);
        Assert.Equal(2, p2.Skipped);
        Assert.Equal(2, Directory.GetFiles(dest.Path, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Move_deletes_from_device_only_after_copy()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Mode = "move", Scope = "all", Layout = "flat" };
        var p = Run(card.Path, cfg, new());
        Assert.Equal(3, p.Copied);
        Assert.Equal(3, p.Moved);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(Path.Combine(card.Path, "DCIM", "notes.txt")));  // non-media is never touched
        Assert.Equal(3, Directory.GetFiles(dest.Path).Length);
    }

    [Fact]
    public void Never_overwrites_and_recognises_files_already_in_destination()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        File.Copy(a, Path.Combine(dest.Path, "IMG_A.jpg"));                          // same file already there
        TestFiles.Jpeg(Path.Combine(dest.Path, "IMG_B.jpg"), shade: 250, w: 128);  // different file, same name
        var cfg = new BackupConfig { Dest = dest.Path, Scope = "dcim", Layout = "flat" };
        var p = Run(card.Path, cfg, new());
        Assert.Equal(1, p.Copied);
        Assert.Equal(1, p.Skipped);
        Assert.True(File.Exists(Path.Combine(dest.Path, "IMG_B (2).jpg")));
        Assert.Equal(3, Directory.GetFiles(dest.Path).Length);
    }

    [Fact]
    public void Device_layout_keeps_folders_of_the_device()
    {
        var (card, _, _) = Card();
        using var c = card;
        using var dest = new TempDir();
        Run(card.Path, new BackupConfig { Dest = dest.Path, Scope = "all", Layout = "device" }, new());
        Assert.True(File.Exists(Path.Combine(dest.Path, "DCIM", "Camera", "IMG_A.jpg")));
        Assert.True(File.Exists(Path.Combine(dest.Path, "Other", "outside_dcim.jpg")));
    }

    [Fact]
    public void Plugging_in_a_device_with_auto_backup_starts_it_and_adds_photos_to_library()
    {
        var (card, _, _) = Card();
        using var c = card;
        using var dest = new TempDir();
        using var data = new TempDir();
        var provider = new FakeProvider();
        var dev = new DeviceInfo("drive:TEST", "Karta", "drive", card.Path, "X:");
        var library = new Library(data.Path);
        using var mgr = new DeviceManager(data.Path, provider, library);

        provider.Devices.Add(dev);
        mgr.Poll();                                       // first time seen: not configured yet, nothing happens
        Assert.False(mgr.IsRunning(dev.Id));
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, true, "copy", dest.Path, "dcim", "flat", true)));
        Assert.NotNull(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, null, null, Path.Combine(card.Path, "kopie"), null, null, null))); // not onto the card itself

        provider.Devices.Clear(); mgr.Poll();             // unplugged
        provider.Devices.Add(dev); mgr.Poll();            // plugged in again: auto backup
        var prog = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30));
        Assert.NotNull(prog);
        Assert.Equal("done", prog!.Phase);
        Assert.Equal(2, prog.Copied);
        // the job reports "done" a moment before it adds the folder to the library
        for (int i = 0; i < 250 && !library.Roots.Contains(dest.Path); i++) Thread.Sleep(20);
        Assert.Contains(dest.Path, library.Roots);
        // the scan of the new folder must end before the temp folders are deleted (it writes its cache there)
        for (int i = 0; i < 1500 && library.Scanning; i++) Thread.Sleep(20);

        // settings survive a restart
        using var mgr2 = new DeviceManager(data.Path, provider, null);
        mgr2.Poll();
        Assert.Equal(dest.Path, mgr2.DestOf(dev.Id));
    }

    [Fact]
    public void First_backup_into_a_folder_that_already_holds_the_copies_adds_it_to_library()
    {
        var (card, a, b) = Card();
        using var c = card;
        using var dest = new TempDir();
        using var data = new TempDir();
        File.Copy(a, Path.Combine(dest.Path, Path.GetFileName(a)));
        File.Copy(b, Path.Combine(dest.Path, Path.GetFileName(b)));
        var provider = new FakeProvider();
        var dev = new DeviceInfo("drive:TEST", "Karta", "drive", card.Path, "X:");
        var library = new Library(data.Path);
        using var mgr = new DeviceManager(data.Path, provider, library);

        provider.Devices.Add(dev);
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, true, "copy", dest.Path, "dcim", "flat", true)));
        provider.Devices.Clear(); mgr.Poll();
        provider.Devices.Add(dev); mgr.Poll();            // auto backup: nothing new, both files already there
        var prog = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30));
        Assert.NotNull(prog);
        Assert.Equal("done", prog!.Phase);
        Assert.Equal(0, prog.Copied);
        Assert.Equal(2, prog.Skipped);
        for (int i = 0; i < 250 && !library.Roots.Contains(dest.Path); i++) Thread.Sleep(20);
        Assert.Contains(dest.Path, library.Roots);
        for (int i = 0; i < 1500 && library.Scanning; i++) Thread.Sleep(20);
    }

    // ---- guards that no test noticed when they were reversed on purpose (mutation testing, 2026-12-22)

    /// <summary>A device with one photo; <paramref name="reads"/>: what each reading of it gives (null: the reading fails).</summary>
    sealed class OnePhoto(DateTime modified, params byte[]?[] reads) : IMediaSource
    {
        int _read;
        public int Deletes;
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) => [new SourceFile("DCIM\\IMG_1.jpg", "IMG_1.jpg", 3, modified, "h")];
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
        {
            File.WriteAllBytes(destPath, [9]); // something is on the disk before the cable is pulled out
            File.WriteAllBytes(destPath, reads[Math.Min(_read++, reads.Length - 1)] ?? throw new IOException("kabel"));
        }
        public void Delete(SourceFile file) => Deletes++;
    }

    static readonly DateTime Day = new(2024, 5, 6, 7, 8, 9);

    static string TempIn(string dest) => Path.Combine(dest, Backup.TempFolder);

    [Fact]
    public void A_damaged_second_read_never_deletes_the_copy_that_was_there_before()
    {
        using var dest = new TempDir();
        var mine = Path.Combine(dest.Path, "IMG_1.jpg");
        File.WriteAllBytes(mine, [1, 2, 3]);
        var src = new OnePhoto(Day, [1, 2, 3], [1, 2, 4]); // the comparison before deleting from the device reads it damaged
        var prog = new BackupProgress();
        Backup.Run(src, new BackupConfig { Dest = dest.Path, Layout = "flat", Mode = "move" }, new(), () => { }, prog, CancellationToken.None);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(mine));
        Assert.Equal(0, src.Deletes);
        Assert.Equal((0, 0), (prog.Copied, prog.Moved));
    }

    /// <summary>A memory card keeps local time without the zone: after the clocks change Windows shows all its files an hour off (#83).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_card_is_not_copied_again_after_the_clocks_change(int hours)
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        var index = new Dictionary<string, string>();
        Assert.Equal(2, Run(card.Path, cfg, index).Copied);
        foreach (var f in new[] { a, b }) File.SetLastWriteTimeUtc(f, File.GetLastWriteTimeUtc(f).AddHours(hours));
        var again = Run(card.Path, cfg, index);
        Assert.Equal((0, 2, 0L), (again.Copied, again.Skipped, again.ReadBytes));
        Assert.Equal(2, Directory.EnumerateFiles(dest.Path).Count());
    }

    [Fact]
    public void A_file_changed_by_more_than_the_clock_is_read_again()
    {
        var (card, a, _) = Card();
        using var c = card;
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        var index = new Dictionary<string, string>();
        Run(card.Path, cfg, index);
        File.SetLastWriteTimeUtc(a, File.GetLastWriteTimeUtc(a).AddHours(2));
        var again = Run(card.Path, cfg, index);
        Assert.True(again.ReadBytes > 0);
        Assert.Equal((0, 2), (again.Copied, again.Skipped)); // read, and the same bytes are there already
    }

    [Fact]
    public void A_copy_kept_as_name_2_is_found_when_the_list_of_copied_files_is_gone()
    {
        using var card = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "100"), "IMG_1.jpg"), shade: 10);
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "101"), "IMG_1.jpg"), shade: 90);
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        Assert.Equal(2, Run(card.Path, cfg, new()).Copied);
        var before = Directory.EnumerateFiles(dest.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["IMG_1 (2).jpg", "IMG_1.jpg"], before);
        Assert.Equal(0, Run(card.Path, cfg, new()).Copied);
        Assert.Equal(before, Directory.EnumerateFiles(dest.Path).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Leftovers_of_a_killed_backup_are_cleaned_but_nothing_else()
    {
        using var dest = new TempDir();
        var tmp = Directory.CreateDirectory(TempIn(dest.Path)).FullName;
        string Put(string name, int hoursOld) { var p = Path.Combine(tmp, name); File.WriteAllText(p, "x"); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddHours(-hoursOld)); return p; }
        var old = Put(Guid.NewGuid().ToString("N") + ".jpg", 5);
        var running = Put(Guid.NewGuid().ToString("N") + ".jpg", 0); // another backup is writing it now
        var users = Put("moje zdjęcie.jpg", 5);
        Backup.Run(new OnePhoto(Day, [1, 2, 3]), new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal((false, true, true), (File.Exists(old), File.Exists(running), File.Exists(users)));
    }

    [Fact]
    public void A_failed_read_leaves_no_half_file()
    {
        using var dest = new TempDir();
        var prog = new BackupProgress();
        Backup.Run(new OnePhoto(Day, [null]), new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None);
        Assert.Equal(0, prog.Copied);
        Assert.Empty(Directory.EnumerateFiles(dest.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_copy_keeps_the_date_of_the_file()
    {
        using var dest = new TempDir();
        Backup.Run(new OnePhoto(Day, [1, 2, 3]), new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal(Day, File.GetLastWriteTime(Path.Combine(dest.Path, "IMG_1.jpg")));
    }

    [Fact]
    public void A_device_that_gives_no_date_is_copied_too()
    {
        using var dest = new TempDir();
        var prog = new BackupProgress();
        Backup.Run(new OnePhoto(DateTime.MinValue, [1, 2, 3]), new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None);
        Assert.Equal(1, prog.Copied);
        Assert.True(File.GetLastWriteTime(Path.Combine(dest.Path, "IMG_1.jpg")).Year > 2000);
    }
}
