using System.Text.Json;

namespace Fototeka;

/// <summary>
/// Where the window was when it closed (window.json in the data folder), so that the next start opens it the same way.
/// Rect = the size and place of the not maximized window in screen pixels, also when it closed maximized;
/// Scale = the Windows scale then (1.5 = 150 %), so that after a change the window keeps its size as the user sees it.
/// </summary>
public sealed record WindowPlace(bool Maximized, ScreenRect Rect, double Scale)
{
    static string FileIn(string dataDir) => Path.Combine(dataDir, "window.json");

    /// <summary>null: never saved, or the file is damaged (the window then opens as on the first start).</summary>
    public static WindowPlace? Load(string dataDir)
    {
        try
        {
            var file = FileIn(dataDir);
            if (!File.Exists(file)) return null;
            var p = JsonSerializer.Deserialize<WindowPlace>(File.ReadAllText(file));
            return p is { Rect: { Width: > 0, Height: > 0 }, Scale: > 0 } ? p : null;
        }
        catch (Exception ex) { FileOps.Log($"window.json: {ex.Message}"); return null; }
    }

    public void Save(string dataDir)
    {
        try { FileOps.WriteAtomic(FileIn(dataDir), JsonSerializer.SerializeToUtf8Bytes(this)); }
        catch (Exception ex) { FileOps.Log($"window.json: {ex.Message}"); }
    }
}
