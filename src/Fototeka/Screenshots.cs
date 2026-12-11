using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fototeka;

/// <summary>
/// Telling screenshots and pictures from the internet apart from photos taken with a camera.
/// Automatic rule (works on the metadata already read during the scan, so it costs nothing):
///   - the name or a folder says so: Screenshot_…, "Zrzut ekranu …", …\Screenshots\, Screen recordings…;
///   - otherwise a picture without camera make/model is not a camera photo when it is a PNG/GIF/WebP/BMP
///     or has no EXIF date either (downloaded images, memes, edited exports, images saved from messengers);
///   - anything with a camera in EXIF (all phone/camera photos and HEIC) counts as a photo.
/// The user can correct single photos; that choice is kept in screenshots.json (path → true/false) and wins.
/// </summary>
public static partial class Screenshots
{
    [GeneratedRegex(@"screen[\s_-]?shot|screen[\s_-]?capture|screen[\s_-]?record|zrzut[\s_-]?ekranu|nagrani[ea][\s_-]?ekranu|scrnli", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();

    // the folder the file is in (not the whole path: a library folder like "D:\screenshots-backup\Aparat" must not count)
    [GeneratedRegex(@"^(screen[\s_-]?shots?|zrzuty[\s_-]ekranu|screen[\s_-]?recordings?|nagrania[\s_-]ekranu)$", RegexOptions.IgnoreCase)]
    private static partial Regex FolderPattern();

    static readonly HashSet<string> NonCameraFormats = new(StringComparer.OrdinalIgnoreCase) { ".png", ".gif", ".webp", ".bmp" };

    public static bool Auto(Photo p)
    {
        if (NamePattern().IsMatch(p.Name) || FolderPattern().IsMatch(Path.GetFileName(p.Dir.TrimEnd('\\')))) return true;
        if (p.Video) return false; // only screen recordings (matched by name) count among videos
        if (!string.IsNullOrWhiteSpace(p.M.Cam)) return false;
        return NonCameraFormats.Contains(Path.GetExtension(p.Path)) || p.M.Taken == null;
    }
}

public sealed partial class Library
{
    // manual corrections of the automatic rule: path -> is a screenshot
    readonly JsonStore<Dictionary<string, bool>> _shots;
    string ShotsFile => System.IO.Path.Combine(_dataDir, "screenshots.json");

    JsonStore<Dictionary<string, bool>> OpenShots() => new(ShotsFile,
        () => new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
        json => new Dictionary<string, bool>(JsonSerializer.Deserialize<Dictionary<string, bool>>(json) ?? [], StringComparer.OrdinalIgnoreCase),
        d => JsonSerializer.SerializeToUtf8Bytes(d));

    /// <summary>Is the item a screenshot / internet picture (manual choice first, then the automatic rule)?</summary>
    public bool IsScreenshot(Photo p) =>
        _shots.Read(p.Path, static (d, path) => d.TryGetValue(path, out var manual) ? manual : (bool?)null) ?? Screenshots.Auto(p);

    bool HasManualShot(Photo p) => _shots.Read(p.Path, static (d, path) => d.ContainsKey(path));

    /// <summary>Marks items as screenshot (true) / photo (false); null forgets the manual choice (back to automatic).</summary>
    public void SetScreenshot(IEnumerable<Photo> items, bool? on) => _shots.Update(d =>
    {
        foreach (var p in items)
        {
            if (on == null || on == Screenshots.Auto(p)) d.Remove(p.Path); // same as automatic: nothing to remember
            else d[p.Path] = on.Value;
        }
        return true;
    });

    void MovedShot(string from, string to) => _shots.Update(d =>
    {
        if (!d.Remove(from, out var v)) return false;
        d[to] = v;
        return true;
    });
}
