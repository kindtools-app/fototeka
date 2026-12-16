namespace Fototeka.Tests;

/// <summary>
/// Backup and free space on the destination's drive (agreed 11.12.2026): the new files are added up before copying; when they
/// do not fit nothing is copied, when less than 2 GB would be left the user is asked; a drive that fills up meanwhile stops the
/// backup at once with a message that says so (it used to fill the drive to zero and blame an unplugged device).
/// </summary>
[Collection(nameof(BackupSpaceTests))] // replaces Backup.FreeSpace (for its own folders only)
public class BackupSpaceTests
{
    const long GB = 1L << 30;

    [Theory]
    [InlineData(0L, 0L, Backup.SpaceVerdict.Enough)]          // nothing new: no check
    [InlineData(1L << 30, 10L << 30, Backup.SpaceVerdict.Enough)]
    [InlineData(1L << 30, 2L << 30, Backup.SpaceVerdict.Ask)]  // 1 GB would be left
    [InlineData(3L << 30, 2L << 30, Backup.SpaceVerdict.TooLittle)]
    [InlineData(2L << 30, 2L << 30, Backup.SpaceVerdict.TooLittle)] // would fill the drive to zero
    public void Verdict(long needed, long free, Backup.SpaceVerdict expected) => Assert.Equal(expected, Backup.Judge(needed, free));

