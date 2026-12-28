namespace Fototeka;

/// <summary>
/// Folder browser for "add folders": unlike the Windows folder picker it shows what is inside a folder
/// (how many photos / videos, previews), so the user can decide before adding it.
/// </summary>
public static class Browse
{
    public sealed record Place(string Name, string Path, string Kind);
    public sealed record Dir(string Name, string Path, int Media, bool More, bool Sub);
    public sealed record MediaFile(string Name, string Path, bool Video);
    public sealed record Listing(string? Path, string? Parent, string Name, List<Place> Places, List<Dir> Dirs, List<MediaFile> Files, int FileCount, bool FilesMore, bool Album = false);
    public sealed record Count(int Photos, int Videos, int Folders, bool Capped);

    /// <summary>Per-folder cap when counting the media directly inside a subfolder (keeps huge folders fast).</summary>
    const int DirCountCap = 999;
    /// <summary>Media files returned for previews of the current folder.</summary>
    public const int PreviewFiles = 120;

    static bool IsVideo(string path) => Library.VideoExtensions.Contains(System.IO.Path.GetExtension(path));

    static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        RecurseSubdirectories = false,
    };

    /// <summary>
    /// The folders shown in "add folders" since the program started: a preview is drawn only for a file directly in one of
    /// them (/api/fthumb), so the page cannot ask about any other place on the disks.
    /// </summary>
    public sealed class Shown
    {
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _folders = new(StringComparer.OrdinalIgnoreCase);

        public Listing Add(Listing l)
        {
            if (l.Path != null) _folders[Key(l.Path)] = 0;
            return l;
        }

        public bool Has(string file)
        {
            try { return System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)) is { } dir && _folders.ContainsKey(Key(dir)); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; } // not a path at all
        }

        static string Key(string dir) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(dir));
    }

    /// <summary>Start page: user folders and drives.</summary>
    public static Listing Start()
    {
        var places = new List<Place>();
        void Add(string name, Environment.SpecialFolder f, string kind)
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && !places.Any(x => x.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))
                places.Add(new(name, p, kind));
        }
        Add(T("Obrazy"), Environment.SpecialFolder.MyPictures, "pictures");
        Add(T("Wideo"), Environment.SpecialFolder.MyVideos, "videos");
        Add(T("Pulpit"), Environment.SpecialFolder.DesktopDirectory, "desktop");
        var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) places.Add(new(T("Pobrane"), downloads, "downloads"));
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive) && Directory.Exists(oneDrive)) places.Add(new("OneDrive", oneDrive, "cloud"));
        Add(T("Folder użytkownika"), Environment.SpecialFolder.UserProfile, "home");

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (d.DriveType == DriveType.Removable ? T("Dysk wymienny") : T("Dysk lokalny")) : d.VolumeLabel;
                places.Add(new($"{label} ({d.Name.TrimEnd('\\')})", d.RootDirectory.FullName, d.DriveType == DriveType.Removable ? "usb" : "drive"));
            }
            catch { /* drive vanished / not accessible */ }
        }
        return new Listing(null, null, T("Ten komputer"), places, [], [], 0, false);
    }

    /// <summary>Subfolders (with the number of photos/videos directly inside each) and the media files of one folder.</summary>
    public static Listing List(string path)
    {
        var di = new DirectoryInfo(path);
        if (!di.Exists) throw new DirectoryNotFoundException(path);

        var subdirs = di.EnumerateDirectories("*", Shallow)
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var dirs = new Dir[subdirs.Count];
        Parallel.For(0, subdirs.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var d = subdirs[i];
            int media = 0; bool more = false, sub = false;
            try
            {
                foreach (var f in Directory.EnumerateFiles(d.FullName, "*", Shallow))
                {
                    if (!Library.IsMedia(f)) continue;
                    if (++media >= DirCountCap) { more = true; break; }
                }
                sub = Directory.EnumerateDirectories(d.FullName, "*", Shallow).Any();
            }
            catch { /* access denied */ }
            dirs[i] = new Dir(d.Name, d.FullName, media, more, sub);
        });

        var files = new List<MediaFile>();
        int count = 0;
        foreach (var f in Directory.EnumerateFiles(di.FullName, "*", Shallow).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            if (!Library.IsMedia(f)) continue;
            count++;
            if (files.Count < PreviewFiles) files.Add(new(System.IO.Path.GetFileName(f), f, IsVideo(f)));
        }

        return new Listing(di.FullName, di.Parent?.FullName, di.Name, [], [.. dirs], files, count, count > files.Count, Albums.IsAlbum(di.FullName));
    }

    /// <summary>All photos/videos in a folder including subfolders (what adding it would bring in), capped by time.</summary>
    public static Count CountDeep(string path, CancellationToken ct, TimeSpan? budget = null)
    {
        var until = DateTime.UtcNow + (budget ?? TimeSpan.FromSeconds(4));
        int photos = 0, videos = 0, folders = 0;
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested || DateTime.UtcNow > until) return new Count(photos, videos, folders, true);
            var dir = stack.Pop();
            // same rules as the scanner: <root>\duplicates and album folders are skipped (a "duplicates" deeper down is the user's own)
            if (dir.Equals(Library.DupFolderFor(path), StringComparison.OrdinalIgnoreCase) || Albums.IsAlbum(dir)) continue;
            folders++;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", Shallow))
                {
                    var ext = System.IO.Path.GetExtension(f);
                    if (Library.ImageExtensions.Contains(ext)) photos++;
                    else if (Library.VideoExtensions.Contains(ext)) videos++;
                }
                foreach (var d in Directory.EnumerateDirectories(dir, "*", Shallow)) stack.Push(d);
            }
            catch { /* access denied */ }
        }
        return new Count(photos, videos, folders, false);
    }
}
