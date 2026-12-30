using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Fototeka;

/// <summary>
/// The albums. An album only remembers which files belong to it (photo-albums.json); nothing is copied, moved or changed on
/// the disk, and one photo can be in many albums. Not to be confused with <see cref="Albums"/> (folders with copies).
///
/// An album ✦ grows by itself: it is a saved view (<see cref="SmartAlbums"/>, smart-albums.json) that the page fills with
/// the photos matching it now. What the user changed in it by hand is kept here, under the id of the view: the photos
/// added (<see cref="Album.Items"/>) and those taken out (<see cref="Album.Out"/>), which do not come back by themselves.
///
/// The files are kept by path, not by id (ids do not survive a restart), with their size and date:
/// - what Fototeka itself does to a file is followed at once: moved, renamed, turned, cleaned up as a copy;
/// - what happened outside is looked for after a scan: exactly one other file with the same size and date takes the place;
/// - a file that is not found stays on the list and is reported as missing, never dropped in silence;
/// - a file deleted in Fototeka is not "missing" (the user did it), but comes back by itself when it is restored.
/// </summary>
public sealed class PhotoAlbums
{
    public const int MaxAlbums = 200, MaxName = 80;

    /// <param name="Size">Size and date (UTC ticks) of the file when last seen: how a file moved outside is found again.</param>
    /// <param name="Gone">Deleted or set aside in Fototeka: not shown and not reported as missing.</param>
    internal sealed record Entry(
        [property: JsonPropertyName("s")] long Size,
        [property: JsonPropertyName("m")] long MTime,
        [property: JsonPropertyName("g"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Gone = false);

    internal sealed class Album
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        public Dictionary<string, Entry> Items { get; init; } = Paths();
        /// <summary>Only for an album ✦ (which has no name here): photos that match its view, but were taken out.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, Entry>? Out { get; init; }
    }

    // Windows paths do not tell letter case apart
    static Dictionary<string, Entry> Paths(Dictionary<string, Entry>? from = null)
    {
        var d = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (p, e) in from ?? []) d[p] = e;
        return d;
    }

    /// <summary>Every list of files, whichever album it belongs to: all of them follow the files.</summary>
    static IEnumerable<Dictionary<string, Entry>> Lists(List<Album> albums) => albums.SelectMany(a => a.Out == null ? [a.Items] : new[] { a.Items, a.Out });

    public sealed record Shown(string Id, string Name, int[] Ids, int Missing);
    /// <param name="Ids">Added by hand.</param>
    /// <param name="Out">Taken out by hand.</param>
    public sealed record ShownView(string Id, string Name, JsonElement View, int[] Ids, int[] Out, int Missing);
    public sealed record Request(string? Id, string? Name, List<int>? Ids, string? Token, JsonElement? View);

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly Library _library;
    readonly JsonStore<List<Album>> _store;
    readonly JsonStore<List<SmartAlbums.Album>> _views;
    readonly Timer _saver;
    int _unsaved; // 1 = paths changed in memory, the timer writes them

    public PhotoAlbums(Library library, string dataDir)
    {
        _library = library;
        _store = new(Path.Combine(dataDir, "photo-albums.json"), () => [],
            json => JsonSerializer.Deserialize<List<Album>>(json, Json)?
                .Select(a => new Album { Id = a.Id, Name = a.Name, Items = Paths(a.Items), Out = a.Out == null ? null : Paths(a.Out) }).ToList(),
            list => JsonSerializer.SerializeToUtf8Bytes(list, Json));
        _views = SmartAlbums.Open(dataDir);
        _saver = new Timer(_ => Flush());
    }

    internal JsonStore<List<Album>> Store => _store;
    internal JsonStore<List<SmartAlbums.Album>> Views => _views;

    // ---------------------------------------------------------------- what the page shows

    /// <summary>Every album with the ids of its photos that are in the library now, and how many are not.</summary>
    public List<Shown> List() => Both().Albums;

