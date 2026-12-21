namespace Fototeka.Tests;

/// <summary>Copying with progress (moving / copying a selection, Transfer.cs): a whole copy or none, the dates kept.</summary>
public class TransferTests
{
    [Fact]
    public void Copy_with_progress_keeps_bytes_and_date_and_reports_every_step()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "film.mp4");
        var bytes = new byte[(3 << 20) + 12345];
        new Random(7).NextBytes(bytes);
        File.WriteAllBytes(src, bytes);
        var date = new DateTime(2019, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(src, date);

        var dest = Path.Combine(dir.Sub("cel"), "film.mp4");
        var seen = new List<long>();
        FileOps.CopyComplete(src, dest, seen.Add, CancellationToken.None);

        Assert.Equal(bytes, File.ReadAllBytes(dest));
        Assert.Equal(date, File.GetLastWriteTimeUtc(dest)); // photos without EXIF are sorted by this date
        Assert.Equal(bytes.Length, seen[^1]);
        Assert.True(seen.Count >= 4);                        // 1 MB steps: the bar moves inside a big file
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dest)!)); // no temporary file left
    }

    [Fact]
    public void Cancelled_copy_leaves_nothing_behind()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "film.mp4");
        File.WriteAllBytes(src, new byte[3 << 20]);
        var target = dir.Sub("cel");
        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            FileOps.CopyComplete(src, Path.Combine(target, "film.mp4"), n => { if (n >= 1 << 20) cts.Cancel(); }, cts.Token));
        Assert.Empty(Directory.GetFiles(target));            // neither the copy nor its temporary file
        Assert.True(File.Exists(src));
    }
}
