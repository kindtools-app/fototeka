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
    public void Unknown_previous_version_lists_the_two_newest()
    {
        var (releases, page) = WhatsNew.Parse("""
            {"releases":"https://github.com/kindtools-app/fototeka/releases","versions":[
             {"version":"1.3.0","pl":["a"],"en":["A"]},{"version":"1.2.1","pl":["b"]},
             {"version":"1.2.0","pl":["c"]},{"version":"1.1.0","pl":["d"]},{"version":"1.4.0","pl":["future"]}]}
            """);
        Assert.Equal("https://github.com/kindtools-app/fototeka/releases", page);
        var w = new WhatsNew(V("1.3.0"), releases, page);
        // unknown previous version (Store 1.0.0 → 1.3.0): newest two listed
        var n = w.Get(update: true, "pl");
        Assert.Equal("1.3.0", n.Version);
        Assert.Equal(["1.3.0", "1.2.1"], n.Sections.Select(s => s.Version));
        // English text, else English for a language without notes
        Assert.Equal(["A"], w.Get(false, "en").Sections[0].Items);
        Assert.Equal(["A"], w.Get(false, "de").Sections[0].Items);
        // Settings: the whole history, without versions newer than this one
        Assert.Equal(["1.3.0", "1.2.1", "1.2.0", "1.1.0"], w.Get(false, "pl").Sections.Select(s => s.Version));
    }

    /// <summary>25.12.2026: after an update at most the two newest versions, however many were skipped, and none that was already there.</summary>
    [Theory]
    [InlineData("1.4.1", "1.6.1", "1.6.1 1.6.0")]
    [InlineData("1.5.6", "1.6.1", "1.6.1 1.6.0")]
    [InlineData("1.5.7", "1.6.1", "1.6.1 1.6.0")]
    [InlineData("1.6.0", "1.6.1", "1.6.1")]
    [InlineData("1.6.0", "1.7.0", "1.7.0 1.6.1")]
    [InlineData("1.4.1", "1.5.6", "1.5.6 1.5.5")]
    public void Update_lists_at_most_the_two_newest_versions(string from, string to, string listed)
    {
        using var dir = new TempDir();
        WhatsNew.Start(dir.Path, V(from), hasData: true);
        var w = WhatsNew.Start(dir.Path, V(to), hasData: true);
        Assert.Equal(V(from), w.From);
        foreach (var lang in I18n.Languages)
        {
            var n = w.Get(update: true, lang);
            Assert.Equal(listed.Split(' '), n.Sections.Select(x => x.Version));
            Assert.All(n.Sections, x => Assert.NotEmpty(x.Items));
        }
    }

    /// <summary>From 1.6.0 on the window groups the items: every one needs its kind, in every language in the same order.</summary>
    [Fact]
    public void Every_item_since_1_6_0_has_a_kind()
    {
        using var s = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew.json");
        var releases = WhatsNew.Parse(new StreamReader(s!).ReadToEnd()).Releases;
        foreach (var r in releases)
        {
            Assert.DoesNotContain("kinds", r.Items.Keys); // not a language
            if (r.Version < V("1.6.0")) { Assert.Null(r.Kinds); continue; }
            Assert.NotNull(r.Kinds);
            Assert.All(r.Kinds!, k => Assert.Contains(k, WhatsNew.Kinds));
            foreach (var lang in I18n.Languages) Assert.Equal(r.Kinds!.Length, r.Items[lang].Length);
        }
        var shown = new WhatsNew(V("1.6.1"), releases, "").Get(update: false, "pl").Sections;
        Assert.Equal(releases.First(r => r.Version == V("1.6.1")).Kinds, shown[0].Kinds); // reaches the page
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