    /// <summary>The albums picked by hand and the albums ✦ (their views, and what was changed in them by hand).</summary>
    public (List<Shown> Albums, List<ShownView> Views) Both()
    {
        var albums = _store.Read(l => l.Select(a => (a.Id, a.Name, Auto: a.Out != null,
            Items: a.Items.Select(i => (Path: i.Key, i.Value.Gone)).ToList(), Out: a.Out?.Keys.ToList() ?? [])).ToList());
        var here = InLibrary(albums.SelectMany(a => a.Items.Select(i => i.Path).Concat(a.Out)));
        int[] Ids(IEnumerable<string> paths) => paths.Where(here.ContainsKey).Select(p => here[p].Id).ToArray();
        var shown = albums.Select(a => (a.Auto, Out: Ids(a.Out), Album: new Shown(a.Id, a.Name, Ids(a.Items.Select(i => i.Path)),
            a.Items.Count(i => !i.Gone && !here.ContainsKey(i.Path))))).ToList();
        var byHand = shown.Where(s => s.Auto).ToDictionary(s => s.Album.Id);
        return (shown.Where(s => !s.Auto).Select(s => s.Album).ToList(),
            _views.Read(l => l.ToList()).Select(v => byHand.TryGetValue(v.Id, out var h)
                ? new ShownView(v.Id, v.Name, v.View, h.Album.Ids, h.Out, h.Album.Missing)
                : new ShownView(v.Id, v.Name, v.View, [], [], 0)).ToList());
    }

