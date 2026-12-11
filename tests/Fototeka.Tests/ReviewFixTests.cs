using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fototeka.Tests;

/// <summary>Regression tests for problems found in the code review (stable ids, rotation, move-mode backup).</summary>
public class ReviewFixTests
{
    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }

    [Fact]
    public void A_file_keeps_its_id_across_rescans()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var a = TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"), shade: 10);
        var b = TestFiles.Jpeg(Path.Combine(dir.Path, "b.jpg"), shade: 90);
        var lib = new Library(data.Path);
        lib.SetRoots([dir.Path]);
        WaitScan(lib);
        int idA = lib.All.Single(p => p.Path == a).Id, idB = lib.All.Single(p => p.Path == b).Id;
        long scan = lib.ScanGen;

        // a.jpg goes away, c.jpg arrives: b keeps its id, c gets a new one, a's old id points to nothing
        File.Delete(a);
        var c = TestFiles.Jpeg(Path.Combine(dir.Path, "c.jpg"), shade: 150);
        lib.StartScan();
        WaitScan(lib);
        Assert.Equal(b, lib.Get(idB)!.Path);
        Assert.Null(lib.Get(idA));
        Assert.NotEqual(idA, lib.All.Single(p => p.Path == c).Id);
        Assert.NotEqual(idB, lib.All.Single(p => p.Path == c).Id);
        Assert.True(lib.ScanGen > scan, "the page must see that a scan finished");
    }

    [Fact]
    public void A_failed_copy_leaves_no_half_written_file()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "film.mp4");
        File.WriteAllBytes(src, new byte[100_000]);
        var dest = Path.Combine(dir.Path, "kopia.mp4");
        File.WriteAllText(dest, "already here"); // the final rename fails (as a full disk would fail the copy)
        Assert.ThrowsAny<IOException>(() => FileOps.CopyComplete(src, dest));
        Assert.Equal("already here", File.ReadAllText(dest));
        Assert.Equal(["film.mp4", "kopia.mp4"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order());

        var ok = Path.Combine(dir.Path, "nowa.mp4");
        FileOps.CopyComplete(src, ok);
        Assert.Equal(100_000, new FileInfo(ok).Length);
    }

    [Fact]
    public void Animated_gif_is_not_rotated_so_no_frames_are_lost()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "anim.gif");
        var enc = new GifBitmapEncoder();
        foreach (var c in new[] { Colors.Red, Colors.Blue })
        {
            var px = new byte[16 * 8 * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255; }
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 8, 96, 96, PixelFormats.Bgra32, null, px, 16 * 4)));
        }
        using (var fs = File.Create(path)) enc.Save(fs);
        var before = File.ReadAllBytes(path);

        Assert.Equal(Rotate.Result.Unsupported, Rotate.Apply(path, 1, clockwise: true, allowReencode: true));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>A phone that does not report file sizes (System.Size missing): copies work, deletes are counted.</summary>
    sealed class NoSizeSource(string file) : IMediaSource
    {
        public int Deletes;
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) =>
            [new SourceFile("DCIM\\IMG_1.jpg", "IMG_1.jpg", 0, DateTime.Now, "h1")];
        public void CopyTo(SourceFile f, string destPath, CancellationToken ct) => File.Copy(file, destPath);
        public void Delete(SourceFile f) => Deletes++;
    }

    [Fact]
    public void Move_mode_never_deletes_a_file_whose_size_the_device_did_not_report()
    {
        using var card = new TempDir();
        using var dest = new TempDir();
        var src = new NoSizeSource(TestFiles.Jpeg(Path.Combine(card.Path, "IMG_1.jpg")));
        var prog = new BackupProgress();
        var index = new Dictionary<string, string>();
        var cfg = new BackupConfig { Dest = dest.Path, Mode = "move", Scope = "dcim", Layout = "flat" };
        Backup.Run(src, cfg, index, () => { }, prog, CancellationToken.None);
        Assert.Equal(1, prog.Copied);
        Assert.Equal(0, src.Deletes);
        Backup.Run(src, cfg, index, () => { }, new BackupProgress(), CancellationToken.None); // second run: already backed up
        Assert.Equal(0, src.Deletes);
    }
}
