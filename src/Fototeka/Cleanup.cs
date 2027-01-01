using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Deleting to the Recycle Bin and clearing duplicates. Thousands of files take minutes, so the page asks for a
/// background job ("job": true) with the progress window and "Przerwij" (Jobs.cs); without it the request itself waits
/// for the end. What is done is noted at once, not at the end (the list, and ♥ / "Inne" / albums that go on for the copy
/// that stays): stopping, or closing the program in the middle, loses nothing.
/// </summary>
public static class Cleanup
{
    public sealed record TrashRequest(List<int>? Ids, bool? Job);
    public sealed record DupRequest(List<int>? Ids, string? Action, string? Mode, bool? Job, string? Keep = null);

    public sealed class Progress : JobProgress
    {
        /// <summary>The copies are being checked; nothing is deleted yet. Processed counts the checked ones then.</summary>
        public volatile bool Checking;
        public volatile bool Rescan;
        public string? Undo;
        public string Gen = "";
        public List<string> Folders = [];
        public object Marked = Array.Empty<object>();
        public readonly List<int> Removed = [];

        protected override void AddTo(Dictionary<string, object?> json)
        {
            List<int> removed;
            lock (Removed) removed = [.. Removed];
            json["currentBytes"] = null; // the bar goes by files: a big one is deleted as fast as a small one
            json["checking"] = Checking;
            json["done"] = removed.Count;
            json["removed"] = Finished ? removed : [];
            json["rescan"] = Rescan;
            json["folders"] = Folders;
            json["undo"] = Undo;
            json["marked"] = Marked;
            json["gen"] = Gen;
        }
    }

    /// <summary>A part of the files is gone: out of the list, so it is right also when the work stops here.</summary>
    static void Gone(Library library, Progress prog, List<int> ids)
    {
        if (ids.Count == 0) return;
        library.Remove(ids);
        lock (prog.Removed) prog.Removed.AddRange(ids);
    }

