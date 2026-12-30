using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka.Tests;

/// <summary>Regression tests for the second review: user lists, scan/rotation race, device backups, rotation re-encode.</summary>
public class SafetyFixTests
{
    static Photo P(string path) =>
        new(0, path, Path.GetFileName(path), Path.GetDirectoryName(path)!, false, new Meta(1, 1, null, null, null, "Canon", 1, 0, 0));

    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }

    // ------------------------------------------------------------ 1: user lists are never replaced by an empty one

    [Fact]
    public void Damaged_favorites_file_is_copied_aside_and_never_overwritten()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "favorites.json");
        File.WriteAllText(file, "[\"C:\\\\x\\\\a.jpg\", zepsute");
        var damaged = File.ReadAllBytes(file);

        var lib = new Library(data.Path);
        var b = P(@"C:\x\b.jpg");
        lib.SetFavorite([b], true);
        Assert.Equal(damaged, File.ReadAllBytes(file));                                  // not replaced by ["b"]
        var bad = Assert.Single(Directory.GetFiles(data.Path, "favorites.json.bad-*"));
        Assert.Equal(damaged, File.ReadAllBytes(bad));
        Assert.True(lib.IsFavorite(b));                                                    // works for this session
        new Library(data.Path);                                                            // next start: no second copy
        Assert.Single(Directory.GetFiles(data.Path, "favorites.json.bad-*"));

        // repaired by hand: the next change goes on top of what the file holds
        File.WriteAllText(file, "[\"C:\\\\x\\\\a.jpg\"]");
        lib.SetFavorite([b], true);
        var again = new Library(data.Path);
        Assert.True(again.IsFavorite(P(@"C:\x\a.jpg")));
        Assert.True(again.IsFavorite(b));
    }

    [Fact]
    public void Locked_lists_are_not_overwritten_and_saved_once_readable_again()
    {
        using var data = new TempDir();
        var others = Path.Combine(data.Path, "others.json");
        var shots = Path.Combine(data.Path, "screenshots.json");
        File.WriteAllText(others, "[\"C:\\\\x\\\\a.jpg\"]");
        File.WriteAllText(shots, "{\"C:\\\\x\\\\a.jpg\":true}");
        Library lib;
        using (new FileStream(others, FileMode.Open, FileAccess.Read, FileShare.None))   // e.g. a backup program holds it
        using (new FileStream(shots, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lib = new Library(data.Path);
            lib.SetOther([P(@"C:\x\b.jpg")], true);
            lib.SetScreenshot([P(@"C:\x\b.jpg")], true);
        }
        Assert.Equal("[\"C:\\\\x\\\\a.jpg\"]", File.ReadAllText(others));
        Assert.Equal("{\"C:\\\\x\\\\a.jpg\":true}", File.ReadAllText(shots));

        lib.SetOther([P(@"C:\x\c.jpg")], true);                                            // readable now: added to it
        lib.SetScreenshot([P(@"C:\x\c.jpg")], true);
        var again = new Library(data.Path);
        Assert.True(again.IsOther(P(@"C:\x\a.jpg")));
        Assert.True(again.IsOther(P(@"C:\x\c.jpg")));
        Assert.True(again.IsScreenshot(P(@"C:\x\a.jpg")));
        Assert.True(again.IsScreenshot(P(@"C:\x\c.jpg")));
    }

    [Fact]
    public void Damaged_settings_keep_their_folder_list_file()
    {
        using var data = new TempDir();
        using var dir = new TempDir();
        var file = Path.Combine(data.Path, "settings.json");
        File.WriteAllText(file, "{\"roots\":[\"D:\\\\Zdjęcia\"");
        var damaged = File.ReadAllBytes(file);
        var lib = new Library(data.Path);
        Assert.Empty(lib.Roots);
        lib.AddRoot(dir.Path);
        WaitScan(lib);
        Assert.Equal(damaged, File.ReadAllBytes(file));
    }

    [Fact]
    public void Damaged_smart_albums_file_is_not_overwritten()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "smart-albums.json");
        File.WriteAllText(file, "[{\"id\":\"1\",\"name\":\"Wakacje\"");
        var damaged = File.ReadAllBytes(file);
        var store = SmartAlbums.Open(data.Path);
        store.Update(list => { list.Clear(); return true; });
        Assert.Equal(damaged, File.ReadAllBytes(file));
        Assert.True(store.Unreadable);
    }

    [Fact]
    public void Missing_list_file_starts_empty_and_is_created()
    {
        using var data = new TempDir();
        var lib = new Library(data.Path);
        lib.SetFavorite([P(@"C:\x\a.jpg")], true);
        Assert.Contains("a.jpg", File.ReadAllText(Path.Combine(data.Path, "favorites.json")));
        Assert.Empty(Directory.GetFiles(data.Path, "*.bad-*"));
    }

    // ------------------------------------------------------------ 2: a rotation during a scan is not undone by it

    [Fact]
    public void Rotation_while_a_scan_runs_is_kept_when_the_scan_finishes()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var f = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(dir.Path, "r.jpg"), 64, 32));
        var lib = new Library(data.Path);
        lib.SetRoots([dir.Path]);
        WaitScan(lib);
        var p = Assert.Single(lib.All);
        bool rotated = false;
        // the scan has read the file (orientation 1) when the user rotates it
        lib.BeforeScanMerge = () =>
        {
            if (rotated) return;
            rotated = true;
            Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, true, false));
            Assert.Equal(6, lib.Refresh(p.Id)!.M.Or);
        };
        lib.StartScan();
        WaitScan(lib);
        Assert.True(rotated);
        Assert.Equal(6, lib.Get(p.Id)!.M.Or);
    }

    // ------------------------------------------------------------ devices

    /// <summary>A device that counts deletes and can run code when a file is read.</summary>
    sealed class Watched(IMediaSource inner) : IMediaSource
    {
        public int Deletes;
        public Action<SourceFile>? OnCopy;
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) => inner.Enumerate(scope, ct);
        public void CopyTo(SourceFile f, string destPath, CancellationToken ct) { OnCopy?.Invoke(f); inner.CopyTo(f, destPath, ct); }
        public void Delete(SourceFile f) { Deletes++; inner.Delete(f); }
    }

    sealed class Provider(Func<DeviceInfo, IMediaSource> open) : IDeviceProvider
    {
        public List<DeviceInfo> Devices { get; } = [];
        public List<DeviceInfo> List() => [.. Devices];
        public IMediaSource Open(DeviceInfo device, bool forMove) => open(device);
    }

    static (TempDir card, string a, string b) Card()
    {
        var card = new TempDir();
        var a = TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "Camera"), "IMG_A.jpg"), shade: 10);
        var b = TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "Camera"), "IMG_B.jpg"), shade: 90);
        return (card, a, b);
    }

    static BackupConfig Cfg(string dest, string mode) => new() { Dest = dest, Mode = mode, Scope = BackupScope.Dcim, Layout = BackupLayout.Flat };

    [Fact]
    public void Switching_to_copy_during_a_move_stops_deleting_at_once()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        bool live = true;
        var src = new Watched(new DriveSource(card.Path));
        src.OnCopy = f => { if (src.Deletes == 1) live = false; }; // the user switches to "Kopiuj" after the first file
        var prog = new BackupProgress();
        Backup.Run(src, Cfg(dest.Path, BackupMode.Move), new(), () => { }, prog, CancellationToken.None, () => live);
        Assert.Equal(2, prog.Copied);           // the copy goes on
        Assert.Equal(1, src.Deletes);           // but nothing more is deleted
        Assert.Equal(1, prog.Moved);
        Assert.Equal(1, new[] { a, b }.Count(File.Exists));
    }

    [Fact]
    public void Device_manager_job_rechecks_the_live_mode_before_deleting()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        using var data = new TempDir();
        DeviceManager? mgr = null;
        var dev = new DeviceInfo("drive:LIVE", "Karta", DeviceInfo.Drive, card.Path, "X:");
        Watched? src = null;
        var provider = new Provider(d =>
        {
            src = new Watched(new DriveSource(d.Root));
            int n = 0;
            // reads: 1 = copy of the first file, 2 = its byte check before deleting, 3 = copy of the second file (switch to Copy here)
            src.OnCopy = f => { if (++n == 3) Assert.Null(mgr!.Configure(new DeviceManager.ConfigRequest(dev.Id, null, BackupMode.Copy, null, null, null, null))); };
            return src;
        });
        provider.Devices.Add(dev);
        using (mgr = new DeviceManager(data.Path, provider, null))
        {
            mgr.Poll();
            Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, BackupMode.Move, dest.Path, BackupScope.Dcim, BackupLayout.Flat, false)));
            Assert.Null(mgr.StartJob(dev.Id));
            var prog = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!;
            Assert.Equal(BackupPhase.Done, prog.Phase);
            Assert.Equal(2, prog.Copied);
            Assert.Equal(1, src!.Deletes);
            Assert.Equal(1, new[] { a, b }.Count(File.Exists));
        }
    }

    [Fact]
    public void Backup_refuses_a_destination_on_the_device_itself()
    {
        var (card, a, b) = Card();
        using var _ = card;
        var dest = Path.Combine(card.Path, "Kopie z urządzeń", "Karta");
        var ex = Assert.Throws<IOException>(() =>
            Backup.Run(new DriveSource(card.Path), Cfg(dest, BackupMode.Move), new(), () => { }, new BackupProgress(), CancellationToken.None));
        Assert.Contains("tym samym urządzeniu", ex.Message);
        Assert.True(File.Exists(a) && File.Exists(b));
        Assert.False(Directory.Exists(dest));

        // the default folder is never on the device's drive (e.g. Fototeka running from that USB stick)
        Assert.False(DeviceManager.DefaultDest("Karta", @"D:\").StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase));
        Assert.False(DeviceManager.DefaultDest("Karta", @"D:\DCIM").StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Drive_listing_skips_our_temp_folder_and_the_destination()
    {
        var (card, _, _) = Card();
        using var c = card;
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", Backup.TempFolder), "0123456789abcdef0123456789abcdef.jpg")); // not hidden
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "Kopie"), "x.jpg"));
        var src = new DriveSource(card.Path) { Exclude = Path.Combine(card.Path, "DCIM", "Kopie") };
        Assert.Equal(["IMG_A.jpg", "IMG_B.jpg"], src.Enumerate(BackupScope.Dcim, CancellationToken.None).Select(f => f.Name).Order());
    }

    [Fact]
    public void Already_backed_up_file_is_deleted_in_move_mode_only_when_its_copy_has_the_same_bytes()
    {
        var (card, a, b) = Card();
        using var _ = card;
        using var dest = new TempDir();
        var index = new Dictionary<string, string>();
        Backup.Run(new DriveSource(card.Path), Cfg(dest.Path, BackupMode.Copy), index, () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal(2, index.Count);

        // the copy of IMG_A changed since (same size, other bytes)
        var copyA = Path.Combine(dest.Path, "IMG_A.jpg");
        var bytes = File.ReadAllBytes(copyA);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(copyA, bytes);

        var src = new Watched(new DriveSource(card.Path));
        var prog = new BackupProgress();
        Backup.Run(src, Cfg(dest.Path, BackupMode.Move), index, () => { }, prog, CancellationToken.None);
        Assert.True(File.Exists(a));            // its only good copy is still on the card
        Assert.False(File.Exists(b));           // identical copy: moved
        Assert.Equal(1, src.Deletes);
        Assert.Equal(1, prog.Failed);
        Assert.Contains("różni się", Assert.Single(prog.Errors));
        Assert.False(Directory.Exists(Path.Combine(dest.Path, Backup.TempFolder))); // the re-read temp files are gone
    }

    [Fact]
    public void Stale_temp_files_of_killed_jobs_are_removed_at_the_next_start()
    {
        var (card, _, _) = Card();
        using var c = card;
        using var dest = new TempDir();
        var tmp = dest.Sub(Backup.TempFolder);
        var old = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".jpg");
        var fresh = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".jpg");
        var foreign = Path.Combine(tmp, "notatki.txt");
        foreach (var f in new[] { old, fresh, foreign }) File.WriteAllText(f, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-3));
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddHours(-3));
        Backup.Run(new DriveSource(card.Path), Cfg(dest.Path, BackupMode.Copy), new(), () => { }, new BackupProgress(), CancellationToken.None);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));        // may belong to a job running right now
        Assert.True(File.Exists(foreign));      // not ours
    }

    [Fact]
    public void Forget_removes_the_backup_index_and_a_new_destination_starts_from_scratch()
    {
        var (card, _, _) = Card();
        using var c = card;
        using var dest = new TempDir();
        using var data = new TempDir();
        var dev = new DeviceInfo("drive:FORGET", "Karta", DeviceInfo.Drive, card.Path, "X:");
        var provider = new Provider(d => new DriveSource(d.Root));
        provider.Devices.Add(dev);
        using var mgr = new DeviceManager(data.Path, provider, null);
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, BackupMode.Copy, dest.Path, BackupScope.Dcim, BackupLayout.Flat, false)));
        Assert.Null(mgr.StartJob(dev.Id));
        Assert.Equal(2, mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!.Copied);
        var indexDir = Path.Combine(data.Path, "backup-index");
        Assert.Single(Directory.GetFiles(indexDir));

        Assert.Null(mgr.Forget(dev.Id));
        Assert.Empty(Directory.GetFiles(indexDir));
        Assert.Null(mgr.DestOf(dev.Id));
    }

    // ------------------------------------------------------------ 9: interrupted data move

    [Fact]
    public async Task Resumed_data_move_also_copies_settings_it_missed_without_overwriting()
    {
        using var root = new TempDir();
        var legacy = root.Sub("old");
        var target = root.Sub("Dane");
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"roots\":[\"D:\\\\Zdjęcia\"]}");
        File.WriteAllText(Path.Combine(legacy, "favorites.json"), "[\"stare\"]");
        Directory.CreateDirectory(Path.Combine(legacy, "backup-index"));
        File.WriteAllText(Path.Combine(legacy, "backup-index", "dev.json"), "x");
        Directory.CreateDirectory(Path.Combine(legacy, "thumbs", "ab"));
        File.WriteAllText(Path.Combine(legacy, "thumbs", "ab", "ab12.jpg"), "jpg");
        // closed right after the marker was written: only a favourites file made by the new start exists
        File.WriteAllText(Path.Combine(target, ".migracja-w-toku"), legacy);
        File.WriteAllText(Path.Combine(target, "favorites.json"), "[\"nowe\"]");

        var heavy = DataLocation.Migrate(legacy, target);
        Assert.NotNull(heavy);
        Assert.Contains("Zdjęcia", File.ReadAllText(Path.Combine(target, "settings.json")));   // before the program starts
        Assert.True(File.Exists(Path.Combine(target, "backup-index", "dev.json")));
        Assert.Equal("[\"nowe\"]", File.ReadAllText(Path.Combine(target, "favorites.json")));  // never overwritten
        await heavy!;
        Assert.True(File.Exists(Path.Combine(target, "thumbs", "ab", "ab12.jpg")));
        Assert.False(File.Exists(Path.Combine(target, ".migracja-w-toku")));
    }

    // ------------------------------------------------------------ 18: rotation by re-encoding

    /// <summary>64×32 grey JPEG: left half dark, right half bright (no metadata).</summary>
    static string HalfJpeg(string path)
    {
        const int w = 64, h = 32;
        var px = new byte[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) px[y * w + x] = (byte)(x < w / 2 ? 20 : 235);
        var enc = new JpegBitmapEncoder { QualityLevel = 95 };
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w)));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    static (int W, int H, byte[] Px) Gray(string path)
    {
        using var fs = File.OpenRead(path);
        var f = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var g = new FormatConvertedBitmap(f, PixelFormats.Gray8, null, 0);
        var px = new byte[g.PixelWidth * g.PixelHeight];
        g.CopyPixels(px, g.PixelWidth, 0);
        return (g.PixelWidth, g.PixelHeight, px);
    }

    [Fact]
    public void Reencode_applies_an_existing_orientation_tag_that_could_not_be_patched()
    {
        using var dir = new TempDir();
        var f = TestFiles.WithOrientationTag(HalfJpeg(Path.Combine(dir.Path, "o.jpg")), 6);
        // push the EXIF block past the part read for the lossless patch (big APP15 blocks in front of it)
        var d = File.ReadAllBytes(f);
        var pad = new List<byte>();
        for (int i = 0; i < 5; i++) { pad.AddRange(new byte[] { 0xFF, 0xEF, 0xFF, 0xFF }); pad.AddRange(new byte[0xFFFD]); }
        File.WriteAllBytes(f, [.. d.Take(2), .. pad, .. d.Skip(2)]);
        Assert.Equal(6, Library.ReadMeta(f, new FileInfo(f).Length, 0).Or);

        // (an ordinary rotation now sets this tag without re-encoding: the re-encode itself is tested here)
        Rotate.ReencodeJpeg(f, 6, clockwise: true);

        // shown turned 90° (tag 6) + 90° more = stored picture turned 180°, written with orientation 1
        var m = Library.ReadMeta(f, new FileInfo(f).Length, 0);
        Assert.Equal(1, m.Or);
        var (w, h, px) = Gray(f);
        Assert.Equal((64, 32), (w, h));
        Assert.True(px[16 * w + 4] > 128, "left side must now be the bright half");
        Assert.True(px[16 * w + 60] < 128, "right side must now be the dark half");
        Assert.Equal(["o.jpg"], Directory.GetFiles(dir.Path).Select(Path.GetFileName)); // no temp file left
    }

    [Fact]
    public void Motion_photo_keeps_its_video_after_a_reencode_rotation()
    {
        using var dir = new TempDir();
        var jpg = File.ReadAllBytes(TestFiles.Jpeg(Path.Combine(dir.Path, "src.jpg"), 400, 300, taken: new DateTime(2024, 1, 1, 12, 0, 0)));
        File.Delete(Path.Combine(dir.Path, "src.jpg"));
        var mp4 = TestFiles.Mp4();
        var f = Path.Combine(dir.Path, "20240101_120000.jpg");
        File.WriteAllBytes(f, [.. jpg, .. new byte[70_000], .. "MotionPhoto_Data"u8.ToArray(), .. mp4, .. "MotionPhoto_Data....SEFT"u8.ToArray()]);
        Assert.True(Motion.LooksLikeMotionPhoto(f));

        Rotate.ReencodeJpeg(f, 1, clockwise: true); // (an ordinary rotation adds the tag instead: the re-encode is tested here)

        var m = Library.ReadMeta(f, new FileInfo(f).Length, 0);
        Assert.Equal((300, 400), (m.W, m.H));
        Assert.Equal("2024-01-01T12:00:00", m.Taken); // EXIF kept
        Assert.True(m.Mp);
        var clip = Motion.Extract(f, dir.Sub("cache"), "key");
        Assert.NotNull(clip);
        Assert.Equal(mp4, File.ReadAllBytes(clip!));
        Assert.Equal(["20240101_120000.jpg"], Directory.GetFiles(dir.Path).Select(Path.GetFileName)); // no temp file left
    }

    // ------------------------------------------------------------ turning by the EXIF tag: a new file, then swapped

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool CreateHardLink(string link, string existing, IntPtr security);

    [Fact]
    public void Turning_by_the_tag_never_writes_into_the_original_file()
    {
        using var dir = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"));
        Rotate.Apply(photo, 1, clockwise: true, allowReencode: false); // the tag is there now
        File.SetAttributes(photo, File.GetAttributes(photo) | FileAttributes.Hidden);
        var before = File.ReadAllBytes(photo);
        var created = File.GetCreationTimeUtc(photo);
        var old = Path.Combine(dir.Path, "old.bin");
        Assert.True(CreateHardLink(old, photo, 0)); // a second name of the same file: shows what was written into it

        Assert.Equal(Rotate.Result.Done, Rotate.Apply(photo, 6, clockwise: true, allowReencode: false));
        Assert.Equal(before, File.ReadAllBytes(old));
        var after = File.ReadAllBytes(photo);
        Assert.Equal(before.Length, after.Length);
        Assert.InRange(before.Zip(after).Count(x => x.First != x.Second), 1, 12); // only the tag
        Assert.Equal(created, File.GetCreationTimeUtc(photo));
        Assert.True(File.GetAttributes(photo).HasFlag(FileAttributes.Hidden));
        Assert.Equal(["a.jpg", "old.bin"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_photo_that_cannot_be_saved_is_an_error_and_stays_as_it_was(bool hasTag)
    {
        using var dir = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"));
        if (hasTag) Rotate.Apply(photo, 1, clockwise: true, allowReencode: false);
        var before = File.ReadAllBytes(photo);
        using (new FileStream(photo, FileMode.Open, FileAccess.Read, FileShare.Read)) // held by another program
            Assert.ThrowsAny<Exception>(() => Rotate.Apply(photo, hasTag ? 6 : 1, clockwise: true, allowReencode: false)); // not "compress it again?"
        Assert.Equal(before, File.ReadAllBytes(photo));
        Assert.Equal(["a.jpg"], Directory.GetFiles(dir.Path).Select(Path.GetFileName));
    }

    // ------------------------------------------------------------ smaller fixes

    [Fact]
    public void Only_real_pictures_count_as_map_tiles()
    {
        Assert.False(Tiles.IsImage("<html><body>Zaloguj się do Wi-Fi</body></html>"u8.ToArray()));
        Assert.True(Tiles.IsImage([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]));
        Assert.True(Tiles.IsImage([0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0, 0, 0]));
    }
}
