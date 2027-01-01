namespace Fototeka.Tests;

/// <summary>Cleaning the files the program made itself (CacheCleaner.cs, #13).</summary>
public class CacheCleanerTests
{
    static readonly DateTime Now = DateTime.UtcNow;

    static string Make(string file, int daysOld, int size = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[size]);
        File.SetLastWriteTimeUtc(file, Now.AddDays(-daysOld));
        return file;
    }

    static Library Scanned(TempDir dir, params string[] roots)
    {
        var lib = new Library(dir.Sub("dane"));
        lib.SetRoots(roots);
        Assert.True(SpinWait.SpinUntil(() => !lib.Scanning && lib.ScanGen != 0, 20_000));
        return lib;
    }

    static string Thumb(Library lib, string key, string suffix = "") => Path.Combine(lib.ThumbDir, key[..2], key + suffix + ".jpg");

    [Fact]
    public void Only_what_was_not_used_for_long_goes_and_thumbnails_of_the_library_stay()
    {
        using var dir = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(dir.Sub("p"), "a.jpg"));
        var lib = Scanned(dir, dir.Sub("p"));
        var key = Library.CacheKey(lib.All.Single());
        var gone = new string('A', 40);
        var stay = new[]
        {
            Make(Thumb(lib, key), 400),                                   // the photo is still there
            Make(Thumb(lib, key, "_2560"), 5),
            Make(Thumb(lib, gone), 5),                                    // deleted lately, or seen in the folder window
            Make(Path.Combine(lib.MotionDir, key + ".mp4"), 5),
            Make(Path.Combine(lib.TileDir, "7", "1", "2.png"), 45),
            Path.Combine(lib.DataDir, "settings.json"),
            photo,
        };
        var go = new[]
        {
            Make(Thumb(lib, key, "_t1080"), 31),
            Make(Thumb(lib, new string('B', 40)), 31),
            Make(Path.Combine(lib.MotionDir, gone + ".mp4"), 31),
            Make(Path.Combine(lib.TileDir, "7", "1", "3.png"), 61),
        };
        Assert.Equal(go.Length, CacheCleaner.Clean(lib, Now));
        Assert.All(stay, f => Assert.True(File.Exists(f), f));
        Assert.All(go, f => Assert.False(File.Exists(f), f));
    }

    [Fact]
    public void Thumbnails_stay_while_a_folder_is_missing_and_nothing_goes_from_an_empty_library()
    {
        using var dir = new TempDir();
        TestFiles.Jpeg(Path.Combine(dir.Sub("p"), "a.jpg"));
        TestFiles.Jpeg(Path.Combine(dir.Sub("dysk"), "b.jpg"));
        var lib = Scanned(dir, dir.Sub("p"), dir.Sub("dysk"));
        var away = Library.CacheKey(lib.All.Single(p => p.Name == "b.jpg"));
        var stay = new[]
        {
            Make(Thumb(lib, away), 90),                                   // comes back with the drive
            Make(Thumb(lib, new string('C', 40)), 90),                    // may be of a photo on that drive too
            Make(Thumb(lib, away, "_2560"), 5),
        };
        var go = new[]
        {
            Make(Thumb(lib, away, "_t1080"), 31),
            Make(Path.Combine(lib.MotionDir, away + ".mp4"), 31),
            Make(Path.Combine(lib.TileDir, "7", "1", "3.png"), 61),
        };
        Directory.Delete(Path.Combine(dir.Path, "dysk"), true); // the drive was pulled out
        var scan = lib.ScanGen;
        lib.StartScan();
        Assert.True(SpinWait.SpinUntil(() => !lib.Scanning && lib.ScanGen != scan, 20_000));
        Assert.Equal(go.Length, CacheCleaner.Clean(lib, Now));
        Assert.All(stay, f => Assert.True(File.Exists(f), f));
        Assert.All(go, f => Assert.False(File.Exists(f), f));

        using var dir2 = new TempDir();
        var empty = Scanned(dir2, dir2.Sub("p"));
        var old = Make(Thumb(empty, new string('C', 40)), 90);
        Assert.Null(CacheCleaner.Clean(empty, Now));
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Clearing_removes_all_of_it_and_nothing_else()
    {
        using var dir = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(dir.Sub("p"), "a.jpg"));
        var lib = Scanned(dir, dir.Sub("p"));
        lib.SetFavorite(lib.All, true);
        Make(Thumb(lib, new string('A', 40)), 0, 100);
        Make(Thumb(lib, new string('A', 40), "_2560"), 0, 20);
        Make(Path.Combine(lib.MotionDir, "x.mp4"), 0, 30);
        Make(Path.Combine(lib.TileDir, "7", "1", "2.png"), 0, 4);
        Assert.Equal(new CacheCleaner.Sizes(100, 50, 4), CacheCleaner.Measure(lib));
        CacheCleaner.Clear(lib);
        Assert.Equal(new CacheCleaner.Sizes(0, 0, 0), CacheCleaner.Measure(lib));
        Assert.True(File.Exists(photo));
        Assert.True(File.Exists(Path.Combine(lib.DataDir, "favorites.json")));
        Assert.True(File.Exists(Path.Combine(lib.DataDir, "settings.json")));
    }

    [Fact]
    public void A_preview_shown_again_counts_as_used()
    {
        using var dir = new TempDir();
        var f = Make(Path.Combine(dir.Path, "a_2560.jpg"), 29);
        CacheCleaner.Used(f);
        Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromMinutes(1));
        CacheCleaner.Used(Path.Combine(dir.Path, "nie ma.jpg")); // gone meanwhile: no error
    }
}
