namespace Fototeka.Vlc;

/// <summary>
/// The embedded minimal VLC 3 (64-bit): libvlc, libvlccore and the plugins for MP4/MOV with HEVC, H.264 and AAC
/// (VideoLAN, LGPL/GPL: COPYING.txt and VERSION.txt inside name the version and where its sources are).
/// </summary>
public static class VlcPack
{
    public static Stream Open() =>
        typeof(VlcPack).Assembly.GetManifestResourceStream("vlc-mini.zip")
        ?? throw new FileNotFoundException("Brak VLC w programie: vlc-mini.zip");
}