    /// <summary>The files of an album that are not in the library now.</summary>
    public List<string> Missing(string? id)
    {
        var paths = _store.Read(l => l.Find(a => a.Id == id)?.Items.Where(i => !i.Value.Gone).Select(i => i.Key).ToList()) ?? [];
        var here = InLibrary(paths);
        return paths.Where(p => !here.ContainsKey(p)).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // one pass over the library, asking only about the paths that matter
    Dictionary<string, Photo> InLibrary(IEnumerable<string> paths)
    {
        var want = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var here = new Dictionary<string, Photo>(StringComparer.OrdinalIgnoreCase);
        if (want.Count > 0) foreach (var p in _library.All) if (want.Contains(p.Path)) here[p.Path] = p;
        return here;
    }

    // ---------------------------------------------------------------- what the user does

    static Entry Of(Photo p) => new(p.M.Size, p.M.MTime);

    static string NewId() => Guid.NewGuid().ToString("N")[..10];

    static bool SameName(string a, string b) => a.Equals(b, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>The album of this name (any letter case) of either kind; null when the name is free.</summary>
    string? Named(string name, string? except = null) =>
        _store.Read(l => l.Find(a => a.Out == null && a.Id != except && SameName(a.Name, name))?.Name)
        ?? _views.Read(l => l.Find(v => v.Id != except && SameName(v.Name, name))?.Name);

    /// <summary>A new album; null when one of this name exists (any letter case) or there are too many.</summary>
    public string? Create(string name, IReadOnlyList<Photo> photos)
    {
        if (Named(name) != null) return null;
        string? id = null;
        _store.Update(list =>
        {
            if (list.Count(a => a.Out == null) >= MaxAlbums) return false;
            var album = new Album { Id = id ??= NewId(), Name = name };
            foreach (var p in photos) album.Items[p.Path] = Of(p);
            list.Add(album);
            return true;
        });
        return id;
    }

    /// <summary>A new album ✦; null as in <see cref="Create"/>.</summary>
    public string? CreateView(string name, JsonElement view)
    {
        if (Named(name) != null) return null;
        string? id = null;
        view = view.Clone(); // the request's own document is gone after the answer
        _views.Update(list =>
        {
            if (list.Count >= MaxAlbums) return false;
            list.Add(new SmartAlbums.Album(id ??= NewId(), name, view));
            return true;
        });
        return id;
    }

    bool IsView(string? id) => _views.Read(l => l.Exists(v => v.Id == id));

    /// <summary>The album to change; an album ✦ gets its lists here with the first change made by hand. null = no such album.</summary>
    static Album? ToChange(List<Album> list, string? id, bool view)
    {
        var album = list.Find(a => a.Id == id);
        if (album == null && view) list.Add(album = new Album { Id = id!, Name = "", Out = Paths() });
        return album;
    }

    /// <summary>How many of the photos were not in the album yet; -1 when there is no such album.</summary>
    public int Add(string? id, IReadOnlyList<Photo> photos)
    {
        int added = -1;
        bool view = IsView(id);
        _store.Update(list =>
        {
            if (ToChange(list, id, view) is not { } album) return false;
            added = 0;
            foreach (var p in photos)
            {
                album.Out?.Remove(p.Path);
                if (album.Items.TryGetValue(p.Path, out var old) && !old.Gone) continue;
                album.Items[p.Path] = Of(p);
                added++;
            }
            return added > 0;
        });
        return added;
    }

    /// <summary>Takes files out of an album (the files stay on the disk). The token brings them back (<see cref="Undo"/>).</summary>
    public (int Done, string? Token) TakeOut(string? id, IEnumerable<string> paths)
    {
        var all = InLibraryOrNot(paths);
        Album? kept = null;
        int done = 0;
        bool view = IsView(id);
        _store.Update(list =>
        {
            if (ToChange(list, id, view) is not { } album) return false;
            kept = new Album { Id = album.Id, Name = album.Name, Out = album.Out == null ? null : Paths() };
            done = 0;
            foreach (var (path, photo) in all)
            {
                bool mine = album.Items.Remove(path, out var e);
                if (mine) kept.Items[path] = e!;
                // it may match the view: remembered as taken out (a missing one can only be one added by hand)
                bool left = photo != null && album.Out != null && album.Out.TryAdd(path, Of(photo));
                if (left) kept.Out![path] = Of(photo!);
                if (mine || left) done++;
            }
            return done > 0;
        });
        return done > 0 ? (done, Remember(new(kept, null))) : (0, null);
    }

    List<(string Path, Photo? Photo)> InLibraryOrNot(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        var here = InLibrary(all);
        return all.Select(p => (p, here.GetValueOrDefault(p))).ToList();
    }

    /// <summary>false: another album has this name; null: there is no such album.</summary>
    public bool? Rename(string? id, string name)
    {
        bool view = IsView(id);
        if (!view && !_store.Read(l => l.Exists(a => a.Id == id && a.Out == null))) return null;
        if (Named(name, except: id) != null) return false;
        if (view)
            _views.Update(list =>
            {
                int i = list.FindIndex(v => v.Id == id);
                if (i >= 0) list[i] = list[i] with { Name = name };
                return i >= 0;
            });
        else
            _store.Update(list =>
            {
                if (list.Find(a => a.Id == id) is not { } album) return false;
                album.Name = name;
                return true;
            });
        return true;
    }

    /// <summary>The album goes, its photos are not touched. The token brings it back.</summary>
    public string? Delete(string? id)
    {
        Album? gone = null;
        SmartAlbums.Album? view = null;
        _views.Update(list => (view = list.Find(v => v.Id == id)) != null && list.Remove(view));
        _store.Update(list => (gone = list.Find(a => a.Id == id)) != null && list.Remove(gone));
        return gone == null && view == null ? null : Remember(new(gone, view));
    }

    /// <param name="Files">What was taken out of (or, in <see cref="Album.Out"/>, hidden from) the album.</param>
    /// <param name="View">The view of a deleted album ✦.</param>
    sealed record Back(Album? Files, SmartAlbums.Album? View);
    readonly Dictionary<string, Back> _undo = [];
    readonly Queue<string> _undoOrder = [];

    string Remember(Back a)
    {
        var token = Guid.NewGuid().ToString("N");
        lock (_undo)
        {
            _undo[token] = a;
            _undoOrder.Enqueue(token);
            if (_undoOrder.Count > 10) _undo.Remove(_undoOrder.Dequeue());
        }
        return token;
    }

    /// <summary>"Cofnij" after taking photos out or deleting an album: they are back where they were.</summary>
    public bool Undo(string? token)
    {
        Back? back;
        lock (_undo) if (token == null || !_undo.Remove(token, out back)) return false;
        // deleted, and meanwhile another album got its name
        string Free(string name)
        {
            var free = name;
            for (int n = 2; Named(free) != null; n++) free = $"{name} ({n})";
            return free;
        }
        if (back.View is { } view)
        {
            view = view with { Name = Free(view.Name) };
            _views.Update(list => { list.Add(view); return true; });
        }
        if (back.Files is not { } files) return true;
        bool there = _store.Read(l => l.Exists(a => a.Id == files.Id));
        if (!there && files.Out == null) files.Name = Free(files.Name);
        _store.Update(list =>
        {
            if (list.Find(a => a.Id == files.Id) is not { } album) list.Add(files); // deleted: whole again
            else
            {
                foreach (var (p, e) in files.Items) album.Items.TryAdd(p, e);
                foreach (var p in files.Out?.Keys.ToList() ?? []) album.Out?.Remove(p);
            }
            return true;
        });
        return true;
    }

    // ---------------------------------------------------------------- what happens to the files

    static bool MovePath(List<Album> list, string from, string to)
    {
        bool any = false;
        foreach (var items in Lists(list))
        {
            if (!items.Remove(from, out var e)) continue;
            items.TryAdd(to, e);
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Follows a file. Called for one file after another when thousands are moved, so the list is changed at once but
    /// written once in a while: should the program end before that, the scan finds the files by size and date.
    /// </summary>
    void Follow(Func<List<Album>, bool> change)
    {
        bool any = false, later = false;
        // not readable now: the store keeps the change and makes it again (later) on what the file holds
        _store.Update(l => { any = change(l); return any && (later || (later = _store.Unreadable)); });
        if (!any) return;
        Interlocked.Exchange(ref _unsaved, 1);
        _saver.Change(500, Timeout.Infinite);
    }

    /// <summary>Writes the paths changed since the last save (also when the program closes).</summary>
    public void Flush()
    {
        if (Interlocked.Exchange(ref _unsaved, 0) == 1) _store.Update(_ => true);
    }

    public void Moved(string from, string to) => Follow(l => MovePath(l, from, to));

    public void Moved(IReadOnlyList<(string From, string To)> moves) => Follow(l =>
    {
        bool any = false;
        foreach (var (f, t) in moves) any |= MovePath(l, f, t);
        return any;
    });

    /// <summary>A copy is cleaned up: the albums it was in now hold <paramref name="kept"/>, the same picture that stays.</summary>
    public void Replaced(Photo copy, Photo kept) => Follow(l =>
    {
        bool any = false;
        foreach (var a in l)
        {
            any |= a.Out?.Remove(copy.Path) == true; // the one that stays was not taken out
            if (!a.Items.Remove(copy.Path)) continue;
            a.Items[kept.Path] = Of(kept);
            any = true;
        }
        return any;
    });

    /// <summary>Edited in place (turned): the new size and date.</summary>
    public void Edited(Photo p) => Follow(l =>
    {
        bool any = false;
        foreach (var items in Lists(l))
            if (items.TryGetValue(p.Path, out var e) && e != Of(p)) { items[p.Path] = Of(p); any = true; }
        return any;
    });

    /// <summary>Deleted (Kosz) or set aside in Fototeka: no longer in the album, but not missing either.</summary>
    public void Gone(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return;
        Follow(l =>
        {
            bool any = false;
            foreach (var items in Lists(l))
                foreach (var p in paths)
                    if (items.TryGetValue(p, out var e) && !e.Gone) { items[p] = e with { Gone = true }; any = true; }
            return any;
        });
    }

    /// <summary>
    /// After a scan: files seen again get their present size and date; those that are gone from their place are looked for
    /// among the other files of the library.
    /// </summary>
    public void AfterScan()
    {
        try
        {
            var paths = _store.Read(l => Lists(l).SelectMany(i => i.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (paths.Count == 0) return;
            var here = InLibrary(paths);
            var lost = _store.Read(l => Lists(l).SelectMany(i => i).Where(i => !i.Value.Gone && !here.ContainsKey(i.Key))
                .DistinctBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToList());
            var found = lost.Count == 0 ? [] : Find(lost);
            Follow(l =>
            {
                bool any = false;
                foreach (var items in Lists(l))
                    foreach (var (path, e) in items.ToList())
                    {
                        if (here.TryGetValue(path, out var p))
                        {
                            if (e != Of(p)) { items[path] = Of(p); any = true; }
                        }
                        // one that is in the album already is another photo of it: the lost one stays reported
                        else if (!e.Gone && found.TryGetValue(path, out var np) && !items.ContainsKey(np.Path))
                        {
                            items.Remove(path);
                            items[np.Path] = Of(np);
                            any = true;
                        }
                    }
                return any;
            });
            if (found.Count > 0) FileOps.Log($"albumy: odnaleziono pliki przeniesione poza Fototeką: {found.Count}, dalej brakuje: {lost.Count - found.Count}");
        }
        catch (Exception ex) { FileOps.Log($"albumy po skanowaniu: {ex}"); }
    }

    Dictionary<string, Photo> Find(List<KeyValuePair<string, Entry>> lost)
    {
        var sizes = lost.Select(i => i.Value.Size).ToHashSet();
        var bySize = _library.All.Where(p => sizes.Contains(p.M.Size)).ToLookup(p => p.M.Size);
        var offline = _library.MissingRoots();
        var drives = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Offline(string path)
        {
            if (offline.Any(r => Library.IsUnder(path, r))) return true;
            var root = Path.GetPathRoot(path) ?? "";
            return !(drives.TryGetValue(root, out var there) ? there : drives[root] = Directory.Exists(root));
        }
        var found = new Dictionary<string, Photo>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, e) in lost)
        {
            var name = Path.GetFileName(path);
            bool Named(Photo p) => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
            // the same date to the tick; under the same name also within 2 s (memory cards and pendrives round the time)
            var hits = bySize[e.Size].Where(p => p.M.MTime == e.MTime || Named(p) && Math.Abs(p.M.MTime - e.MTime) <= 2 * TimeSpan.TicksPerSecond).ToList();
            if (hits.Count > 1 && hits.Count(Named) == 1) hits.RemoveAll(p => !Named(p));
            if (hits.Count != 1) continue; // several: guessing could put a wrong photo in the album
            // a drive that is only unplugged comes back with its files: what matches is a copy — unless it is the same
            // place under another letter
            if (Offline(path) ? !SamePlace(path, hits[0].Path) : File.Exists(path)) continue;
            found[path] = hits[0];
        }
        return found;
    }

    static bool SamePlace(string a, string b) =>
        a.Length > 2 && b.Length > 2 && a[1] == ':' && b[1] == ':' && a.AsSpan(2).Equals(b.AsSpan(2), StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- API (every answer carries the list as it is now)

    public void Map(IEndpointRouteBuilder app)
    {
        IResult Answer(int done = 0, string? token = null, string? id = null)
        {
            var (albums, views) = Both();
            return Results.Json(new { id, done, token, albums, views }, Json);
        }
        static IResult NoAlbum() => Api.Error(T("Tego albumu już nie ma."), 404);

        app.MapGet("/api/picked", () =>
            // held by another program: an empty list would look as if there were no albums
            _store.TryReload() & _views.TryReload() ? Answer() : Api.Error(T("Pliku z albumami nie da się teraz odczytać."), 503));

        app.MapGet("/api/picked/missing", (string? id) => Results.Json(Missing(id), Json));

        app.MapPost("/api/picked", (Request req) =>
        {
            if (!NameOk(req.Name, out var name)) return Api.Error(T("Podaj nazwę albumu (do 80 znaków)."));
            var photos = Api.Items(_library, req.Ids);
            if (req.View is { } view && (view.ValueKind != JsonValueKind.Object || view.GetRawText().Length > 40_000)) // many chosen folders: their paths
                return Api.Error(T("Nieprawidłowy widok."));
            if ((req.View is { } v ? CreateView(name, v) : Create(name, photos)) is { } id) return Answer(photos.Count, id: id);
            return Named(name) is { } same ? Api.Error(T("Album „{0}” już istnieje.", same), 409) : Api.Error(T("Za dużo albumów."));
        });

        app.MapPost("/api/picked/add", (Request req) =>
            Add(req.Id, Api.Items(_library, req.Ids)) is >= 0 and var n ? Answer(n, id: req.Id) : NoAlbum());

        app.MapPost("/api/picked/remove", (Request req) =>
        {
            var (n, token) = TakeOut(req.Id, Api.Items(_library, req.Ids).Select(p => p.Path));
            return Answer(n, token);
        });

        // "Wyjmij brakujące": the page showed the list of them
        app.MapPost("/api/picked/forget", (Request req) =>
        {
            var (n, token) = TakeOut(req.Id, Missing(req.Id));
            return Answer(n, token);
        });

        app.MapPost("/api/picked/rename", (Request req) =>
        {
            if (!NameOk(req.Name, out var name)) return Api.Error(T("Podaj nazwę albumu (do 80 znaków)."));
            return Rename(req.Id, name) switch
            {
                true => Answer(id: req.Id),
                false => Api.Error(T("Album „{0}” już istnieje.", Named(name, except: req.Id) ?? name), 409),
                null => NoAlbum(),
            };
        });

        app.MapPost("/api/picked/delete", (Request req) => Delete(req.Id) is { } token ? Answer(1, token) : NoAlbum());

        app.MapPost("/api/picked/undo", (Request req) => Undo(req.Token) ? Answer() : Api.Error(T("Tego nie można już cofnąć."), 409));
    }

    static bool NameOk(string? text, out string name) => (name = text?.Trim() ?? "").Length is > 0 and <= MaxName;
}
