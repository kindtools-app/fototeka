using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Copying / moving a selection to another folder ("Kopiuj do…" / "Przenieś do…"), in the background with a progress
/// window and "Przerwij". Nothing is overwritten: a name already taken gets " (2)", " (3)"… A file that is already there
/// (the same name, also with such a number, and the same bytes) is not copied again. A move
/// within one drive is a rename. To another drive the file is copied (the bar moves inside a big video too, and
/// "Przerwij" stops inside it) and the original is deleted only once its copy is complete and compared with it.
/// </summary>
public static class Transfer
{
    /// <summary>Folder: the name of an album copied as a whole: its files go to a folder of that name inside Dest.</summary>
    public sealed record Request(List<int>? Ids, string? Dest, bool? Move, string? Folder);

    public sealed class Progress : JobProgress
    {
        public int Done, There;
        public bool Rescan;
        public string Gen = "";
        public readonly List<int> Removed = [];

        protected override void AddTo(Dictionary<string, object?> json)
        {
            List<int> removed;
            lock (Removed) removed = [.. Removed];
            json["done"] = Done;
            json["there"] = There;
            json["rescan"] = Rescan;
            json["removed"] = removed;
            json["gen"] = Gen;
        }
    }

    /// <summary>Copies / moves the photos into <paramref name="dest"/> (a full path); stops between files or inside a
    /// copy when <paramref name="ct"/> is cancelled. Afterwards the library follows: a rescan when the files landed in
    /// a library folder, else the moved ones are just dropped.</summary>
    internal static void Run(Library library, List<Photo> photos, string dest, bool move, Progress prog, CancellationToken ct)
    {
        var here = move ? null : new Copies(dest);
        foreach (var p in photos)
        {
            if (ct.IsCancellationRequested) { prog.Cancelled = true; break; }
            prog.Current = p.Name;
            try
            {
                if (string.Equals(Path.GetDirectoryName(p.Path), dest, StringComparison.OrdinalIgnoreCase))
                { prog.There++; continue; }
                if (here?.Has(p) == true) { prog.There++; continue; }
                var target = FileOps.UniqueName(Path.Combine(dest, p.Name));
                if (move && SameDrive(p.Path, dest)) File.Move(p.Path, target);
                else if (move) MoveAcross(p.Path, target, n => prog.CurrentBytes = n, ct);
                else FileOps.CopyComplete(p.Path, target, n => prog.CurrentBytes = n, ct);
                if (move)
                {
                    library.MovedFile(p.Path, target);
                    lock (prog.Removed) prog.Removed.Add(p.Id);
                }
                here?.Add(target);
                prog.Done++;
            }
            catch (OperationCanceledException) { prog.Cancelled = true; break; }
            catch (Exception ex) { prog.Fail(p.Name, ex.Message); }
            finally
            {
                prog.Bytes += p.M.Size; // dealt with (also when it failed): the bar reaches its end
                prog.CurrentBytes = 0;
                prog.Processed++;
            }
        }
        // files landing inside a scanned folder must show up there: rescan; otherwise just drop the moved ones
        prog.Rescan = prog.Done > 0 && library.IsInLibrary(dest);
        if (prog.Rescan) library.StartScan();
        else lock (prog.Removed) library.Remove(prog.Removed);
        prog.Gen = library.GenText;
    }

    /// <summary>A move to another drive: the original goes only when its copy is on the disk and the same byte for byte.
    /// A copy that differs, or one not compared to the end because of "Przerwij", is removed: the original is still there.</summary>
    /// <param name="copied">For tests: runs when the copy is made, before anything else.</param>
    internal static void MoveAcross(string source, string target, Action<long> progress, CancellationToken ct, Action? copied = null)
    {
        FileOps.CopyComplete(source, target, progress, ct);
        copied?.Invoke();
        bool same;
        try
        {
            FileOps.FlushToDisk(target);
            same = FileOps.SameContent(source, target, ct);
            if (same) FileOps.DeleteFile(source);
        }
        catch (OperationCanceledException) { DropCopy(target); throw; }
        // also when one of them can't be read any more: nobody knows which is the good one, so both stay
        catch (Exception ex) { throw new IOException(T("skopiowano, ale oryginału nie udało się usunąć: {0}", ex.Message), ex); }
        if (same) return;
        DropCopy(target);
        throw new IOException(T("kopia na drugim dysku różni się od oryginału — oryginał zostaje na swoim miejscu"));
    }

