using System.Text.RegularExpressions;

namespace Fototeka;

/// <summary>
/// Half-made copies beside the photos ("IMG_1.jpg.1a2b3c4d.fototeka.tmp"): FileOps.CopyComplete takes its own away, but not
/// after a power cut or when the program was killed (fototeka#94). The original goes only after the copy got its real name, so
/// nothing is lost with them. The library scan notes them; a day old, they go to the Recycle Bin.
/// </summary>
public static partial class Leftovers
{
    static readonly TimeSpan Age = TimeSpan.FromDays(1);

    [GeneratedRegex(@"^(.+)\.[0-9a-f]{8}\.fototeka\.tmp$")]
    private static partial Regex Name();

    /// <summary>Exactly the names CopyComplete gives, and only for a photo or a video.</summary>
    public static bool Is(string path) =>
        path.EndsWith(".fototeka.tmp", StringComparison.Ordinal) && Name().Match(Path.GetFileName(path)) is { Success: true } m && Library.IsMedia(m.Groups[1].Value);

    /// <summary>By the later of its dates: a finished copy gets the old date of its photo a moment before its real name.</summary>
    internal static bool IsOld(DateTime created, DateTime written, DateTime now) => now - (created > written ? created : written) > Age;

    /// <summary>
    /// Sends the old ones to the Recycle Bin; returns how many. Not while files are being copied or moved (then after the next
    /// scan), and not on a drive without a Recycle Bin: Windows would ask there, out of the blue, whether to delete for good.
    /// </summary>
    internal static int Clean(IReadOnlyList<string> found, DateTime now, Action<IReadOnlyList<string>>? recycle = null, Func<string, bool>? hasBin = null)
    {
        if (found.Count == 0) return 0;
        using var gate = FileJobs.TryEnter();
        if (gate == null) return 0;
        hasBin ??= FileOps.HasRecycleBin;
        var old = found.Where(Is).Select(f => new FileInfo(f)).Where(f => f.Exists && IsOld(f.CreationTimeUtc, f.LastWriteTimeUtc, now))
            .Select(f => f.FullName).Where(f => hasBin(Path.GetPathRoot(f) ?? "")).ToList();
        if (old.Count == 0) return 0;
        var failed = FileOps.RecycleEach(old, recycle);
        FileOps.Log($"resztki po przerwanym kopiowaniu: do Kosza {old.Count - failed.Count}, nieudane: {failed.Count}");
        return old.Count - failed.Count;
    }

    /// <summary>After a scan, on its own thread.</summary>
    public static void Clean(Library library)
    {
        try { Clean(library.LeftCopies, DateTime.UtcNow); }
        catch (Exception ex) { FileOps.LogQuiet("resztki po przerwanym kopiowaniu", ex); }
    }
}
