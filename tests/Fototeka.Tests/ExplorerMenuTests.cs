namespace Fototeka.Tests;

/// <summary>"Dodaj do Fototeki" in Explorer's folder menu (11.12.2026): command line, setting, hand-over to a running Fototeka.</summary>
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

    [Fact]
    public void A_running_Fototeka_gets_the_folders_and_none_running_means_false()
    {
        // GitHub's runner is elevated: its pipe owner check differs and the menu is not offered anyway (ExplorerMenu.Offered)
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") return;
        using var data = new TempDir();
        Assert.False(ExplorerMenu.SendToRunning(data.Path, [@"C:\x"]));
        using var cts = new CancellationTokenSource();
        var got = new TaskCompletionSource<List<string>>();
        ExplorerMenu.Listen(data.Path, f => got.TrySetResult(f), cts.Token);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!ExplorerMenu.SendToRunning(data.Path, [@"D:\A", @"D:\B ć"]) && DateTime.UtcNow < until) Thread.Sleep(50);
        Assert.True(got.Task.Wait(5000));
        Assert.Equal([@"D:\A", @"D:\B ć"], got.Task.Result);
        using var other = new TempDir(); // another data folder (test profile) has its own Fototeka
        Assert.False(ExplorerMenu.SendToRunning(other.Path, [@"D:\A"]));
        cts.Cancel();
    }
}
