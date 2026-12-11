namespace Fototeka.Tests;

public class DataLocationTests
{
    // <repo>\.test-tmp (on D:, not the nearly full C: temp); found by walking up from the test binaries,
    // so it keeps working when the project folder is moved
    static readonly string TestTmp = FindRepo() is { } repo ? Path.Combine(repo, ".test-tmp") : Path.GetTempPath();

    static string? FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Fototeka.slnx"))) return d.FullName;
        return null;
    }

    static string NewDir() => Directory.CreateDirectory(Path.Combine(TestTmp, "dl-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    [Fact]
    public void Data_goes_next_to_the_exe_unless_overridden_or_read_only()
    {
        var exe = NewDir();
        try
        {
            Assert.Equal(Path.GetFullPath(@"D:\x\profil"), DataLocation.Resolve(@"D:\x\profil", exe, @"C:\legacy"));
            Assert.Equal(Path.Combine(exe, "Dane"), DataLocation.Resolve(null, exe, @"C:\legacy"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(exe)); // the write test leaves nothing behind
            Assert.Equal(@"C:\legacy", DataLocation.Resolve(null, Path.Combine(exe, "nie-ma-takiego"), @"C:\legacy"));
        }
        finally { Directory.Delete(exe, true); }
    }

    [Fact]
    public async Task First_start_copies_the_old_folder_and_keeps_it()
    {
        var root = NewDir();
        try
        {
            var legacy = Directory.CreateDirectory(Path.Combine(root, "old")).FullName;
            var target = Path.Combine(root, "exe", "Dane");
            File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"roots\":[\"D:\\\\Zdjęcia\"]}");
            File.WriteAllText(Path.Combine(legacy, "favorites.json"), "[]");
            Directory.CreateDirectory(Path.Combine(legacy, "backup-index"));
            File.WriteAllText(Path.Combine(legacy, "backup-index", "dev.json"), "x");
            Directory.CreateDirectory(Path.Combine(legacy, "thumbs", "ab"));
            File.WriteAllText(Path.Combine(legacy, "thumbs", "ab", "ab12.jpg"), "jpg");
            Directory.CreateDirectory(Path.Combine(legacy, "WebView2", "EBWebView", "Default", "Cache"));
            File.WriteAllText(Path.Combine(legacy, "WebView2", "EBWebView", "Default", "Cache", "big"), "cache");
            Directory.CreateDirectory(Path.Combine(legacy, "WebView2", "EBWebView", "Default", "Local Storage"));
            File.WriteAllText(Path.Combine(legacy, "WebView2", "EBWebView", "Default", "Local Storage", "prefs"), "p");

            var heavy = DataLocation.Migrate(legacy, target);
            Assert.NotNull(heavy);
            // settings are there before the program starts
            Assert.Contains("Zdjęcia", File.ReadAllText(Path.Combine(target, "settings.json")));
            Assert.True(File.Exists(Path.Combine(target, "backup-index", "dev.json")));
            Assert.True(File.Exists(Path.Combine(target, "WebView2", "EBWebView", "Default", "Local Storage", "prefs")));
            Assert.False(Directory.Exists(Path.Combine(target, "WebView2", "EBWebView", "Default", "Cache"))); // browser cache skipped
            await heavy!;
            Assert.True(File.Exists(Path.Combine(target, "thumbs", "ab", "ab12.jpg")));
            Assert.False(File.Exists(Path.Combine(target, ".migracja-w-toku")));
            Assert.True(File.Exists(Path.Combine(legacy, "settings.json"))); // the old folder is kept

            // next start: nothing more to do, and a changed setting is never overwritten
            File.WriteAllText(Path.Combine(target, "settings.json"), "nowe");
            Assert.Null(DataLocation.Migrate(legacy, target));
            Assert.Equal("nowe", File.ReadAllText(Path.Combine(target, "settings.json")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Interrupted_copy_of_thumbnails_is_finished_at_the_next_start()
    {
        var root = NewDir();
        try
        {
            var legacy = Directory.CreateDirectory(Path.Combine(root, "old")).FullName;
            var target = Directory.CreateDirectory(Path.Combine(root, "Dane")).FullName;
            Directory.CreateDirectory(Path.Combine(legacy, "tiles", "5"));
            File.WriteAllText(Path.Combine(legacy, "tiles", "5", "1.png"), "png");
            File.WriteAllText(Path.Combine(target, ".migracja-w-toku"), legacy); // as if the program was closed mid-copy
            await DataLocation.Migrate(legacy, target)!;
            Assert.True(File.Exists(Path.Combine(target, "tiles", "5", "1.png")));
            Assert.False(File.Exists(Path.Combine(target, ".migracja-w-toku")));
        }
        finally { Directory.Delete(root, true); }
    }
}
