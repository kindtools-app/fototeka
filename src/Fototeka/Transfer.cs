using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Copying / moving a selection to another folder ("Kopiuj do…" / "Przenieś do…"), in the background with a progress
/// window and "Przerwij", like an album copy. Nothing is overwritten: a name already taken gets " (2)", " (3)"… A move
/// within one drive is a rename. To another drive the file is copied (the bar moves inside a big video too, and
/// "Przerwij" stops inside it) and the original is deleted only once its copy is complete.
/// </summary>
public static class Transfer
{
    public sealed record Request(List<int>? Ids, string? Dest, bool? Move);

    public sealed class Progress : JobProgress
    {
        public int Done;
        public bool Rescan;
        public string Gen = "";
        public readonly List<int> Removed = [];

        protected override void AddTo(Dictionary<string, object?> json)
        {
            List<int> removed;
            lock (Removed) removed = [.. Removed];
            json["done"] = Done;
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
        foreach (var p in photos)
        {
            if (ct.IsCancellationRequested) { prog.Cancelled = true; break; }
            prog.Current = p.Name;
            try
            {
                if (string.Equals(Path.GetDirectoryName(p.Path), dest, StringComparison.OrdinalIgnoreCase))
                { prog.Fail(p.Name, T("plik już jest w tym folderze")); continue; }
                var target = FileOps.UniqueName(Path.Combine(dest, p.Name));
                if (move && SameDrive(p.Path, dest)) File.Move(p.Path, target);
                else
                {
                    FileOps.CopyComplete(p.Path, target, n => prog.CurrentBytes = n, ct);
                    if (move)
                    {
                        // the copy is complete and on the disk: only now the original goes
                        try { FileOps.FlushToDisk(target); File.Delete(p.Path); }
                        catch (Exception ex)
                        {
                            prog.Fail(p.Name, T("skopiowano, ale oryginału nie udało się usunąć: {0}", ex.Message));
                            continue;
                        }
                    }
                }
                if (move)
                {
                    library.MovedFile(p.Path, target);
                    lock (prog.Removed) prog.Removed.Add(p.Id);
                }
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
            var prog = new Progress { Total = photos.Count, TotalBytes = photos.Sum(p => p.M.Size) };
            var gate = FileJobs.TryEnter();
            if (gate == null) return Api.Error(FileJobs.BusyText, 409);
            // the gate is let go before the job counts as finished: the page may start the next operation at once
            var id = Jobs.Start(prog, "przenoszenie / kopiowanie zaznaczenia",
                ct => Run(library, photos, dest, move, prog, ct), done: gate.Dispose);
            return Results.Json(new { job = id });
        });
    }
}
