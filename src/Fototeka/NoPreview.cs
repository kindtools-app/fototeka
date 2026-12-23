using System.Collections.Concurrent;

namespace Fototeka;

/// <summary>
/// Files of the library that can't be shown: empty ones (0 bytes) and pictures that neither Fototeka nor Windows can
/// open (damaged, or an unknown format). Looked for in the background after each load, among the pictures whose size
/// in pixels could not be read. Videos only when empty: one without a thumbnail may still play.
/// </summary>
public sealed class NoPreview
{
    readonly Library _library;
    readonly Func<Photo, Task<string?>> _thumb;
    readonly LibraryJob _job;
    // path → the file as it was when it could not be opened: not tried again until it changes
    readonly ConcurrentDictionary<string, (long Size, long MTime)> _failed = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="thumb">the thumbnail file, made if needed; null when it can't be made</param>
    public NoPreview(Library library, Func<Photo, Task<string?>> thumb)
    {
        _library = library;
        _thumb = thumb;
        _job = new LibraryJob(library, "pliki bez podglądu", Look);
    }

    public void Start() => _job.Start();

    public object State()
    {
        _job.Resume(); // a scan finished since it was asked for
        bool ready = _job.Ready;
        return new { ready, ids = ready ? _library.All.Where(Is).Select(p => p.Id).ToList() : null };
    }

    public bool Is(Photo p) => p.M.Size == 0 || _failed.TryGetValue(p.Path, out var f) && f == (p.M.Size, p.M.MTime);

    async Task<bool> Look(long gen)
    {
        foreach (var p in _library.All.Where(p => !p.Video && p.M.W == 0 && !Is(p)).ToList())
            if (await _thumb(p) == null && Readable(p)) _failed[p.Path] = (p.M.Size, p.M.MTime);
        return true;
    }

    /// <summary>A file held by another program, or on a disk just unplugged, is not a damaged one.</summary>
    static bool Readable(Photo p)
    {
        try
        {
            using var s = new FileStream(p.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return s.ReadByte() >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
