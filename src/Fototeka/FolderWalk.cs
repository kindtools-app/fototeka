using System.IO.Enumeration;

namespace Fototeka;

/// <summary>
/// Walks a folder with everything below it, hidden and system items left out. Windows' own recursive listing also goes
/// into folder links (junctions, symbolic links) and never notices that one leads back to a folder it is already in:
/// the same photos then come up again and again until the path is too long. Here such a link is left out; links to other
/// places are followed as before, and so are the folders of OneDrive (they only look like links). fototeka#85.
/// </summary>
public static class FolderWalk
{
    static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    const int MaxLinks = 32; // links inside links whose targets can't be read

    /// <summary>A folder on the way down with its real place; <see cref="Links"/>: how many links led here.</summary>
    sealed record Step(string Real, Step? Up, int Links);

    public sealed record Folder(string Path, List<string> Files);

    /// <summary>All files below <paramref name="root"/>, folder by folder.</summary>
    public static IEnumerable<string> Files(string root) => Folders(root).SelectMany(f => f.Files);

    /// <summary>
    /// <paramref name="root"/> and the folders below it, each with the files directly inside (full paths).
    /// </summary>
    /// <param name="skip">folders to leave out with everything below them (the root is never asked about)</param>
    /// <param name="skipErrors">a folder that can't be listed counts as empty; otherwise the error (a disk that went
    /// away) ends the walk, so that an incomplete list is never taken for a complete one</param>
    public static IEnumerable<Folder> Folders(string root, Func<string, bool>? skip = null, bool skipErrors = false)
    {
        var queue = new Queue<(string Path, Step Step)>();
        queue.Enqueue((root, new Step(LinkTarget(root) ?? Path.GetFullPath(root), null, 0)));
        while (queue.Count > 0)
        {
            var (dir, step) = queue.Dequeue();
            var files = new List<string>();
            var links = new List<(string Path, bool Link)>();
            try
            {
                foreach (var (path, isDir, link) in new FileSystemEnumerable<(string, bool, bool)>(dir,
                    (ref FileSystemEntry e) => (e.ToSpecifiedFullPath(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0), Shallow))
                {
                    if (isDir) links.Add((path, link)); else files.Add(path);
                }
            }
            catch (DirectoryNotFoundException) when (step.Up != null) { } // removed meanwhile, or a link to a missing place
            catch (Exception ex) when (skipErrors && ex is IOException or UnauthorizedAccessException) { }
            yield return new Folder(dir, files);
            foreach (var (path, link) in links)
            {
                if (skip != null && skip(path)) continue;
                var target = link ? LinkTarget(path) : null;
                if (target != null && LeadsBack(target, step)) { FileOps.Log("skanowanie: pominięty skrót folderu, który prowadzi do folderu nad nim"); continue; }
                int n = step.Links + (link ? 1 : 0);
                if (n > MaxLinks) continue;
                queue.Enqueue((path, new Step(target ?? Path.Combine(step.Real, Path.GetFileName(path)), step, n)));
            }
        }
    }

    /// <summary>The target is one of the folders the walk came through, or holds one of them.</summary>
    static bool LeadsBack(string target, Step step)
    {
        for (Step? s = step; s != null; s = s.Up)
            if (s.Real.Equals(target, StringComparison.OrdinalIgnoreCase) || Holds(target, s.Real)) return true;
        return false;
    }

    static bool Holds(string folder, string path)
    {
        var f = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where a junction or a symbolic link leads in the end; null for a real folder (also OneDrive's) or when it can't be read.</summary>
    static string? LinkTarget(string path)
    {
        try
        {
            return Directory.ResolveLinkTarget(path, returnFinalTarget: true) is { } t
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(t.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