    sealed class Source(int files, Exception? copyError = null) : IMediaSource
    {
        public int Copies, Deletes;
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) =>
            Enumerable.Range(0, files).Select(i => new SourceFile($"DCIM\\IMG_{i}.jpg", $"IMG_{i}.jpg", 1000, new DateTime(2024, 1, 1).AddDays(i), $"{i}"));
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
        {
            Copies++;
            if (copyError != null) throw copyError;
            File.WriteAllBytes(destPath, new byte[file.Size]);
        }
        public void Delete(SourceFile file) => Deletes++;
    }

    /// <summary>Runs with a made-up free space for <paramref name="dest"/> (call number → bytes).</summary>
    static void WithFree(string dest, Func<int, long> free, Action run)
    {
        int calls = 0;
        var old = Backup.FreeSpace;
        Backup.FreeSpace = p => p == dest ? free(calls++) : Backup.RealFreeSpace(p);
        try { run(); } finally { Backup.FreeSpace = old; }
    }

    [Fact]
    public void Too_little_space_copies_nothing_and_gives_both_sizes()
    {
        using var dest = new TempDir();
        var src = new Source(5);
        var prog = new BackupProgress();
        Backup.NoSpaceException? ex = null;
        WithFree(dest.Path, _ => Backup.KeepFree + 4000, () => ex = Assert.Throws<Backup.NoSpaceException>(() =>
            Backup.Run(src, new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None)));
        Assert.Equal(0, src.Copies);
        Assert.Equal(5000, prog.Space!.Needed);
        Assert.Contains(Backup.SizeText(5000), ex!.Message);
        Assert.Contains(Backup.SizeText(Backup.KeepFree + 4000), ex.Message);
    }

    [Fact]
    public void Little_space_left_asks_and_no_copies_nothing()
    {
        using var dest = new TempDir();
        var src = new Source(5);
        var prog = new BackupProgress();
        Backup.SpaceCheck? asked = null;
        WithFree(dest.Path, _ => GB, () =>
            Backup.Run(src, new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None,
                confirmLowSpace: s => { asked = s; return false; }));
        Assert.Equal((5000L, GB), (asked!.Needed, asked.Free));
        Assert.Equal(0, src.Copies);
        Assert.Equal(BackupPhase.Cancelled, prog.Phase);
        Assert.NotNull(prog.Message);
    }

    [Fact]
    public void Little_space_left_and_yes_copies()
    {
        using var dest = new TempDir();
        var src = new Source(5);
        var prog = new BackupProgress();
        WithFree(dest.Path, _ => GB, () =>
            Backup.Run(src, new BackupConfig { Dest = dest.Path, Layout = "flat" }, new(), () => { }, prog, CancellationToken.None,
                confirmLowSpace: _ => true));
        Assert.Equal((BackupPhase.Done, 5), (prog.Phase, prog.Copied));
    }

    [Fact]
    public void Files_backed_up_before_need_no_space()
    {
        using var dest = new TempDir();
        var cfg = new BackupConfig { Dest = dest.Path, Layout = "flat" };
        var index = new Dictionary<string, string>();
        Backup.Run(new Source(5), cfg, index, () => { }, new BackupProgress(), CancellationToken.None);
        var src = new Source(5);
        var prog = new BackupProgress();
        WithFree(dest.Path, _ => 0, () => Backup.Run(src, cfg, index, () => { }, prog, CancellationToken.None, confirmLowSpace: _ => throw new Exception("nie pytać")));
        Assert.Equal((BackupPhase.Done, 0L, 0), (prog.Phase, prog.Space!.Needed, src.Copies));
    }

    [Fact]
    public void Drive_filling_up_during_the_copy_stops_at_once_and_deletes_nothing()
    {
        using var dest = new TempDir();
        var src = new Source(30);
        var prog = new BackupProgress();
        // enough at the check before copying and for 2 files, then another program takes the space
        WithFree(dest.Path, n => n <= 2 ? 100 * GB : Backup.KeepFree, () => Assert.Throws<Backup.NoSpaceException>(() =>
            Backup.Run(src, new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" }, new(), () => { }, prog, CancellationToken.None)));
        Assert.Equal((4, 2), (src.Copies, prog.Copied)); // 2 files, each read twice (copy + byte check before deleting); not 20 more attempts
        Assert.Equal(2, src.Deletes);                     // only the 2 verified copies left the device
        Assert.Equal(0, prog.Failed);
    }

    [Fact]
    public void Disk_full_from_windows_stops_at_once_with_a_clear_message()
    {
        using var dest = new TempDir();
        var src = new Source(30, new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)));
        var prog = new BackupProgress();
        var ex = Assert.Throws<Backup.NoSpaceException>(() =>
            Backup.Run(src, new BackupConfig { Dest = dest.Path, Mode = "move", Layout = "flat" }, new(), () => { }, prog, CancellationToken.None));
        Assert.Equal((1, 0), (src.Copies, src.Deletes));
        Assert.Contains(Backup.DriveName(dest.Path), ex.Message);
        Assert.Empty(Directory.EnumerateFiles(dest.Path, "*", SearchOption.AllDirectories)); // no half-written file left
    }

    sealed class OneDrive(DeviceInfo dev) : IDeviceProvider
    {
        public List<DeviceInfo> List() => [dev];
        public IMediaSource Open(DeviceInfo device, bool forMove) => new DriveSource(device.Root);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void The_backup_waits_for_the_users_answer(bool go, int copied)
    {
        using var card = new TempDir();
        using var dest = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "a.jpg"), shade: 10);
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "b.jpg"), shade: 90);
        var dev = new DeviceInfo("drive:SPACE", "Karta", "drive", card.Path, "X:");
        using var mgr = new DeviceManager(data.Path, new OneDrive(dev), null);
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, "copy", dest.Path, "dcim", "flat", false)));
        BackupProgress? prog = null;
        WithFree(dest.Path, _ => GB, () =>
        {
            Assert.Null(mgr.StartJob(dev.Id));
            var until = DateTime.UtcNow.AddSeconds(20);
            while (mgr.AnswerSpace(dev.Id, go) != null && DateTime.UtcNow < until) Thread.Sleep(20); // until it asks
            prog = mgr.Wait(dev.Id, TimeSpan.FromSeconds(20));
        });
        Assert.Equal(go ? BackupPhase.Done : BackupPhase.Cancelled, prog!.Phase);
        Assert.Equal(copied, prog.Copied);
        Assert.NotNull(mgr.AnswerSpace(dev.Id, true)); // nothing waits any more
    }
}
