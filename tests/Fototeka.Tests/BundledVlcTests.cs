using System.IO.Compression;

namespace Fototeka.Tests;

/// <summary>The minimal VLC built into the program: HEVC phone videos work on a PC without VLC.</summary>
public class BundledVlcTests
{
    static byte[] Zip(params string[] names)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var n in names)
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(n);
        return ms.ToArray();
    }

    [Fact]
    public void The_pack_is_unpacked_once_and_old_versions_are_removed()
    {
        using var t = new TempDir();
        var root = t.Sub("vlc");
        var old = t.Sub("vlc", "0123456789abcdef");                 // an older VLC
        File.WriteAllText(Path.Combine(old, ".ok"), "old");
        var interrupted = t.Sub("vlc", "aaaaaaaaaaaaaaaa");         // this version, unpack cut short (no .ok)
        File.WriteAllText(Path.Combine(interrupted, "half.dll"), "x");
        var zip = Zip("libvlc.dll", "plugins/codec/libavcodec_plugin.dll");
        int opened = 0;
        Stream Open() { opened++; return new MemoryStream(zip); }

        var dir = BundledVlc.Unpack(root, new string('a', 64), Open);
        Assert.Equal(interrupted, dir);
        Assert.True(File.Exists(Path.Combine(dir, "plugins", "codec", "libavcodec_plugin.dll")));
        Assert.False(File.Exists(Path.Combine(dir, "half.dll")));
        Assert.False(Directory.Exists(old));
        Assert.Single(Directory.GetDirectories(root));               // no temporary folder left

        Assert.Equal(dir, BundledVlc.Unpack(root, new string('a', 64), Open));
        Assert.Equal(1, opened);                                     // the next start uses the unpacked copy
    }

    [Fact]
    public void The_program_carries_libvlc_with_the_plugins_for_phone_videos()
    {
        Assert.True(BundledVlc.Available);
        Assert.Matches("^[0-9A-Fa-f]{64}$", BundledVlc.PackId!);
        using var z = new ZipArchive(Fototeka.Vlc.VlcPack.Open());
        var names = z.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new[]
        {
            "libvlc.dll", "libvlccore.dll", "COPYING.txt",
            "plugins/video_output/libdrawable_plugin.dll", // the picture in our window, not in one VLC opens itself
            "plugins/demux/libmp4_plugin.dll",                  // MP4/MOV
            "plugins/codec/libavcodec_plugin.dll",              // HEVC, H.264, AAC
            "plugins/video_output/libvmem_plugin.dll",          // thumbnails
            "plugins/video_chroma/libchain_plugin.dll",         // thumbnails of rotated videos (rotation + scaling + colours)
            "plugins/video_output/libdirect3d11_plugin.dll",    // the player
            "plugins/audio_output/libmmdevice_plugin.dll",
        }) Assert.Contains(f, names);
    }
}
