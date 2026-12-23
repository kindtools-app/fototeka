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
}
