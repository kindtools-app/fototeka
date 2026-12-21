using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// Albums: a folder (by default in "Albumy" on the exe's drive) with copies of chosen photos, e.g. all favourites, "Ulubione 2026-11-13".
/// The originals stay where they are. An album folder holds a hidden marker file, so the library scan skips it
/// (the copies would otherwise show up twice and as duplicates when the album lies inside a library folder).
/// </summary>
public static class Albums
{
    public const string Marker = ".fototeka-album";

    public sealed record AlbumRequest(List<int>? Ids, string? Name, string? Parent);
    public sealed record OpenRequest(string? Path);

    /// <summary>"Albumy" on the exe's drive (e.g. D:\Albumy), so copies don't fill C:; the Desktop for an exe on C:.</summary>
    public static string DefaultParent => DataLocation.ExeDriveRoot() is { } root
        ? Path.Combine(root, "Albumy")
        : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static bool IsAlbum(string dir) => File.Exists(Path.Combine(dir, Marker));

    /// <summary>Folder name typed by the user → safe single folder name, or null.</summary>
    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Trim().Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (s.Length == 0 || s.Trim('.', '_').Length == 0) return null;
        if (s.Length > 100) s = s[..100].TrimEnd('.', ' ');
        var stem = s.Split('.')[0].ToUpperInvariant();
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                             "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        return reserved.Contains(stem) ? null : s;
    }

    public sealed record Result(int Done, int Skipped, List<FileOps.Failure> Failed, string Path, bool Existed);

    /// <summary>Live state of a running album copy (read by the page every few hundred ms).</summary>
    public sealed class Progress : JobProgress
    {
        public int Copied, Skipped;
        public string? Path;
        public bool Existed;

        protected override void AddTo(Dictionary<string, object?> json)
        {
            json["copied"] = Copied;
            json["skipped"] = Skipped;
            json["path"] = Path;
            json["existed"] = Existed;
        }
    }

    /// <summary>Throws when the folder exists and is not an album (checked before a copy job starts, too).</summary>
    public static void CheckTarget(string parent, string name)
    {
        var dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(parent, name));
        if (Directory.Exists(dir) && !IsAlbum(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException(T("Folder „{0}” już istnieje i nie jest albumem Fototeki — wybierz inną nazwę.", name));
    }

    /// <summary>
    /// Copies the photos into parent\name. An existing album gets the new photos added: identical files are
    /// skipped, a different file with the same name gets a (2), (3)… suffix. Nothing is overwritten or moved.
    /// Cancelling stops between files or inside a big one (its half copy is removed); the photos copied so far stay.
    /// </summary>
    public static Result Create(IEnumerable<Photo> photos, string parent, string name, CancellationToken ct = default, Progress? prog = null)
    {
        var dir = Path.GetFullPath(Path.Combine(parent, name));
        bool existed = Directory.Exists(dir);
        CheckTarget(parent, name);
        Directory.CreateDirectory(dir);
        WriteMarker(dir);
        if (prog != null) { prog.Path = dir; prog.Existed = existed; }

        int done = 0, skipped = 0;
        var failed = new List<FileOps.Failure>();
        foreach (var p in photos)
        {
            ct.ThrowIfCancellationRequested();
            if (prog != null) prog.Current = p.Name;
            try
            {
                var target = Path.Combine(dir, p.Name);
                // already in the album, also as "name (2).jpg" from an earlier add: identical copies are not made again
                if (CopyInAlbum(dir, p) != null) { skipped++; continue; }
                target = FileOps.UniqueName(target);
                // never a half-written file (disk full); the bar moves inside a big video too
                FileOps.CopyComplete(p.Path, target, n => { if (prog != null) prog.CurrentBytes = n; }, ct);
                done++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed.Add(new(p.Name, ex.Message));
                prog?.Fail(p.Name, ex.Message);
            }
            finally
            {
                if (prog != null)
                {
                    prog.Bytes += p.M.Size; // dealt with (also skipped or failed): the bar reaches its end
                    prog.CurrentBytes = 0;
                    prog.Copied = done; prog.Skipped = skipped; prog.Processed++;
                }
            }
        }
        return new Result(done, skipped, failed, dir, existed);
    }

    /// <summary>A file in the album with the photo's name, or its "name (N).ext" variant, and the same bytes; else null.</summary>
    static string? CopyInAlbum(string dir, Photo p)
    {
        var stem = Path.GetFileNameWithoutExtension(p.Name);
        var ext = Path.GetExtension(p.Name);
        var pattern = new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(stem) + @"( \(\d+\))?" + System.Text.RegularExpressions.Regex.Escape(ext) + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        long size = new FileInfo(p.Path).Length;
        foreach (var f in Directory.EnumerateFiles(dir, stem + "*" + ext))
        {
            if (!pattern.IsMatch(Path.GetFileName(f))) continue;
            if (new FileInfo(f).Length == size && FileOps.SameContent(p.Path, f)) return f;
        }
        return null;
    }

    static void WriteMarker(string dir)
    {
        var m = Path.Combine(dir, Marker);
        if (File.Exists(m)) return;
        File.WriteAllText(m, T("Album Fototeki: kopie zdjęć. Ten folder nie jest skanowany do biblioteki.") + "\r\n");
        File.SetAttributes(m, FileAttributes.Hidden);
    }

    /// <summary>Album folders directly in <paramref name="parent"/> (newest first).</summary>
    public static List<string> List(string parent)
    {
        try
        {
            return new DirectoryInfo(parent).EnumerateDirectories()
                .Where(d => IsAlbum(d.FullName))
                .OrderByDescending(d => d.CreationTimeUtc)
                .Select(d => d.Name).ToList();
        }
        catch { return []; }
    }

    public static void Map(IEndpointRouteBuilder app, Library library)
    {
        app.MapGet("/api/album/info", (string? parent) =>
        {
            var p = string.IsNullOrWhiteSpace(parent) ? DefaultParent : parent;
            long? free = null;
            try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(p))!).AvailableFreeSpace; } catch (Exception logEx) { FileOps.LogQuiet("wolne miejsce na dysku", logEx); }
            return Results.Json(new { parent = p, desktop = DefaultParent, albums = List(p), free });
        });

        // Starts the copy in the background; the page follows it at /api/job/{id} (Jobs.cs) and can cancel it there.
        app.MapPost("/api/album", (AlbumRequest req) =>
        {
            var name = CleanName(req.Name);
            if (name == null) return Api.Error(T("Podaj poprawną nazwę albumu."));
            var parent = string.IsNullOrWhiteSpace(req.Parent) ? DefaultParent : req.Parent!;
            if (!Directory.Exists(parent)) return Api.Error(T("Folder docelowy nie istnieje: {0}", parent));
            var photos = Api.Items(library, req.Ids);
            if (photos.Count == 0) return Api.Error(T("Nie wybrano żadnych zdjęć."));
            try { CheckTarget(parent, name); }
            catch (Exception ex) { return Api.Error(ex.Message); }

            var prog = new Progress { Total = photos.Count, TotalBytes = photos.Sum(p => p.M.Size) };
            var id = Jobs.Start(prog, "kopiowanie do albumu", ct => Create(photos, parent, name, ct, prog));
            return Results.Json(new { job = id });
        });

        // only album folders can be opened this way
        app.MapPost("/api/album/open", (OpenRequest req) =>
        {
            if (req.Path == null || !Directory.Exists(req.Path) || !IsAlbum(req.Path)) return Results.NotFound();
            Shell.OpenFolder(req.Path);
            return Results.Json(new { ok = true });
        });
    }
}
