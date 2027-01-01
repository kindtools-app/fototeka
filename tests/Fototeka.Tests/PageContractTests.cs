using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Fototeka.Tests;

/// <summary>
/// Names shared by the program (C#) and its page (JavaScript). Nothing else notices when one side is renamed: the build
/// passes and a feature silently stops working (#54).
/// </summary>
public class PageContractTests
{
    static string Src([CallerFilePath] string me = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src", "Fototeka"));

    /// <summary>The app's own scripts without comments (Leaflet is somebody else's).</summary>
    static string Scripts() => string.Join("\n", Directory.GetFiles(Path.Combine(Src(), "wwwroot"), "*.js")
        .Where(f => !Path.GetFileName(f).StartsWith("leaflet", StringComparison.Ordinal))
        .Select(f => Regex.Replace(File.ReadAllText(f), @"/\*\*.*?\*/|(?<=^|\s)//[^\n]*", "", RegexOptions.Singleline)));

    /// <summary>Fields of one photo sent to the page (Library.ClientItem).</summary>
    static List<string> Sent()
    {
        var body = Regex.Match(File.ReadAllText(Path.Combine(Src(), "Library.cs")), @"object ClientItem\(Photo p\) => new\s*\{(.*?)\n    \};", RegexOptions.Singleline);
        Assert.True(body.Success, "nie znaleziono Library.ClientItem");
        var names = Regex.Matches(body.Groups[1].Value, @"^\s*(\w+) = ", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.True(names.Count >= 20, "za mało pól: " + string.Join(", ", names));
        return names;
    }

    /// <summary>The list of a photo's fields in core.js: sent by the program (true) or added by the page itself (false).</summary>
    static Dictionary<string, bool> Documented()
    {
        var doc = Regex.Match(File.ReadAllText(Path.Combine(Src(), "wwwroot", "core.js")), @"@typedef \{Object\} Photo\b(.*?)\*/", RegexOptions.Singleline);
        Assert.True(doc.Success, "nie znaleziono opisu Photo w core.js");
        return Regex.Matches(doc.Groups[1].Value, @"@property \{[^}]+\} (\w+)([^\n]*)").ToDictionary(m => m.Groups[1].Value, m => !m.Groups[2].Value.Contains("(page)"));
    }

    [Fact]
    public void Every_field_of_a_photo_is_known_and_used_on_the_page()
    {
        var sent = Sent();
        Assert.Equal(sent.Order(StringComparer.Ordinal), Documented().Where(d => d.Value).Select(d => d.Key).Order(StringComparer.Ordinal));
        var js = Scripts();
        var unused = sent.Where(f => !Regex.IsMatch(js, $@"\b[abp]\.{f}\b")).ToList();
        Assert.True(unused.Count == 0, "strona nie używa pól: " + string.Join(", ", unused));
    }

    [Fact]
    public void The_page_reads_no_field_that_a_photo_does_not_have()
    {
        // on the page "p" is a photo; its fields have one or two letters, longer names there belong to other things
        var known = Documented().Keys.ToHashSet();
        var read = Regex.Matches(Scripts(), @"\bp\.([a-z]{1,2})\b").Select(m => m.Groups[1].Value).Distinct();
        var unknown = read.Where(f => !known.Contains(f)).ToList();
        Assert.True(unknown.Count == 0, "strona czyta nieznane pola: " + string.Join(", ", unknown));
    }

    // all scripts share one scope: a second function of the same name silently takes the place of the first one
    [Fact]
    public void Every_name_is_defined_in_one_script_only()
    {
        var www = Path.Combine(Src(), "wwwroot");
        var twice = Regex.Matches(File.ReadAllText(Path.Combine(www, "index.html")), "<script src=\"([^\"]+)\"").Select(m => m.Groups[1].Value)
            .Where(f => File.Exists(Path.Combine(www, f)))
            .SelectMany(f => Regex.Matches(File.ReadAllText(Path.Combine(www, f)), @"^(?:async )?(?:function\*?|const|let|class) ([\w$]+)", RegexOptions.Multiline).Select(m => (Name: m.Groups[1].Value, File: f)))
            .GroupBy(x => x.Name).Where(g => g.Count() > 1).Select(g => g.Key + ": " + string.Join(" i ", g.Select(x => x.File))).ToList();
        Assert.True(twice.Count == 0, "ta sama nazwa dwa razy: " + string.Join(", ", twice));
    }

    [Fact]
    public void Every_function_the_program_calls_exists_on_the_page()
    {
        var called = Directory.GetFiles(Src(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"window\.(foto\w+)\(").Select(m => m.Groups[1].Value))
            .Distinct().ToList();
        Assert.True(called.Count >= 8, "za mało funkcji: " + string.Join(", ", called));
        var js = Scripts();
        var defined = Regex.Matches(js, @"window\.(foto\w+) = ").Select(m => m.Groups[1].Value).ToHashSet();
        var missing = called.Where(f => !defined.Contains(f)).ToList();
        Assert.True(missing.Count == 0, "brak na stronie: " + string.Join(", ", missing));
        // and the other way: a function nobody calls is a leftover of a rename
        var idle = defined.Where(f => !called.Contains(f)).ToList();
        Assert.True(idle.Count == 0, "program nie woła: " + string.Join(", ", idle));
    }
}
