namespace Fototeka.Tests;

/// <summary>Folders with copies made by Fototeka up to 1.6.1: they are never shown.</summary>
public class AlbumTests
{
    /// <summary>An album chosen as a library folder shows nothing; the page has to be able to say why (#37).</summary>
    [Fact]
    public void Album_chosen_as_a_library_folder_is_reported()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var src = dir.Sub("zdjecia");
        TestFiles.Jpeg(Path.Combine(src, "a.jpg"));
        var album = TestFiles.OldCopies(dir.Path, "Ulubione", Path.Combine(src, "a.jpg"));
        Assert.True(Browse.List(album).Album);
        Assert.False(Browse.List(src).Album);

        var lib = new Library(data.Path);
        lib.SetRoots([album]);
        for (int i = 0; i < 500 && (lib.Scanning || lib.Gen == 0); i++) Thread.Sleep(20);
        Assert.Empty(lib.All);
        Assert.Equal([album], lib.AlbumRoots);

        var before = lib.ScanGen;
        lib.SetRoots([src]);
        for (int i = 0; i < 500 && (lib.Scanning || lib.ScanGen == before); i++) Thread.Sleep(20);
        Assert.Single(lib.All);
        Assert.Empty(lib.AlbumRoots);

        // also when it lies inside another chosen folder
        before = lib.ScanGen;
        lib.SetRoots([dir.Path, album]);
        for (int i = 0; i < 500 && (lib.Scanning || lib.ScanGen == before); i++) Thread.Sleep(20);
        Assert.Single(lib.All);
        Assert.Equal([album], lib.AlbumRoots);
    }

    [Fact]
    public void Album_folder_inside_a_library_folder_is_not_scanned()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"));
        var lib = new Library(data.Path);
        lib.SetRoots([dir.Path]);
        WaitScan(lib);
        Assert.Single(lib.All);
        TestFiles.OldCopies(dir.Path, "Ulubione", lib.All.First().Path);
        lib.StartScan();
        WaitScan(lib);
        Assert.Single(lib.All); // the copy in the album does not show up as a second photo / duplicate
    }

    /// <summary>What the page says before photos are moved: will they still show?</summary>
    [Fact]
    public void Folder_shows_unless_it_is_outside_the_library_or_left_out_by_the_scan()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var root = dir.Sub("lib");
        TestFiles.Jpeg(Path.Combine(root, "a.jpg"));
        var copies = TestFiles.OldCopies(root, "Ulubione", Path.Combine(root, "a.jpg"));
        Directory.CreateDirectory(Path.Combine(root, Library.DupFolderName, "x"));
        var lib = new Library(data.Path);
        lib.SetRoots([root, Directory.CreateDirectory(Path.Combine(copies, "2024")).FullName]);
        WaitScan(lib);
        Assert.True(lib.Shows(root));
        Assert.True(lib.Shows(root + @"\"));
        Assert.True(lib.Shows(dir.Sub("lib", "2024", "05")));
        Assert.False(lib.Shows(dir.Path));
        Assert.False(lib.Shows(dir.Sub("lib2")));
        Assert.False(lib.Shows(copies));
        Assert.False(lib.Shows(Path.Combine(copies, "2024")));
        Assert.False(lib.Shows(Path.Combine(root, Library.DupFolderName, "x")));
    }

    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }
}