    static void DropCopy(string copy)
    {
        try { FileOps.DeleteFile(copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { FileOps.LogQuiet("usuwanie nieudanej kopii", ex); }
    }

    /// <summary>The folder for an album in the chosen one: its name, as Windows allows it for a folder. The same album
    /// copied there again goes to the same folder, also when that folder itself was chosen.</summary>
    internal static string AlbumFolder(string dest, string album)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string(album.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Trim('-', ' ').Length == 0) name = "Album";
        if (Reserved.IsMatch(name)) name = "_" + name;
        dest = Path.TrimEndingDirectorySeparator(dest);
        return Path.GetFileName(dest).Equals(name, StringComparison.OrdinalIgnoreCase) ? dest : Path.Combine(dest, name);
    }
    static readonly System.Text.RegularExpressions.Regex Reserved = // names of devices: no folder can have them
        new(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary><see cref="Run"/> for a copy into a folder that may not be there yet; nothing copied = no empty folder left.</summary>
    internal static void CopyInto(Library library, List<Photo> photos, string dest, Progress prog, CancellationToken ct)
    {
        var made = !Directory.Exists(dest);
        if (made) Directory.CreateDirectory(dest);
        try { Run(library, photos, dest, false, prog, ct); }
        finally
        {
            if (made && prog.Done == 0)
                try { Directory.Delete(dest); } // only an empty one
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { FileOps.LogQuiet("pusty folder albumu", ex); }
        }
    }

    /// <summary>The files of a folder by name, "name (2).jpg" together with "name.jpg": read once, not for every photo.</summary>
    sealed class Copies
    {
        readonly Dictionary<string, List<(string Path, long Size)>> _files = new(StringComparer.OrdinalIgnoreCase);

        public Copies(string dir)
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles()) Add(f);
        }
        public void Add(string file) => Add(new FileInfo(file));
        void Add(FileInfo f)
        {
            if (!_files.TryGetValue(Key(f.Name), out var list)) _files[Key(f.Name)] = list = [];
            list.Add((f.FullName, f.Length));
        }
        static string Key(string name) =>
            System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(name), @" \(\d+\)$", "") + Path.GetExtension(name);

        /// <summary>Is the photo there already, byte for byte? A file that can't be read is not a copy: the photo is copied beside it.</summary>
        public bool Has(Photo p)
        {
            if (!_files.TryGetValue(Key(p.Name), out var list)) return false;
            long size = new FileInfo(p.Path).Length;
            return list.Any(f => f.Size == size && Same(p.Path, f.Path));
        }
        static bool Same(string a, string b)
        {
            try { return FileOps.SameContent(a, b); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    static bool SameDrive(string file, string dir) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(file)), Path.GetPathRoot(dir), StringComparison.OrdinalIgnoreCase);

    public static void Map(IEndpointRouteBuilder app, Library library)
    {
        // Starts the job; the page follows it at /api/job/{id} (Jobs.cs) and can cancel it there.
        app.MapPost("/api/transfer", (Request req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Dest) || !Directory.Exists(req.Dest)) return Api.Error(T("Folder docelowy nie istnieje."));
            if (library.Scanning) return Api.Error(T("Poczekaj na koniec skanowania."), 409);
            // everything that could fail comes before the gate: an error after it would leave the gate closed for good
            var dest = Path.GetFullPath(req.Dest);
            var photos = Api.Items(library, req.Ids);
            var move = req.Move == true;
            var album = !move && !string.IsNullOrWhiteSpace(req.Folder);
            if (album) dest = AlbumFolder(dest, req.Folder!);
            var prog = new Progress { Total = photos.Count, TotalBytes = photos.Sum(p => p.M.Size) };
            var gate = FileJobs.TryEnter();
            if (gate == null) return Api.Error(FileJobs.BusyText, 409);
            // the gate is let go before the job counts as finished: the page may start the next operation at once
            var id = Jobs.Start(prog, "przenoszenie / kopiowanie zaznaczenia",
                ct => { if (album) CopyInto(library, photos, dest, prog, ct); else Run(library, photos, dest, move, prog, ct); }, done: gate.Dispose);
            return Results.Json(new { job = id, dest });
        });
    }
}
