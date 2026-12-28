namespace Fototeka.Tests;

/// <summary>Albums: folders with copies of favourite / selected photos.</summary>
public class AlbumTests
{
    static Photo Make(string path) =>
        new(0, path, Path.GetFileName(path), Path.GetDirectoryName(path)!, false, new Meta(new FileInfo(path).Length, 0, null, null, null, null, 1, 0, 0));

    [Fact]
    public void Album_copies_photos_and_adding_again_does_not_duplicate()
    {
        using var dir = new TempDir();
        var src = Directory.CreateDirectory(Path.Combine(dir.Path, "src")).FullName;
        File.WriteAllText(Path.Combine(src, "a.jpg"), "AAA");
        File.WriteAllText(Path.Combine(src, "b.jpg"), "BBB");
        var photos = new[] { Make(Path.Combine(src, "a.jpg")), Make(Path.Combine(src, "b.jpg")) };

        var r1 = Albums.Create(photos, dir.Path, "Ulubione 1");
        Assert.Equal(2, r1.Done);
        Assert.False(r1.Existed);
        Assert.True(Albums.IsAlbum(r1.Path));
        Assert.Equal("AAA", File.ReadAllText(Path.Combine(r1.Path, "a.jpg")));
        Assert.True(File.Exists(Path.Combine(src, "a.jpg"))); // originals stay

        // the same photos again: skipped; a different file with a taken name gets a suffix, nothing is overwritten
        File.WriteAllText(Path.Combine(src, "b.jpg"), "NEW");
        var r2 = Albums.Create([Make(Path.Combine(src, "a.jpg")), Make(Path.Combine(src, "b.jpg"))], dir.Path, "Ulubione 1");
        Assert.True(r2.Existed);
        Assert.Equal(1, r2.Skipped);
        Assert.Equal(1, r2.Done);
        Assert.Equal("BBB", File.ReadAllText(Path.Combine(r1.Path, "b.jpg")));
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(r1.Path, "b (2).jpg")));
        Assert.Equal(["Ulubione 1"], Albums.List(dir.Path));
    }

    [Fact]
    public void Album_never_fills_an_existing_ordinary_folder()
    {
        using var dir = new TempDir();
        var other = Directory.CreateDirectory(Path.Combine(dir.Path, "Moje")).FullName;
        File.WriteAllText(Path.Combine(other, "x.txt"), "keep");
        File.WriteAllText(Path.Combine(dir.Path, "a.jpg"), "A");
        Assert.Throws<IOException>(() => Albums.Create([Make(Path.Combine(dir.Path, "a.jpg"))], dir.Path, "Moje"));
        Assert.False(Albums.IsAlbum(other));
    }

    [Theory]
    [InlineData("Ulubione 2026-11-13", "Ulubione 2026-11-13")]
    [InlineData("  Wakacje: lato/2026 ", "Wakacje_ lato_2026")]
    [InlineData("..\\..\\Windows", ".._.._Windows")] // one folder name, no way out of the chosen location
    [InlineData("CON", null)]
    [InlineData("...", null)]
    [InlineData("", null)]
    public void Album_names_are_made_safe(string input, string? expected) =>
        Assert.Equal(expected, Albums.CleanName(input));

    /// <summary>An album chosen as a library folder shows nothing; the page has to be able to say why (#37).</summary>
    [Fact]
    public void Album_chosen_as_a_library_folder_is_reported()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var src = dir.Sub("zdjecia");
        TestFiles.Jpeg(Path.Combine(src, "a.jpg"));
        var album = Albums.Create([Make(Path.Combine(src, "a.jpg"))], dir.Path, "Ulubione").Path;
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
        Albums.Create(lib.All, dir.Path, "Ulubione");
        Assert.True(File.Exists(Path.Combine(dir.Path, "Ulubione", "a.jpg")));
        lib.StartScan();
        WaitScan(lib);
        Assert.Single(lib.All); // the copy in the album does not show up as a second photo / duplicate
    }

    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }
}