    /// <summary>
    /// Recycle Bin; what is really gone leaves the library. A file that was not where the library had it (moved or
    /// deleted outside, or sorted into rok\miesiąc meanwhile) is not counted as deleted: it is reported, and
    /// <see cref="Progress.Rescan"/> asks for a rescan.
    /// </summary>
    /// <param name="gone">a photo that is in the Recycle Bin now, still in the library</param>
    internal static void Trash(Library library, List<Photo> items, Progress prog, CancellationToken ct, Action<Photo>? gone = null)
    {
        var there = new Dictionary<string, Photo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in items)
            if (File.Exists(p.Path)) there[p.Path] = p;
            else
            {
                prog.Rescan = true;
                prog.Fail(p.Name, T("pliku nie ma już w tym miejscu — lista zostanie odświeżona"));
                prog.Processed++;
                prog.Bytes += p.M.Size;
            }
        int before = prog.Processed;
        FileOps.RecycleInParts([.. there.Keys], n => prog.Processed = before + n, (part, why) =>
        {
            var ids = new List<int>();
            foreach (var path in part)
            {
                var p = there[path];
                if (File.Exists(path)) prog.Fail(p.Name, why.GetValueOrDefault(path) ?? T("nie został usunięty"));
                else { gone?.Invoke(p); ids.Add(p.Id); }
                prog.Bytes += p.M.Size;
            }
            Gone(library, prog, ids);
            before += part.Count;
            prog.Processed = before;
        }, ct);
        if (ct.IsCancellationRequested && prog.Processed < prog.Total) prog.Cancelled = true;
    }

    /// <summary>
    /// Moves the selected duplicates to &lt;root&gt;\duplicates or sends them to the Recycle Bin.
    /// Safety: refuses any file whose group keeps no other copy: not selected and still on disk unchanged
    /// (a copy deleted outside the app since the scan does not count).
    /// keep = the main folder the user chose: of several copies that stay, the one in it takes over ♥ and albums.
    /// </summary>
    internal static void Dups(Library library, List<Photo> items, bool move, string? mode, Progress prog, CancellationToken ct, string? keep = null)
    {
        prog.Checking = true;
        var selected = items.Select(p => p.Id).ToHashSet();
        var ok = new List<Photo>();
        var groupOf = library.GroupLookup(mode); // once per request: fast on large libraries
        var there = new Dictionary<int, bool>();     // each kept copy is checked on disk only once
        bool KeptCopy(Photo o) => there.TryGetValue(o.Id, out var b) ? b : there[o.Id] = Api.StillThere(o);
        // One file seen under two paths (a junction, a "subst" drive, a mapped share of this computer) is no copy: it
        // goes together with the selected one. So a kept copy may not be the same file as any selected item.
        var identity = new Dictionary<int, FileIdentity.Info?>();
        FileIdentity.Info? Identity(Photo o) => identity.TryGetValue(o.Id, out var i) ? i : identity[o.Id] = FileIdentity.Of(o.Path);
        bool SelectedToo(Photo kept, IEnumerable<Photo> group) => Identity(kept) is { } k &&
            group.Any(o => selected.Contains(o.Id) && Identity(o) is { } s && FileIdentity.Same(k, s));
        var stays = new Dictionary<int, Photo>();    // copy → the same picture that is left

        // null = it may go, else why not
        string? Refuse(Photo p)
        {
            var group = groupOf(p);
            var others = group.Where(o => o.Id != p.Id && !selected.Contains(o.Id) && KeptCopy(o)).ToList();
            if (others.Count == 0) return T("zaznaczono wszystkie kopie — jedna musi zostać");
            if (keep != null) others = [.. others.OrderBy(o => o.Path.StartsWith(keep.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase) ? 0 : 1)];
            // not only "all of them": beside such a path there may be another photo of the same name and size, and the path
            // would then be taken for the copy that stays
            others.RemoveAll(o => SelectedToo(o, group));
            if (others.Count == 0) return T("to ten sam plik widoczny w dwóch folderach, a nie kopia — nie ma drugiego egzemplarza");
            if (!Api.StillThere(p)) return T("plik zmienił się lub zniknął od skanowania");
            // the same name and size are not yet the same picture (cameras count from IMG_0001 again): the bytes decide.
            // Series ("similar") are different shots by nature and the user picks them by eye.
            if (mode == "similar") return null;
            try
            {
                if (others.FirstOrDefault(o => library.SamePicture(p, o)) is not { } same)
                    return T("to inne zdjęcie o takiej samej nazwie i rozmiarze, a nie kopia");
                stays[p.Id] = same;
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        foreach (var p in items)
        {
            if (ct.IsCancellationRequested) { prog.Checking = false; prog.Processed = 0; prog.Cancelled = true; return; }
            if (Refuse(p) is { } why) prog.Fail(p.Name, why); else ok.Add(p);
            prog.Processed++;
        }
        prog.Processed = 0;
        prog.Total = ok.Count;
        prog.TotalBytes = ok.Sum(p => p.M.Size);
        prog.Checking = false;

        var marked = new List<Photo>(); // kept photos that took over a mark of their copy
        void Carry(Photo p) { if (stays.TryGetValue(p.Id, out var kept) && library.CarryMarks(p, kept)) marked.Add(kept); }
        if (move) Move(library, ok, prog, Carry, ct);
        else
        {
            Trash(library, ok, prog, ct, Carry);
            prog.Rescan = false; // StillThere above: all of them were there
        }
        prog.Marked = marked.DistinctBy(p => p.Id).Select(library.ClientItem).ToList();
    }

    static void Move(Library library, List<Photo> photos, Progress prog, Action<Photo> carry, CancellationToken ct)
    {
        const int NoteEvery = 50; // the list of photos is told in parts, not after every file
        var moves = new List<(string From, string To)>();
        var ids = new List<int>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in photos)
        {
            if (ct.IsCancellationRequested) { prog.Cancelled = true; break; }
            prog.Current = p.Name;
            try
            {
                var root = library.RootOf(p.Path) ?? Path.GetDirectoryName(p.Path)!;
                var to = FileOps.MoveToDuplicates(p.Path, root);
                moves.Add((p.Path, to));
                ids.Add(p.Id);
                folders.Add(Library.DupFolderFor(root));
                carry(p);
                library.MovedFile(p.Path, to);
                library.PhotoAlbums.Gone([to]); // set aside by the user (a shot of a series): not missing from its album
            }
            catch (Exception ex) { prog.Fail(p.Name, ex.Message); }
            prog.Bytes += p.M.Size;
            prog.Processed++;
            if (ids.Count >= NoteEvery) { Gone(library, prog, ids); ids = []; }
        }
        Gone(library, prog, ids);
        prog.Folders = [.. folders];
        prog.Undo = Api.DupUndo.Remember(moves);
    }

    /// <summary>Runs the work in the background, or here and now. The gate is let go before a job counts as finished: the
    /// page may start the next operation at once.</summary>
    static IResult Run(Library library, List<Photo> items, bool? job, string what, Action<Progress, CancellationToken> work)
    {
        var prog = new Progress { Total = items.Count, TotalBytes = items.Sum(p => p.M.Size) };
        var gate = FileJobs.TryEnter();
        if (gate == null) return Api.Error(FileJobs.BusyText, 409);
        void Work(CancellationToken ct)
        {
            try { work(prog, ct); }
            finally
            {
                if (prog.Rescan) library.StartScan();
                prog.Gen = library.GenText;
            }
        }
        if (job == true) return Results.Json(new { job = Jobs.Start(prog, what, Work, done: gate.Dispose) });
        using (gate) Work(CancellationToken.None);
        prog.Finished = true;
        return Results.Json(prog.Snapshot());
    }

    public static void Map(IEndpointRouteBuilder app, Library library)
    {
        app.MapPost("/api/trash", (TrashRequest req) =>
        {
            var items = Api.Items(library, req.Ids);
            return Run(library, items, req.Job, "usuwanie do Kosza", (prog, ct) => Trash(library, items, prog, ct));
        });

        app.MapPost("/api/dups/apply", (DupRequest req) =>
        {
            if (library.Scanning) return Api.Error(T("Poczekaj na koniec skanowania."), 409);
            if (req.Action is not ("move" or "trash")) return Api.Error(T("Nieznana operacja."));
            var items = Api.Items(library, req.Ids);
            return Run(library, items, req.Job, "porządkowanie duplikatów", (prog, ct) => Dups(library, items, req.Action == "move", req.Mode, prog, ct, req.Keep));
        });
    }
}
