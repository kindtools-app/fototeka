using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Fototeka;

/// <summary>
/// The minimal VLC embedded in the program (Fototeka.Vlc, ~13 MB): used for HEVC phone videos when no 64-bit VLC is
/// installed. Unpacked once into &lt;data folder&gt;\vlc\&lt;pack id&gt; (libvlc loads plugins from files); a new pack
/// (another VLC version) gets a new folder and the old ones are removed. The pack id is the zip's hash, written into
/// this assembly at build time, so checking for an unpacked copy does not load the 13 MB assembly.
/// </summary>
public static class BundledVlc
{
    const string Done = ".ok"; // written last: a folder without it is an interrupted unpack

    /// <summary>Hash of the embedded pack (null in a build without it).</summary>
    public static string? PackId { get; } = typeof(BundledVlc).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "VlcPack" && !string.IsNullOrEmpty(a.Value))?.Value;

    public static bool Available => PackId != null;

    static readonly Lazy<string?> Unpacked = new(() =>
    {
        if (PackId == null) return null;
        try { return Unpack(Path.Combine(Program.DataDir, "vlc"), PackId, OpenPack); }
        catch (Exception ex)
        {
            FileOps.Log($"VLC: nie udało się rozpakować wbudowanego VLC: {ex.Message}");
            return null;
        }
    });

    /// <summary>The folder with libvlc.dll (unpacked on first use), or null.</summary>
    public static string? Dir() => Unpacked.Value;

    [MethodImpl(MethodImplOptions.NoInlining)] // loads Fototeka.Vlc only here
    static Stream OpenPack() => Fototeka.Vlc.VlcPack.Open();

    /// <summary>Unpacks the pack into root\id (unless already there) and removes other versions.</summary>
    internal static string Unpack(string root, string id, Func<Stream> open)
    {
        var name = id.Length > 16 ? id[..16] : id;
        var dir = Path.Combine(root, name);
        if (!File.Exists(Path.Combine(dir, Done)))
        {
            Directory.CreateDirectory(root);
            var tmp = Path.Combine(root, ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var s = open()) ZipFile.ExtractToDirectory(s, tmp);
                File.WriteAllText(Path.Combine(tmp, Done), id);
                if (Directory.Exists(dir)) Directory.Delete(dir, true); // an interrupted unpack
                Directory.Move(tmp, dir);
            }
            catch when (File.Exists(Path.Combine(dir, Done))) { } // another Fototeka unpacked it at the same time
            finally { if (Directory.Exists(tmp)) try { Directory.Delete(tmp, true); } catch { } }
        }
        foreach (var old in Directory.EnumerateDirectories(root))
            if (!Path.GetFileName(old).Equals(name, StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(old, true); } catch { } // e.g. still loaded by another running Fototeka
        return dir;
    }
}
