namespace Fototeka.Tests;

/// <summary>"Dodaj do Fototeki" in Explorer's folder menu (11.12.2026): command line and setting.</summary>
public class ExplorerMenuTests
{
    [Fact]
    public void Folders_after_add_are_read_from_the_command_line()
    {
        Assert.Equal([@"D:\Zdjęcia"], ExplorerMenu.FoldersToAdd(["--add", "\"D:\\Zdjęcia\""]));
        Assert.Empty(ExplorerMenu.FoldersToAdd([@"D:\Zdjęcia"])); // a plain folder argument keeps its old meaning
    }

    [Fact]
    public void The_menu_is_on_by_default_and_the_setting_is_kept()
    {
        using var data = new TempDir();
        Directory.CreateDirectory(data.Path);
        Assert.True(ExplorerMenu.Enabled(data.Path));
        ExplorerMenu.SetEnabled(data.Path, false); // a test profile: the registry is not touched
        Assert.False(ExplorerMenu.Enabled(data.Path));
    }

    [Theory]
    [InlineData(true)]  // the menu, for a folder that is in Fototeka already: the window stayed empty (1.6.1-test8)
    [InlineData(false)] // an ordinary start
    public void A_start_loads_the_photos_also_when_the_folder_to_add_is_on_the_list_already(bool fromMenu)
    {
        using var data = new TempDir();
        using var photos = new TempDir();
        Directory.CreateDirectory(data.Path);
        Directory.CreateDirectory(photos.Path);
        File.WriteAllBytes(Path.Combine(photos.Path, "a.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);
        var first = new Library(data.Path);
        Program.LoadLibrary(first, [photos.Path], []);
        Assert.Single(Scanned(first));

        var again = new Library(data.Path);
        var notice = Program.LoadLibrary(again, fromMenu ? [photos.Path] : [], []);
        Assert.Equal(fromMenu, notice != null);
        Assert.Single(Scanned(again));
        Assert.Single(again.Roots);
    }

    static List<Photo> Scanned(Library lib)
    {
        for (int i = 0; i < 500 && (lib.Scanning || lib.ScanGen == 0); i++) Thread.Sleep(20);
        return lib.All.ToList();
    }
}
