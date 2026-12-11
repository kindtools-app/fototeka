using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fototeka.Tests;

/// <summary>Set up once before any test.</summary>
static class TestSetup
{
    [ModuleInitializer]
    internal static void Init()
    {
        // tests run in Polish (their messages are checked in Polish), whatever the Windows language
        I18n.Set("pl");
        // like the program (MagickDecoder): one thread per image. Tests that write a picture with ImageMagick before
        // MagickDecoder was touched ran its default OpenMP threads, and about 1 run in 13 crashed with a stack overflow.
        ImageMagick.ResourceLimits.Thread = 1;
    }
}

/// <summary>
/// Languages: every text of the page (index.html, t() / et() / plural() in the scripts) and of the program (T()) has a
/// translation in every language, with the same {0} {1}… and no leftovers of removed texts.
/// </summary>
public class I18nTests
{
    static string Src([CallerFilePath] string me = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src", "Fototeka"));

    static string UnescapeJs(string s) => Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", var c => c });
    static string UnescapeCs(string s) => Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", "r" => "\r", var c => c });

    /// <summary>Every key the program asks for (Polish text).</summary>
    internal static SortedSet<string> Keys()
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var www = Path.Combine(Src(), "wwwroot");
        const string Lit = @"'((?:[^'\\]|\\.)*)'";
        foreach (var file in Directory.GetFiles(www, "*.js").Where(f => !Path.GetFileName(f).StartsWith("leaflet")))
        {
            var js = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(js, @"\b(?:t|et)\(\s*" + Lit)) keys.Add(UnescapeJs(m.Groups[1].Value));
            foreach (Match m in Regex.Matches(js, @"\bplural\((?:[^,()]|\([^()]*\))+,\s*" + Lit + @"\s*,\s*" + Lit + @"\s*,\s*" + Lit + @"\s*\)"))
                keys.Add(string.Join('|', UnescapeJs(m.Groups[1].Value), UnescapeJs(m.Groups[2].Value), UnescapeJs(m.Groups[3].Value)));
        }
        // static page: the same texts core.js translatePage() goes through
        var html = File.ReadAllText(Path.Combine(www, "index.html"));
        html = Regex.Replace(html, @"<!--.*?-->|<script\b.*?</script>|<style\b.*?</style>", "", RegexOptions.Singleline);
        foreach (Match m in Regex.Matches(html, @"\b(?:title|placeholder|aria-label)=""([^""]*)"""))
            AddPageText(keys, m.Groups[1].Value);
        foreach (Match m in Regex.Matches(html, @">([^<]+)<")) AddPageText(keys, m.Groups[1].Value);
        foreach (var file in Directory.GetFiles(Src(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"(?<![\w.])(?:I18n\.)?T\(\s*""((?:[^""\\]|\\.)*)"""))
                keys.Add(UnescapeCs(m.Groups[1].Value));
        return keys;
    }

    static void AddPageText(SortedSet<string> keys, string raw)
    {
        var s = WebUtility.HtmlDecode(raw).Trim();
        if (s.Length > 0 && s.Any(char.IsLetter)) keys.Add(s);
    }

    static Dictionary<string, string> Dict(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Src(), "lang", lang + ".json")))!;

    static string Args(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());

    public static TheoryData<string> Translated => new(I18n.Languages.Where(l => l != "pl"));

    [Theory, MemberData(nameof(Translated))]
    public void Every_text_has_a_translation_and_no_old_ones_are_left(string lang)
    {
        var keys = Keys();
        var dict = Dict(lang);
        var missing = keys.Where(k => !dict.ContainsKey(k)).ToList();
        var extra = dict.Keys.Where(k => !keys.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"{lang}: brak {missing.Count}:\n" + JsonSerializer.Serialize(missing, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.True(extra.Count == 0, $"{lang}: nieużywane {extra.Count}:\n" + string.Join("\n", extra));
    }

    [Theory, MemberData(nameof(Translated))]
    public void Translations_keep_the_placeholders_and_plural_forms(string lang)
    {
        foreach (var (k, v) in Dict(lang))
        {
            Assert.True(Args(k) == Args(v), $"{lang}: {{n}} różne w „{k}” → „{v}”");
            Assert.False(string.IsNullOrWhiteSpace(v), $"{lang}: puste „{k}”");
            if (k.Count(c => c == '|') == 2) Assert.True(v.Split('|').Length == 2, $"{lang}: liczba mnoga „{k}” → „{v}” (one|other)");
        }
    }

    [Fact]
    public void Windows_language_is_the_first_of_the_users_list_that_the_program_has()
    {
        Assert.Equal("pl", I18n.Pick(["pl", "en-US"], "en-US")); // English Windows, Polish first on the list
        Assert.Equal("de", I18n.Pick([], "de-DE"));
        Assert.Equal("fr", I18n.Pick(["sv-SE", "fr-CA"], "sv-SE"));
        Assert.Equal("en", I18n.Pick(["sv-SE"], "sv-SE"));
    }

    [Fact]
    public void Polish_plurals_have_three_forms_other_languages_two()
    {
        var none = new Dictionary<string, string>();
        string Pl(long n) => I18n.PluralIn("pl", none, n, "plik", "pliki", "plików");
        Assert.Equal(["plik", "pliki", "plików", "plików", "pliki", "plików"], new long[] { 1, 2, 5, 12, 22, 25 }.Select(Pl));
        var en = new Dictionary<string, string> { ["plik|pliki|plików"] = "file|files" };
        Assert.Equal("file", I18n.PluralIn("en", en, 1, "plik", "pliki", "plików"));
        Assert.Equal("files", I18n.PluralIn("en", en, 0, "plik", "pliki", "plików"));
        Assert.Equal("file", I18n.PluralIn("fr", en, 0, "plik", "pliki", "plików"));
    }

    [Fact]
    public void Arguments_go_in_once_and_untranslated_text_stays_Polish()
    {
        var en = new Dictionary<string, string> { ["Usunięto z listy: {0}"] = "Removed from the list: {0}" };
        Assert.Equal("Removed from the list: D:\\{1}", I18n.Translate(en, "Usunięto z listy: {0}", "D:\\{1}"));
        Assert.Equal("Coś nowego 5", I18n.Translate(en, "Coś nowego {0}", 5));
    }

    [Fact]
    public void Every_language_file_is_built_into_the_exe()
    {
        foreach (var lang in I18n.Languages.Where(l => l != "pl"))
            Assert.NotEmpty(I18n.Load(lang));
    }
}
