namespace Fototeka;

/// <summary>
/// Folders with copies of photos made in Fototeka up to 1.6.1 ("Album…"). Such a folder holds a hidden marker file, and the
/// library scan skips it: the copies would show up twice and as duplicates. No new ones are made: "Kopiuj do…"
/// (Transfer.cs) copies into an ordinary folder. The albums of the page are in PhotoAlbums.cs.
/// </summary>
public static class Albums
{
    public const string Marker = ".fototeka-album";

    public static bool IsAlbum(string dir) => File.Exists(Path.Combine(dir, Marker));
}
