using System.Reflection;
using Xunit;

namespace Fototeka.Tests;

/// <summary>"Co nowego" once after an update (WhatsNew.cs, 17.12.2026).</summary>
public class WhatsNewTests
{
    static Version V(string s) => Version.Parse(s);

    [Fact]
    public void Shown_only_after_an_update_never_on_a_fresh_install_or_a_downgrade()
    {
        Assert.Equal((true, V("1.2.1")), WhatsNew.Decide(V("1.2.1"), true, true, V("1.3.0")));
        Assert.False(WhatsNew.Decide(V("1.3.0"), true, true, V("1.3.0")).Show);
        Assert.False(WhatsNew.Decide(V("1.4.0"), true, true, V("1.3.0")).Show); // older exe on a shared data folder
        Assert.False(WhatsNew.Decide(null, false, false, V("1.3.0")).Show);      // fresh install
        Assert.Equal((true, (Version?)null), WhatsNew.Decide(null, false, true, V("1.3.0"))); // a version from before this window
    }

    [Fact]
    public void Start_shows_once_and_keeps_the_newest_version()
    {
        using var dir = new TempDir();
        Assert.False(WhatsNew.Start(dir.Path, V("1.2.1"), hasData: false).Pending); // fresh: writes 1.2.1
        Assert.False(WhatsNew.Start(dir.Path, V("1.2.1"), hasData: true).Pending);
        var w = WhatsNew.Start(dir.Path, V("1.3.0"), hasData: true);
        Assert.True(w.Pending);
        Assert.Equal(V("1.2.1"), w.From);
        Assert.False(WhatsNew.Start(dir.Path, V("1.3.0"), hasData: true).Pending); // only once
        Assert.False(WhatsNew.Start(dir.Path, V("1.2.1"), hasData: true).Pending); // the old exe…
        Assert.False(WhatsNew.Start(dir.Path, V("1.3.0"), hasData: true).Pending); // …does not bring it back
    }

    [Fact]
    public void Unknown_previous_version_lists_the_two_newest_and_names_the_rest()
    {
        var (releases, page) = WhatsNew.Parse("""
            {"releases":"https://github.com/kindtools-app/fototeka/releases","versions":[
             {"version":"1.3.0","pl":["a"],"en":["A"]},{"version":"1.2.1","pl":["b"]},
             {"version":"1.2.0","pl":["c"]},{"version":"1.1.0","pl":["d"]},{"version":"1.4.0","pl":["future"]}]}
            """);
        Assert.Equal("https://github.com/kindtools-app/fototeka/releases", page);
        var w = new WhatsNew(V("1.3.0"), releases, page);
        // unknown previous version (Store 1.0.0 → 1.3.0): newest two listed, older named
        var n = w.Get(update: true, "pl");
        Assert.Equal("1.3.0", n.Version);
        Assert.Equal(["1.3.0", "1.2.1"], n.Sections.Select(s => s.Version));
        Assert.Equal(["1.2.0", "1.1.0"], n.More);
        // English text, else English for a language without notes
        Assert.Equal(["A"], w.Get(false, "en").Sections[0].Items);
        Assert.Equal(["A"], w.Get(false, "de").Sections[0].Items);
        // Settings: the whole history, without versions newer than this one
        Assert.Equal(["1.3.0", "1.2.1", "1.2.0", "1.1.0"], w.Get(false, "pl").Sections.Select(s => s.Version));
        Assert.Empty(w.Get(false, "pl").More);
    }

    /// <summary>22.12.2026: 1.4.1 → 1.5.4 (the Store skipped 1.5.0–1.5.3) listed only 1.5.4 and 1.5.3.</summary>
    [Fact]
    public void Update_over_skipped_versions_lists_every_one_of_them()
    {
        using var s = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew.json");
        Assert.NotNull(s);
        using var dir = new TempDir();
        WhatsNew.Start(dir.Path, V("1.4.1"), hasData: true);
        var from = WhatsNew.Start(dir.Path, V("1.5.4"), hasData: true);
        Assert.Equal(V("1.4.1"), from.From);
        foreach (var lang in I18n.Languages)
        {
            var n = from.Get(update: true, lang);
            Assert.Equal(["1.5.4", "1.5.3", "1.5.2", "1.5.0"], n.Sections.Select(x => x.Version));
            Assert.All(n.Sections, x => Assert.NotEmpty(x.Items));
            Assert.Empty(n.More);
        }
    }

    /// <summary>1.5.4 reached the Store with a window that left out 1.5.0 and 1.5.2: 1.5.6 lists all since 1.4.1 (22.12.2026).</summary>
    [Theory]
    [InlineData("1.4.1", "1.5.6", "1.5.6 1.5.5 1.5.4 1.5.3 1.5.2 1.5.0")]
    [InlineData("1.5.4", "1.5.6", "1.5.6 1.5.5 1.5.4 1.5.3 1.5.2 1.5.0")]
    [InlineData("1.5.5", "1.5.6", "1.5.6 1.5.5 1.5.4 1.5.3 1.5.2 1.5.0")]
    [InlineData("1.4.0", "1.5.6", "1.5.6 1.5.5 1.5.4 1.5.3 1.5.2 1.5.0 1.4.1")]
    [InlineData("1.5.6", "1.5.7", "1.5.7")]
    public void Everything_since_1_4_1_is_listed_once_more_in_1_5_6(string from, string to, string listed)
    {
        using var s = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew.json");
        Assert.NotNull(s);
        var releases = WhatsNew.Parse(new StreamReader(s!).ReadToEnd()).Releases.Where(r => r.Version <= V("1.5.6")).ToList();
        releases.Add(new(V("1.5.7"), new Dictionary<string, string[]> { ["pl"] = ["x"] }));
        var n = new WhatsNew(V(to), releases, "") { From = V(from) }.Get(update: true, "pl");
        Assert.Equal(listed.Split(' '), n.Sections.Select(x => x.Version));
        Assert.Empty(n.More);
    }

    [Fact]
    public void Embedded_notes_cover_this_version_in_every_language()
    {
        using var s = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew.json");
        Assert.NotNull(s);
        var (releases, page) = WhatsNew.Parse(new StreamReader(s!).ReadToEnd());
        Assert.StartsWith("https://github.com/kindtools-app/", page);
        var v = typeof(WhatsNew).Assembly.GetName().Version!;
        var current = releases.FirstOrDefault(r => r.Version == new Version(v.Major, v.Minor, v.Build));
        Assert.NotNull(current); // a release without notes would show an empty window
        foreach (var lang in I18n.Languages) Assert.NotEmpty(current!.Items[lang]);
    }
}
