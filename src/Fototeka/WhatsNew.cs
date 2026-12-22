using System.Reflection;
using System.Text.Json;

namespace Fototeka;

/// <summary>
/// "Co nowego": the first start after an update (from the Store or from GitHub) shows once what has changed.
/// The version of the last start is kept in version.json in the data folder; a newer version on start = an update.
/// A fresh install (no version.json and no folders in the library yet) shows nothing. The notes are the embedded
/// whatsnew.json (the same texts as "What's new" in the Store, 6 languages), so the window works without internet.
/// Kept free of anything Fototeka-specific but the file names, so the other Kindtools apps can take it over.
/// </summary>
public sealed class WhatsNew
{
    /// <summary>How many versions the window lists when the previous version is unknown (older than 1.3.0); the rest are
    /// only named ("…oraz zmiany z 1.1.0"). With a known one the window lists every version since, however many were skipped.</summary>
    public const int MaxSectionsUnknown = 2;

    /// <summary>The Store went from 1.4.1 to 1.5.4, whose window left out 1.5.0 and 1.5.2. So an update from any version
    /// in between (1.5.0–1.5.5) to a later one lists everything since 1.4.1 once more.</summary>
    static readonly Version FullSince = new(1, 4, 1), FullAgain = new(1, 5, 6);

    sealed class State { public string? LastRun { get; set; } }
    public sealed record Release(Version Version, IReadOnlyDictionary<string, string[]> Items);
    public sealed record Section(string Version, string[] Items);
    public sealed record Notes(string Version, Section[] Sections, string[] More);

    readonly IReadOnlyList<Release> _releases;
    readonly Version _current;

    /// <summary>Set on start when this start is the first one after an update: the version that ran before
    /// (null = unknown, an older version that did not keep it yet).</summary>
    public bool Pending { get; private set; }
    public Version? From { get; init; }

    /// <summary>The page with all releases (from whatsnew.json).</summary>
    public string ReleasesPage { get; }

    public WhatsNew(Version current, IReadOnlyList<Release> releases, string releasesPage)
    {
        _current = current;
        _releases = releases.OrderByDescending(r => r.Version).ToList();
        ReleasesPage = releasesPage;
    }

    /// <summary>Reads the embedded notes, decides whether this start shows the window and saves this version.</summary>
    public static WhatsNew Start(string dataDir, Version current, bool hasData)
    {
        var (releases, page) = LoadEmbedded();
        var file = Path.Combine(dataDir, "version.json");
        Version? last = null;
        bool known = false;
        try
        {
            if (File.Exists(file))
            {
                known = true;
                Version.TryParse(JsonSerializer.Deserialize<State>(File.ReadAllText(file))?.LastRun, out last);
            }
        }
        catch (Exception ex) { FileOps.Log($"version.json: {ex.Message}"); }
        var (show, from) = Decide(known ? last : null, known, hasData, current);
        var w = new WhatsNew(current, releases, page) { Pending = show, From = from };
        // never write an older version over a newer one (the Store and the exe build can share one data folder)
        if (last == null || current > last)
        {
            try { FileOps.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(new State { LastRun = Format(current) })); }
            catch (Exception ex) { FileOps.Log($"version.json: {ex.Message}"); }
        }
        if (w.Pending) FileOps.Log($"co nowego: {(w.From is { } f ? Format(f) : "?")} → {Format(current)}");
        return w;
    }

    /// <summary>Show the window? known = version.json was there; hasData = the library already has folders.</summary>
    public static (bool Show, Version? From) Decide(Version? last, bool known, bool hasData, Version current)
    {
        if (last != null) return (current > last, last);
        // no version kept: an older Fototeka (before this window) if it has a library, else a fresh install
        return (!known && hasData, null);
    }

    /// <summary>
    /// What the window lists. update = after an update: all versions since the one that ran before, newest first
    /// (the Store often skips a few; see also FullSince). Otherwise (Settings): the whole history up to this version.
    /// </summary>
    public Notes Get(bool update, string lang)
    {
        var upTo = _releases.Where(r => r.Version <= _current).ToList();
        var since = From > FullSince && From < FullAgain && _current >= FullAgain ? FullSince : From;
        var list = update ? upTo.Where(r => since == null || r.Version > since).ToList() : upTo;
        int max = update && From == null ? MaxSectionsUnknown : list.Count;
        var shown = list.Take(max).Select(r => new Section(Format(r.Version), ItemsIn(r, lang))).ToArray();
        var more = list.Skip(max).Select(r => Format(r.Version)).ToArray();
        return new Notes(Format(_current), shown, more);
    }

    static string[] ItemsIn(Release r, string lang) =>
        r.Items.TryGetValue(lang, out var a) ? a : r.Items.TryGetValue("en", out var en) ? en : r.Items.Values.FirstOrDefault() ?? [];

    static string Format(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    public static (List<Release> Releases, string Page) Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<Release>();
        foreach (var v in root.GetProperty("versions").EnumerateArray())
        {
            if (!Version.TryParse(v.GetProperty("version").GetString(), out var ver)) continue;
            var items = new Dictionary<string, string[]>();
            foreach (var p in v.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Array)
                    items[p.Name] = p.Value.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s != "").ToArray();
            list.Add(new Release(ver, items));
        }
        return (list, root.TryGetProperty("releases", out var page) ? page.GetString() ?? "" : "");
    }

    static (List<Release>, string) LoadEmbedded()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("whatsnew.json");
            if (s != null) return Parse(new StreamReader(s).ReadToEnd());
        }
        catch (Exception ex) { FileOps.Log($"whatsnew.json: {ex.Message}"); }
        return ([], "");
    }
}
