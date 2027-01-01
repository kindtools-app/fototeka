using System.Net.Http;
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

    static AppUpdates Store(string dir, string current, Func<StoreUpdates.Answer> answer) =>
        new(dir, enabled: true, new Version(current), askStore: () => Task.FromResult(answer()));
    static StoreUpdates.Answer New(string? v) => new(true, v == null ? null : new Version(v));
    static void Is(AppUpdates u, bool bell, bool waiting) =>
        Assert.Equal((bell.ToString(), waiting.ToString()), (Get(u.State(), "bell"), Get(u.State(), "waiting")));

    [Theory]
    [InlineData("1.5.5")]
    [InlineData(null)]    // the Store does not say which version
    [InlineData("1.5.4")] // …or names the installed one
    public async Task The_bell_of_the_Store_build_stays_after_a_restart_and_goes_when_Windows_updates_the_app(string? found)
    {
        using var d = new TempDir();
        using (var u = Store(d.Path, "1.5.4", () => New(found)))
        {
            Is(u, false, false);
            await u.AutoCheckAsync();
            Is(u, true, true);
            Assert.Equal("True", Get(u.State(), "store"));
        }
        using (var u = Store(d.Path, "1.5.4", () => throw new InvalidOperationException("no network"))) // the next start
        {
            Is(u, true, true);
            await u.AutoCheckAsync();
            Is(u, true, true);
        }
        using (var u = Store(d.Path, "1.5.5", () => new(false, null))) Is(u, false, false); // updated by Windows: gone at once
    }

    [Fact]
    public async Task The_bell_goes_when_the_Store_has_nothing_new_any_more()
    {
        using var d = new TempDir();
        using (var u = Store(d.Path, "1.5.4", () => New("1.5.5"))) await u.AutoCheckAsync();
        int asked = 0;
        using (var u = Store(d.Path, "1.5.4", () => { asked++; return new(false, null); }))
        {
            await u.AutoCheckAsync(); // asked again after the start, though a day has not passed
            Is(u, false, false);
            await u.AutoCheckAsync(); // …but only once
            Assert.Equal(1, asked);
        }
    }

    [Theory]
    [InlineData("1.5.5")]
    [InlineData(null)]
    public async Task Not_now_hides_the_bell_and_keeps_the_note(string? found)
    {
        using var d = new TempDir();
        var next = found;
        using (var u = Store(d.Path, "1.5.4", () => New(next)))
        {
            await u.CheckAsync(manual: false);
            u.SkipFound();
            Is(u, false, true);
            await u.CheckAsync(manual: false);
            Is(u, false, true);
        }
        using (var u = Store(d.Path, "1.5.4", () => New("1.5.6")))
        {
            Is(u, false, true);
            await u.CheckAsync(manual: false);
            Is(u, true, true); // the next version rings again
            u.SetAutomatic(false);
            Is(u, false, true);
        }
    }

    [Fact]
    public async Task The_exe_from_GitHub_has_the_same_bell()
    {
        using var d = new TempDir();
        using (var u = Make(d.Path, "1.1.0")) { await u.CheckAsync(manual: false); Is(u, true, true); }
        using (var u = Make(d.Path, "1.1.0"))
        {
            Is(u, true, true); // remembered, no request yet
            await u.CheckAsync(manual: true);
            u.SkipFound();
            Is(u, false, false);
        }
        using (var u = Make(d.Path, "1.2.0")) { await u.CheckAsync(manual: false); Is(u, true, true); }
        using var updated = new AppUpdates(d.Path, enabled: true, new Version(1, 2, 0), ReleaseSource.GitHub(AppUpdates.Repository), Release("1.2.0"));
        Is(updated, false, false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_start_asks_once_and_then_once_a_day(bool store)
    {
        using var d = new TempDir();
        int asked = 0;
        AppUpdates Start() => store
            ? Store(d.Path, "1.0.0", () => { asked++; return new(false, null); })
            : new(d.Path, enabled: true, new Version(1, 0, 0), ReleaseSource.GitHub(AppUpdates.Repository), ct => { asked++; return Release("1.0.0")(ct); });
        for (int start = 1; start <= 3; start++)
        {
            using var u = Start();
            await u.AutoCheckAsync();
            await u.AutoCheckAsync(); // an hour later: a day has not passed
            Assert.Equal(start, asked);
        }
        using (var u = Start())
        {
            await u.AutoCheckAsync();
            Assert.Equal(4, asked);
            u.MarkChecked(DateTimeOffset.UtcNow.AddHours(-25)); // left open for days
            await u.AutoCheckAsync();
            await u.AutoCheckAsync();
            Assert.Equal(5, asked);
            u.SetAutomatic(false);
        }
        using (var u = Start()) await u.AutoCheckAsync(); // switched off: not at the start either
        Assert.Equal(5, asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_check_that_failed_is_tried_again_at_the_next_start(bool store)
    {
        using var d = new TempDir();
        using (var u = store
            ? Store(d.Path, "1.0.0", () => throw new InvalidOperationException("no network"))
            : new AppUpdates(d.Path, enabled: true, new Version(1, 0, 0), ReleaseSource.GitHub(AppUpdates.Repository), _ => throw new HttpRequestException("no network")))
        {
            await u.AutoCheckAsync();
            Is(u, false, false);
        }
        using (var u = store ? Store(d.Path, "1.0.0", () => New("1.1.0")) : Make(d.Path, "1.1.0"))
        {
            await u.AutoCheckAsync();
            Is(u, true, true);
        }
    }

    [Fact]
    public async Task The_notice_of_the_exe_does_not_come_back_at_every_start_and_not_now_stays()
    {
        using var d = new TempDir();
        var notices = new List<string>();
        AppUpdates Start(string tag) { var u = Make(d.Path, tag); u.Found = notices.Add; return u; }
        using (var u = Start("1.1.0")) await u.AutoCheckAsync();
        using (var u = Start("1.1.0"))
        {
            await u.AutoCheckAsync(); // asked again, the bell is enough
            Is(u, true, true);
            Assert.Equal(["1.1.0"], notices);
            u.MarkChecked(DateTimeOffset.UtcNow.AddHours(-25));
            await u.AutoCheckAsync(); // once a day, as before
            Assert.Equal(["1.1.0", "1.1.0"], notices);
            u.SkipFound();
        }
        using (var u = Start("1.1.0")) { await u.AutoCheckAsync(); Is(u, false, false); }
        Assert.Equal(2, notices.Count);
        using (var u = Start("1.2.0")) { await u.AutoCheckAsync(); Is(u, true, true); }
        Assert.Equal(["1.1.0", "1.1.0", "1.2.0"], notices);
    }

    [Fact]
    public async Task Off_on_test_profiles()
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
