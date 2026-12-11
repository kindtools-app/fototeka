using System.Text.RegularExpressions;

namespace Fototeka.Tests;

/// <summary>The page is built into the exe: every file index.html loads must be there, and every script must be loaded.</summary>
public class PageFilesTests
{
    static readonly System.Reflection.Assembly App = typeof(Library).Assembly;

    [Fact]
    public void The_windows_have_the_app_icon()
    {
        // the exe's own icon comes from <ApplicationIcon>; the windows load the same file from the exe
        var icon = Sta.Run(() => AppIcon.Get() is System.Windows.Media.Imaging.BitmapSource b ? b.PixelWidth : 0);
        Assert.Equal(256, icon);
    }

    static string Page()
    {
        using var s = App.GetManifestResourceStream("www/index.html")!;
        return new StreamReader(s).ReadToEnd();
    }

    [Fact]
    public void Every_local_script_and_stylesheet_of_the_page_is_built_in()
    {
        var refs = Regex.Matches(Page(), @"(?:src|href)=""([^"":#]+\.(?:js|css))""").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("core.js", refs);
        foreach (var r in refs.Where(r => r != "i18n.js")) // i18n.js: made by the server (I18n.Script)
            Assert.True(App.GetManifestResourceInfo("www/" + r) != null, "brak w exe: " + r);
    }

    [Fact]
    public void Every_built_in_script_is_loaded_by_the_page()
    {
        var page = Page();
        var scripts = App.GetManifestResourceNames().Where(n => n.StartsWith("www/") && n.EndsWith(".js")).Select(n => n[4..]).ToList();
        Assert.NotEmpty(scripts);
        foreach (var js in scripts) Assert.Contains($"<script src=\"{js}\"></script>", page);
    }
}
