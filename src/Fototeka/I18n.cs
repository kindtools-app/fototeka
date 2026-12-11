using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Fototeka;

/// <summary>
/// Languages of the program. The Polish text itself is the key: <c>T("Usuń z listy")</c> gives the English (German…)
/// text from the embedded <c>lang/&lt;code&gt;.json</c>, or the Polish text when there is no translation.
/// The page gets the same dictionary through <c>/i18n.js</c> (core.js: <c>t()</c>, <c>plural()</c>).
/// Arguments are written <c>{0}</c>, <c>{1}</c>…; a plural is the key "one|few|many" (Polish forms), translated as
/// "one|other". The choice ("" = Windows language) is kept in lang.json in the data folder.
/// </summary>
public static class I18n
{
    public static readonly string[] Languages = ["pl", "en", "de", "es", "fr", "it"];

    /// <summary>"Wesprzyj na Ko-fi" in Settings (the same page as in the Kindtools apps).</summary>
    public const string SupportUrl = "https://ko-fi.com/kindtools";

    static readonly object Lock = new();
    static string? _file;
    static string _choice = "";
    static string _lang = WindowsLanguage();
    static IReadOnlyDictionary<string, string> _dict = Load(_lang);

    /// <summary>What the user picked: a language code, or "" for the Windows language.</summary>
    public static string Choice { get { lock (Lock) return _choice; } }

    /// <summary>The language in use.</summary>
    public static string Lang { get { lock (Lock) return _lang; } }

    /// <summary>Reads the saved choice from the data folder (no file = Windows language).</summary>
    public static void Init(string dataDir)
    {
        string? choice = null;
        var file = Path.Combine(dataDir, "lang.json");
        try
        {
            if (File.Exists(file))
                choice = JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("lang").GetString();
        }
        catch (Exception ex) { FileOps.Log($"lang.json: {ex.Message}"); }
        lock (Lock) _file = file;
        Apply(choice ?? "");
    }

    /// <summary>Switches the language now and saves the choice ("" = Windows language).</summary>
    public static void Set(string choice)
    {
        Apply(choice);
        string? file;
        lock (Lock) file = _file;
        if (file != null) FileOps.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(new { lang = Choice }));
    }

    static void Apply(string choice)
    {
        choice = Languages.Contains(choice) ? choice : "";
        var lang = choice == "" ? WindowsLanguage() : choice;
        var dict = Load(lang);
        lock (Lock) { _choice = choice; _lang = lang; _dict = dict; }
    }

    /// <summary>
    /// "Windows language": the first of the user's preferred languages (Settings → Language, the list that Windows
    /// keeps in order) that the program has, else the display language, else English. The display language alone is
    /// not enough: Polish users often have English Windows with Polish first on their list.
    /// </summary>
    public static string WindowsLanguage()
    {
        string[]? list = null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\International\User Profile");
            list = key?.GetValue("Languages") as string[];
        }
        catch { /* no list: the display language decides */ }
        return Pick(list ?? [], CultureInfo.CurrentUICulture.Name);
    }

    /// <summary>The first language of the list (tags like "pl", "en-US") that the program has; else the display language; else English.</summary>
    public static string Pick(IEnumerable<string> preferred, string display)
    {
        foreach (var tag in preferred.Append(display))
        {
            var two = tag.Split('-')[0].ToLowerInvariant();
            if (Languages.Contains(two)) return two;
        }
        return "en";
    }

    /// <summary>The dictionary of one language (Polish: empty, the keys are the text).</summary>
    public static IReadOnlyDictionary<string, string> Load(string lang)
    {
        if (lang == "pl") return new Dictionary<string, string>();
        using var s = typeof(I18n).Assembly.GetManifestResourceStream($"lang/{lang}.json");
        if (s == null) return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
    }

    /// <summary>The text in the current language; {0}, {1}… are replaced by the arguments.</summary>
    public static string T(string pl, params object?[] args)
    {
        IReadOnlyDictionary<string, string> dict;
        lock (Lock) dict = _dict;
        return Translate(dict, pl, args);
    }

    internal static string Translate(IReadOnlyDictionary<string, string> dict, string pl, params object?[] args)
    {
        var s = dict.TryGetValue(pl, out var tr) ? tr : pl;
        return args.Length == 0 ? s : Format(s, args);
    }

    /// <summary>The word form for n: Polish one / few / many, other languages one / other.</summary>
    public static string Plural(long n, string one, string few, string many)
    {
        string lang;
        IReadOnlyDictionary<string, string> dict;
        lock (Lock) { lang = _lang; dict = _dict; }
        return PluralIn(lang, dict, n, one, few, many);
    }

    internal static string PluralIn(string lang, IReadOnlyDictionary<string, string> dict, long n, string one, string few, string many)
    {
        if (lang == "pl") return n == 1 ? one : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? few : many;
        var forms = (dict.TryGetValue($"{one}|{few}|{many}", out var tr) ? tr : $"{one}|{many}").Split('|');
        bool single = lang == "fr" ? n is 0 or 1 : n == 1;
        return single ? forms[0] : forms[^1];
    }

    static string Format(string s, object?[] args)
    {
        var sb = new StringBuilder(s.Length + 16);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '{' && i + 2 < s.Length && char.IsAsciiDigit(s[i + 1]) && s[i + 2] == '}' && s[i + 1] - '0' < args.Length)
            {
                sb.Append(Convert.ToString(args[s[i + 1] - '0'], CultureInfo.CurrentCulture));
                i += 2;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>The page's language script: served as /i18n.js, loaded before every other script.</summary>
    public static string Script()
    {
        string lang, choice;
        IReadOnlyDictionary<string, string> dict;
        lock (Lock) { lang = _lang; choice = _choice; dict = _dict; }
        var langs = Languages.Select(code => new { code, name = NativeName(code) });
        return "'use strict';\n"
               + $"const LANG = {JsonSerializer.Serialize(lang)};\n"
               + $"const LANG_CHOICE = {JsonSerializer.Serialize(choice)};\n"
               + $"const LANGS = {JsonSerializer.Serialize(langs)};\n"
               + $"const DICT = {JsonSerializer.Serialize(dict)};\n";
    }

    /// <summary>The language's name in itself ("English", "Deutsch").</summary>
    public static string NativeName(string code) => code switch
    {
        "pl" => "Polski",
        "en" => "English",
        "de" => "Deutsch",
        "es" => "Español",
        "fr" => "Français",
        "it" => "Italiano",
        _ => code,
    };
}
