using System.Text;

namespace Fototeka;

/// <summary>
/// Sorts an existing flat backup folder (layout "Wszystko w jednym folderze") into &lt;dest&gt;\yyyy\yyyy-MM — the same
/// rule new backups use with the "month" layout. Thousands of files in one folder make Explorer and thumbnails slow.
///
/// Safety: files are only renamed (File.Move inside the same folder tree, the bytes are not rewritten); nothing is copied
/// over, overwritten or deleted. Only media files lying directly in the folder are touched (subfolders, hidden and system
/// files stay as they are). After every move the new file must exist with the old size and the old name must be free,
/// otherwise the whole run stops. Every move is written to a journal (old path TAB new path) before the next one starts,
/// so the result can always be checked or undone by hand.
/// </summary>
public static class Reorganize
{
    const int MaxFailuresInRow = 20;

    /// <summary>A move that did not end as expected: the run stops instead of going on.</summary>
    public sealed class StopException(string message) : IOException(message);

    /// <summary>Media files lying directly in <paramref name="dest"/> (what a run would sort).</summary>
    public static List<string> Candidates(string dest) =>
        new DirectoryInfo(dest)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
            .Where(f => Library.IsMedia(f.FullName))
            .Select(f => f.FullName)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Sorts the files. <paramref name="index"/> (backup index: device key → path relative to dest) is updated to the new
    /// places and saved with <paramref name="saveIndex"/> together with every batch passed to <paramref name="moved"/>.
    /// </summary>
    public static void Run(string dest, Dictionary<string, string> index, Action saveIndex,
        Action<IReadOnlyList<(string From, string To)>> moved, BackupProgress prog, string journalFile, CancellationToken ct)
    {
        dest = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(dest)) throw new IOException(T("Folder kopii {0} nie istnieje.", dest));
        if (Path.GetPathRoot(dest + Path.DirectorySeparatorChar)!.TrimEnd(Path.DirectorySeparatorChar).Equals(dest, StringComparison.OrdinalIgnoreCase))
            throw new IOException(T("Folder kopii to cały dysk — porządkowanie działa tylko na folderze kopii urządzenia."));

        prog.Phase = BackupPhase.Scan;
        var files = Candidates(dest);
        prog.Total = files.Count;
        prog.Phase = BackupPhase.Copy;
        if (files.Count == 0) { prog.Phase = BackupPhase.Done; return; }

        // backup index: relative path → device keys pointing at it
        var byRel = index.GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList(), StringComparer.OrdinalIgnoreCase);
        var batch = new List<(string From, string To)>();
        int failedInRow = 0;

        Directory.CreateDirectory(Path.GetDirectoryName(journalFile)!);
        using var journal = new StreamWriter(journalFile, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        journal.WriteLine($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} porządkowanie {dest}: {files.Count} plików (stara ścieżka TAB nowa ścieżka)");

        void Flush()
        {
            if (batch.Count == 0) return;
            saveIndex();
            var done = batch.ToList();
            batch.Clear();
            try { moved(done); } catch (Exception ex) { FileOps.Log($"porządkowanie: aktualizacja pamięci podręcznej: {ex}"); }
        }

        try
        {
            foreach (var src in files)
            {
                if (ct.IsCancellationRequested) { prog.Phase = BackupPhase.Cancelled; break; }
                prog.Current = Path.GetFileName(src);
                try
                {
                    var to = MoveOne(dest, src);
                    failedInRow = 0;
                    if (to == null) { prog.Skipped++; continue; }
                    journal.WriteLine($"{src}\t{to}");
                    var oldRel = Path.GetRelativePath(dest, src);
                    if (byRel.Remove(oldRel, out var keys))
                        foreach (var k in keys) index[k] = Path.GetRelativePath(dest, to);
                    batch.Add((src, to));
                    prog.Copied++;
                    prog.Bytes += new FileInfo(to).Length;
                    if (batch.Count >= 100) Flush();
                }
                catch (StopException) { throw; }
                catch (Exception ex)
                {
                    // the file stays where it was (File.Move either renames it or does nothing)
                    prog.Fail($"{Path.GetFileName(src)}: {ex.Message}");
                    if (++failedInRow >= MaxFailuresInRow)
                        throw new IOException(T("Przerwano po {0} błędach z rzędu. Ostatni: {1}", MaxFailuresInRow, ex.Message));
                }
                finally { prog.Done++; }
            }
        }
        finally
        {
            Flush();
            prog.Current = null;
            journal.WriteLine($"# koniec: przeniesiono {prog.Copied}, pominięto {prog.Skipped}, błędy {prog.Failed}");
        }
        if (prog.Phase != BackupPhase.Cancelled) prog.Phase = BackupPhase.Done;
    }

    /// <summary>Moves one file into its month folder. Returns the new path, or null when the file is gone meanwhile.</summary>
    internal static string? MoveOne(string dest, string src)
    {
        var fi = new FileInfo(src);
        if (!fi.Exists) return null;
        long size = fi.Length;
        var dir = Backup.MonthDir(dest, Backup.TakenDate(src) ?? fi.LastWriteTime);
        Directory.CreateDirectory(dir);
        // never onto an existing file: a different photo of the same name gets " (2)"
        var target = FileOps.UniqueName(Path.Combine(dir, fi.Name));
        File.Move(src, target, overwrite: false);

        var moved = new FileInfo(target);
        if (!moved.Exists || moved.Length != size)
            throw new StopException(moved.Exists ? T("Po przeniesieniu {0} plik {1} ma {2} B zamiast {3} B — porządkowanie zatrzymane, sprawdź ten plik.", src, target, moved.Length, size)
                : T("Po przeniesieniu {0} plik {1} nie istnieje — porządkowanie zatrzymane, sprawdź ten plik.", src, target));
        if (File.Exists(src))
            throw new StopException(T("Po przeniesieniu {0} → {1} stara nazwa nadal istnieje — porządkowanie zatrzymane, sprawdź oba pliki.", src, target));
        return target;
    }
}
