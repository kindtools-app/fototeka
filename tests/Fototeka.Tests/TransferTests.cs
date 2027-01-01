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

    static (int Done, int There) Copy(string dest, params string[] files)
    {
        using var data = new TempDir();
        var prog = new Transfer.Progress();
        var photos = files.Select((f, i) => new Photo(i, f, Path.GetFileName(f), Path.GetDirectoryName(f)!, false,
            new Meta(new FileInfo(f).Length, 0, null, null, null, null, 1, 0, 0))).ToList();
        Transfer.Run(new Library(data.Path), photos, dest, false, prog, CancellationToken.None);
        Assert.Empty(prog.Failed);
        return (prog.Done, prog.There);
    }

    [Fact]
    public void Same_photo_is_not_copied_twice_also_when_its_copy_got_a_number()
    {
        using var dir = new TempDir();
        string src = dir.Sub("src"), dest = dir.Sub("cel"), b = Path.Combine(src, "b.jpg");
        File.WriteAllText(b, "BBB");
        Assert.Equal((1, 0), Copy(dest, b));
        File.WriteAllText(b, "NEW");
        Assert.Equal((1, 0), Copy(dest, b));                 // another photo of that name: b (2).jpg, nothing is overwritten
        Assert.Equal((0, 1), Copy(dest, b));                 // the same again: already there as b (2).jpg
        Assert.Equal((0, 1), Copy(src, b));                  // its own folder
        Assert.Equal(["b (2).jpg", "b.jpg"], Directory.GetFiles(dest).Select(Path.GetFileName).Order());
        Assert.Equal("BBB", File.ReadAllText(Path.Combine(dest, "b.jpg")));

        // a copy that is held by another program can't be compared: the photo is copied beside it, never left out
        using (new FileStream(Path.Combine(dest, "b (2).jpg"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal((1, 0), Copy(dest, b));
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(dest, "b (3).jpg")));
    }

    /// <summary>30.12.2026: "Kopiuj do…" of an album put its files loose on the desktop.</summary>
    [Theory]
    [InlineData("Wakacje nad morzem", "Wakacje nad morzem")]
    [InlineData(" Rzym: dzień 1/2 ", "Rzym- dzień 1-2")]
    [InlineData("Co dalej?..", "Co dalej-")]
    [InlineData("Święta. . ", "Święta")]
    [InlineData("a\\b|c<d>e\"f*g", "a-b-c-d-e-f-g")]
    [InlineData("..", "Album")]
    [InlineData("???", "Album")]
    [InlineData("con", "_con")]
    [InlineData("LPT1.zdjęcia", "_LPT1.zdjęcia")]
    [InlineData("Conrad", "Conrad")]
    [InlineData("🏖 Lato", "🏖 Lato")]
    public void An_album_gets_a_folder_with_its_name(string album, string folder)
    {
        using var dir = new TempDir();
        var to = Transfer.AlbumFolder(dir.Path, album);
        Assert.Equal(Path.Combine(dir.Path, folder), to);
        Directory.CreateDirectory(to);
        Assert.Equal(folder, Path.GetFileName(Assert.Single(Directory.GetDirectories(dir.Path)))); // Windows took the name as it is
        Assert.Equal(to, Transfer.AlbumFolder(to, album)); // that folder itself chosen: no folder inside it
        Assert.Equal(to, Transfer.AlbumFolder(to + Path.DirectorySeparatorChar, album));
    }

    [Fact]
    public void An_album_copied_again_goes_to_the_same_folder_and_an_empty_one_is_not_left()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = Path.Combine(dir.Sub("src"), "a.jpg"), b = Path.Combine(dir.Path, "src", "b.jpg"), dest = Path.Combine(dir.Path, "cel", "Album");
        File.WriteAllText(a, "A");
        File.WriteAllText(b, "BB");
        Transfer.Progress Into(bool cancelled, params string[] files)
        {
            var prog = new Transfer.Progress();
            Transfer.CopyInto(new Library(data.Path), files.Select((f, i) => new Photo(i, f, Path.GetFileName(f), Path.GetDirectoryName(f)!, false,
                new Meta(1, 0, null, null, null, null, 1, 0, 0))).ToList(), dest, prog, new CancellationToken(cancelled));
            return prog;
        }
        Assert.True(Into(true, a).Cancelled);
        Assert.False(Directory.Exists(dest));                // stopped before the first file
        Assert.Single(Into(false, Path.Combine(dir.Path, "nie ma.jpg")).Failed);
        Assert.False(Directory.Exists(dest));                // none could be copied
        Assert.Equal(1, Into(false, a).Done);
        var again = Into(false, a, b);
        Assert.Equal((1, 1), (again.Done, again.There));     // only the new one
        File.Delete(Path.Combine(dest, "b.jpg"));
        Into(true, b);
        Assert.Equal(["a.jpg"], Directory.GetFiles(dest).Select(Path.GetFileName)); // a folder that was there stays
        Assert.Equal("A", File.ReadAllText(a));
    }

    /// <summary>1.7.1: Windows does not delete a read-only file, so such a photo stayed in both places.</summary>
    [Fact]
    public void A_read_only_photo_moves_to_another_drive()
    {
        using var dir = new TempDir();
        string a = Path.Combine(dir.Sub("src"), "a.jpg"), to = Path.Combine(dir.Sub("cel"), "a.jpg");
        File.WriteAllText(a, "A");
        File.SetAttributes(a, FileAttributes.ReadOnly);
        try
        {
            Transfer.MoveAcross(a, to, _ => { }, CancellationToken.None);
            Assert.False(File.Exists(a));
            Assert.Equal("A", File.ReadAllText(to));
            Assert.True((File.GetAttributes(to) & FileAttributes.ReadOnly) != 0); // the mark goes with the photo
        }
        finally { foreach (var f in new[] { a, to }) if (File.Exists(f)) File.SetAttributes(f, FileAttributes.Normal); }
    }

    /// <summary>An original that can't be deleted (here: held by another program) stays as it was, the mark too.</summary>
    [Fact]
    public void A_held_read_only_original_keeps_its_mark()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere a file in use can be deleted
        using var dir = new TempDir();
        string a = Path.Combine(dir.Sub("src"), "a.jpg"), to = Path.Combine(dir.Sub("cel"), "a.jpg");
        File.WriteAllText(a, "A");
        File.SetAttributes(a, FileAttributes.ReadOnly);
        try
        {
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => Transfer.MoveAcross(a, to, _ => { }, CancellationToken.None));
            Assert.True((File.GetAttributes(a) & FileAttributes.ReadOnly) != 0);
            Assert.Equal("A", File.ReadAllText(to));
        }
        finally { foreach (var f in new[] { a, to }) if (File.Exists(f)) File.SetAttributes(f, FileAttributes.Normal); }
    }

    /// <summary>1.7.1: the copy is compared with the original before the original goes.</summary>
    [Fact]
    public void A_copy_that_differs_never_replaces_the_original()
    {
        using var dir = new TempDir();
        string a = Path.Combine(dir.Sub("src"), "a.jpg"), to = Path.Combine(dir.Sub("cel"), "a.jpg");
        File.WriteAllText(a, "dobre");
        Assert.Throws<IOException>(() => Transfer.MoveAcross(a, to, _ => { }, CancellationToken.None, () => File.WriteAllText(to, "ZLE!!")));
        Assert.Equal("dobre", File.ReadAllText(a));
        Assert.False(File.Exists(to));                       // the bad copy does not stay among the photos
    }

    [Fact]
    public void Stopped_while_comparing_the_original_stays_and_the_copy_goes()
    {
        using var dir = new TempDir();
        string a = Path.Combine(dir.Sub("src"), "a.mp4"), to = Path.Combine(dir.Sub("cel"), "a.mp4");
        File.WriteAllBytes(a, new byte[3 << 20]);
        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Transfer.MoveAcross(a, to, _ => { }, cts.Token, cts.Cancel));
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(to));
    }

    [Fact]
    public void Two_selected_copies_of_one_photo_make_one_file()
    {
        using var dir = new TempDir();
        string a = Path.Combine(dir.Sub("a"), "x.jpg"), b = Path.Combine(dir.Sub("b"), "x.jpg"), dest = dir.Sub("cel");
        File.WriteAllText(a, "1");
        File.WriteAllText(b, "1");
        Assert.Equal((1, 1), Copy(dest, a, b));
        Assert.Single(Directory.GetFiles(dest));
    }
}
