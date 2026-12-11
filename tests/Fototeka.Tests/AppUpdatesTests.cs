using Kindtools.Common.Updates;
using Xunit;

namespace Fototeka.Tests;

/// <summary>Updates of the exe from GitHub (AppUpdates.cs, 11.12.2026). No network: the release JSON is given.</summary>
public class AppUpdatesTests
{
    static Func<CancellationToken, Task<string?>> Release(string tag) => _ => Task.FromResult<string?>(
        $$"""{"tag_name":"v{{tag}}","html_url":"https://github.com/kindtools-app/fototeka/releases/tag/v{{tag}}","draft":false,"prerelease":false,"assets":[""" +
        $$"""{"name":"Fototeka.exe","browser_download_url":"https://github.com/kindtools-app/fototeka/releases/download/v{{tag}}/Fototeka.exe","size":5},""" +
        $$"""{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/kindtools-app/fototeka/releases/download/v{{tag}}/SHA256SUMS.txt","size":5}]}""");

    static AppUpdates Make(string dir, string tag) =>
        new(dir, enabled: true, new Version(1, 0, 0), ReleaseSource.GitHub(AppUpdates.Repository), Release(tag));

    static string Get(object state, string name) => state.GetType().GetProperty(name)!.GetValue(state)?.ToString() ?? "";

    [Fact]
    public async Task A_newer_release_is_offered_with_install_and_a_skipped_one_only_on_a_manual_check()
    {
        using var d = new TempDir();
        using (var u = Make(d.Path, "1.1.0"))
        {
            await u.CheckAsync(manual: false);
            var s = u.State();
            Assert.Equal("available", Get(s, "status"));
            Assert.Equal("1.1.0", Get(s, "version"));
            Assert.Equal("True", Get(s, "canInstall"));
            u.SkipFound();
            Assert.Equal("uptodate", Get(u.State(), "status"));
        }
        using (var u = Make(d.Path, "1.1.0")) // the skip is remembered
        {
            await u.CheckAsync(manual: false);
            Assert.Equal("uptodate", Get(u.State(), "status"));
            await u.CheckAsync(manual: true);
            Assert.Equal("available", Get(u.State(), "status"));
        }
    }

    [Fact]
    public async Task The_same_version_is_up_to_date_and_the_switch_is_saved()
    {
        using var d = new TempDir();
        using (var u = Make(d.Path, "1.0.0"))
        {
            await u.CheckAsync(manual: true);
            Assert.Equal("uptodate", Get(u.State(), "status"));
            Assert.NotNull(u.LastUpdateCheck);
            u.SetAutomatic(false);
        }
        using (var u = Make(d.Path, "1.0.0")) Assert.False(u.CheckForUpdates);
    }

    [Fact]
    public async Task Off_in_the_Store_build_and_on_test_profiles()
    {
        using var d = new TempDir();
        using var u = new AppUpdates(d.Path, enabled: false, new Version(1, 0, 0));
        Assert.Null(await u.CheckAsync(manual: true));
        Assert.Equal("False", Get(u.State(), "enabled"));
    }

    [Fact]
    public void Only_the_apps_own_release_pages_can_be_opened()
    {
        using var d = new TempDir();
        using var u = Make(d.Path, "1.1.0");
        Assert.True(u.IsReleasePage("https://github.com/kindtools-app/fototeka/releases/tag/v1.1.0"));
        Assert.False(u.IsReleasePage("https://example.com/kindtools-app/fototeka/releases"));
        Assert.False(u.IsReleasePage("https://github.com/someone/fototeka/releases"));
    }
}
