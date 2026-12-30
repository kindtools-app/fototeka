using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Fototeka.Tests;

/// <summary>Albums: photos picked by hand, kept by path; nothing is copied. Albums ✦: what was changed in them by hand (PhotoAlbums.cs).</summary>
public class PhotoAlbumTests
{
    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }

    static void Rescan(Library lib) { lib.StartScan(); WaitScan(lib); }

    static Library Open(string data, params string[] roots)
    {
        var lib = new Library(data);
        if (!lib.Roots.SequenceEqual(roots)) lib.SetRoots([.. roots]); else lib.StartScan();
        WaitScan(lib);
        return lib;
    }

    // every file with other content and its own date, like photos have
    static string File_(string dir, string name, int n)
    {
        Directory.CreateDirectory(dir);
        var f = Path.Combine(dir, name);
        File.WriteAllBytes(f, Enumerable.Repeat((byte)n, 100 + n).ToArray());
        File.SetLastWriteTimeUtc(f, new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(n));
        return f;
    }

    static Photo At(Library lib, string path) => Assert.Single(lib.All, p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
    static string[] Shown(Library lib, string? id) => lib.PhotoAlbums.List().Single(a => a.Id == id).Ids.Select(i => lib.Get(i)!.Path).Order().ToArray();
    static int Missing(Library lib, string? id) => lib.PhotoAlbums.List().Single(a => a.Id == id).Missing;

    [Fact]
    public void Album_is_kept_across_restarts_and_changes_no_file()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Wakacje", [At(lib, a)]);
        Assert.NotNull(id);
        Assert.Null(lib.PhotoAlbums.Create("WAKACJE", []));             // one name, one album
        Assert.Equal(1, lib.PhotoAlbums.Add(id, [At(lib, a), At(lib, b)])); // only the new one is counted
        Assert.Equal(-1, lib.PhotoAlbums.Add("x", [At(lib, a)]));

        var again = Open(data.Path, dir.Path);
        Assert.Equal([a, b], Shown(again, id));
        Assert.Equal(0, Missing(again, id));
        Assert.Equal(["a.jpg", "b.jpg"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Taking_out_and_deleting_can_be_undone()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a), At(lib, b)]);

        var (n, token) = lib.PhotoAlbums.TakeOut(id, [a]);
        Assert.Equal(1, n);
        Assert.Equal([b], Shown(lib, id));
        Assert.True(File.Exists(a));
        Assert.True(lib.PhotoAlbums.Undo(token));
        Assert.False(lib.PhotoAlbums.Undo(token)); // once
        Assert.Equal([a, b], Shown(lib, id));

        token = lib.PhotoAlbums.Delete(id);
        Assert.Empty(lib.PhotoAlbums.List());
        Assert.NotNull(lib.PhotoAlbums.Create("album", [])); // the name was taken meanwhile
        Assert.True(lib.PhotoAlbums.Undo(token));
        Assert.Equal([a, b], Shown(lib, id));
        Assert.Equal(["Album (2)", "album"], lib.PhotoAlbums.List().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal([a, b], Shown(Open(data.Path, dir.Path), id));
    }

    [Fact]
    public void Album_can_be_renamed_but_not_to_a_name_that_is_taken()
    {
        using var data = new TempDir();
        var lib = new Library(data.Path);
        string? a = lib.PhotoAlbums.Create("Wakacje", []), b = lib.PhotoAlbums.Create("Babcia", []);
        Assert.True(lib.PhotoAlbums.Rename(a, "wakacje")); // only the letter case
        Assert.False(lib.PhotoAlbums.Rename(b, "Wakacje"));
        Assert.Null(lib.PhotoAlbums.Rename("x", "Inna"));
        Assert.True(lib.PhotoAlbums.Rename(b, "Do druku"));
        Assert.Equal(["Do druku", "wakacje"], new Library(data.Path).PhotoAlbums.List().Select(x => x.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Album_follows_files_moved_and_edited_in_Fototeka()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2), c = File_(dir.Path, "c.jpg", 3);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a), At(lib, b), At(lib, c)]);
        string a2 = Path.Combine(dir.Path, "sub", "a.jpg"), b2 = Path.Combine(dir.Path, "sub", "b nowe.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(a2)!);
        File.Move(a, a2);
        lib.MovedFile(a, a2);
        File.Move(b, b2);
        lib.FilesMoved([(b, b2)]);
        // edited in place: another size and date, then moved outside: found by the new ones
        File.WriteAllBytes(c, new byte[777]);
        lib.Refresh(At(lib, c).Id);
        var c2 = Path.Combine(dir.Path, "sub", "zupełnie inna nazwa.jpg");
        File.Move(c, c2);
        Rescan(lib);
        Assert.Equal(new[] { a2, b2, c2 }.Order(), Shown(lib, id));
        Assert.Equal(0, Missing(lib, id));
        lib.PhotoAlbums.Flush();
        Assert.Equal(new[] { a2, b2, c2 }.Order(), Shown(Open(data.Path, dir.Path), id));
    }

    [Fact]
    public void File_moved_or_renamed_outside_is_found_and_a_doubtful_one_is_reported()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2), c = File_(dir.Path, "c.jpg", 3);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a), At(lib, b), At(lib, c)]);
        var a2 = Path.Combine(dir.Path, "Nowy folder", "IMG.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(a2)!);
        File.Move(a, a2);
        // b: two files with its size and date under other names; which one is it?
        File.Copy(b, Path.Combine(dir.Path, "b1.jpg"));
        File.Move(b, Path.Combine(dir.Path, "b2.jpg"));
        foreach (var f in new[] { "b1.jpg", "b2.jpg" }) File.SetLastWriteTimeUtc(Path.Combine(dir.Path, f), new DateTime(2024, 5, 1, 12, 2, 0, DateTimeKind.Utc));
        File.Delete(c);
        Rescan(lib);
        Assert.Equal([a2], Shown(lib, id));
        Assert.Equal(2, Missing(lib, id));
        Assert.Equal([b, c], lib.PhotoAlbums.Missing(id));

        File_(dir.Path, "c.jpg", 3); // back in its place: shown again by itself
        Rescan(lib);
        Assert.Equal(new[] { a2, c }.Order(), Shown(lib, id));
        Assert.Equal([b], lib.PhotoAlbums.Missing(id));
    }

    [Fact]
    public void Folder_taken_off_the_list_or_unplugged_keeps_its_photos_in_the_album()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string one = Path.Combine(dir.Path, "one"), two = Path.Combine(dir.Path, "two");
        string a = File_(one, "a.jpg", 1), copy = File_(two, "a.jpg", 1);
        var lib = Open(data.Path, one, two);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a)]);

        lib.SetRoots([two]); // the file is still there, only not shown: the copy must not take its place
        WaitScan(lib);
        Assert.Equal([a], lib.PhotoAlbums.Missing(id));

        lib.SetRoots([one, two]);
        WaitScan(lib);
        Assert.Equal([a], Shown(lib, id));

        Directory.Move(one, one + "-off"); // the whole folder is not there, like a drive that was unplugged
        Rescan(lib);
        Assert.Equal([a], lib.PhotoAlbums.Missing(id));
        Directory.Move(one + "-off", one);
        Rescan(lib);
        Assert.Equal([a], Shown(lib, id));
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void Deleted_in_Fototeka_is_not_missing_and_comes_back_when_restored()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a), At(lib, b)]);
        File.Delete(a);
        lib.Remove([At(lib, a).Id]);
        Assert.Equal([b], Shown(lib, id));
        Assert.Equal(0, Missing(lib, id));
        File_(dir.Path, "a.jpg", 1);
        Rescan(lib);
        Assert.Equal([a, b], Shown(lib, id));
        File.Delete(a); // now outside: this one is missing
        Rescan(lib);
        Assert.Equal(1, Missing(lib, id));
    }

    [Fact]
    public void Unreadable_file_is_not_overwritten_and_changes_wait_for_it()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.Create("Album", [At(lib, a)]);
        var file = Path.Combine(data.Path, "photo-albums.json");
        Library held;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            held = Open(data.Path, dir.Path);
            Assert.True(held.PhotoAlbums.Store.Unreadable);
            Assert.NotNull(held.PhotoAlbums.Create("Drugi", [At(held, b)]));
        }
        Assert.True(held.PhotoAlbums.Store.TryReload());
        Assert.Equal(["Album", "Drugi"], held.PhotoAlbums.List().Select(x => x.Name).Order());
        Assert.Equal([a], Shown(Open(data.Path, dir.Path), id));
    }

    [Fact]
    public void Five_thousand_photos_moved_one_after_another_are_written_in_seconds()
    {
        using var data = new TempDir();
        var lib = new Library(data.Path);
        var photos = Enumerable.Range(0, 5000).Select(i =>
            new Photo(i, $@"C:\Zdjęcia\Telefon\2024\IMG_{i:0000}.jpg", $"IMG_{i:0000}.jpg", @"C:\Zdjęcia\Telefon\2024", false, new Meta(1000 + i, i, null, null, null, null, 1, 0, 0))).ToList();
        var id = lib.PhotoAlbums.Create("Duży", photos);
        var w = System.Diagnostics.Stopwatch.StartNew();
        foreach (var p in photos) lib.PhotoAlbums.Moved(p.Path, p.Path.Replace("Telefon", "Archiwum"));
        lib.PhotoAlbums.Flush();
        Assert.True(w.Elapsed < TimeSpan.FromSeconds(10), w.Elapsed.ToString());
        Assert.All(new Library(data.Path).PhotoAlbums.Missing(id), p => Assert.Contains("Archiwum", p));
    }

    // ------------------------------------------------------------ an album ✦: a view, with changes made by hand

    static JsonElement View() => JsonDocument.Parse("{\"kind\":\"all\",\"period\":{\"y\":2024}}").RootElement;
    static string[] Files(Library lib, IEnumerable<int> ids) => ids.Select(i => lib.Get(i)!.Path).Order().ToArray();
    static PhotoAlbums.ShownView TheView(Library lib) => Assert.Single(lib.PhotoAlbums.Both().Views);

    [Fact]
    public void Photos_taken_out_of_a_view_and_added_to_it_are_remembered_and_followed()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.CreateView("Rok 2024", View());
        Assert.Empty(lib.PhotoAlbums.List());

        var (n, token) = lib.PhotoAlbums.TakeOut(id, [a]);
        Assert.Equal(1, n);
        Assert.Equal([a], Files(lib, TheView(lib).Out));
        Assert.Equal((0, null), lib.PhotoAlbums.TakeOut(id, [a])); // it is out already
        Assert.True(lib.PhotoAlbums.Undo(token));
        Assert.Empty(TheView(lib).Out);

        lib.PhotoAlbums.TakeOut(id, [a]);
        Assert.Equal(1, lib.PhotoAlbums.Add(id, [At(lib, b)]));
        // moved in Fototeka and outside of it, then a restart: both lists still know their files
        var moved = Path.Combine(dir.Path, "sub", "a.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(a, moved);
        lib.MovedFile(a, moved);
        lib.PhotoAlbums.Flush();
        var outside = Path.Combine(dir.Path, "sub", "b2.jpg");
        File.Move(b, outside);
        lib = Open(data.Path, dir.Path);
        Assert.Equal([moved], Files(lib, TheView(lib).Out));
        Assert.Equal([outside], Files(lib, TheView(lib).Ids));
        Assert.Equal(0, TheView(lib).Missing);
        Assert.Equal("all", TheView(lib).View.GetProperty("kind").GetString());

        // added again: no longer taken out
        Assert.Equal(1, lib.PhotoAlbums.Add(id, [At(lib, moved)]));
        Assert.Empty(TheView(lib).Out);
        // taken out after it was added by hand, and back: added by hand as before
        (_, token) = lib.PhotoAlbums.TakeOut(id, [moved]);
        Assert.Equal([outside], Files(lib, TheView(lib).Ids));
        Assert.Equal([moved], Files(lib, TheView(lib).Out));
        lib.PhotoAlbums.Undo(token);
        Assert.Equal(2, TheView(lib).Ids.Length);
        Assert.Empty(TheView(lib).Out);
    }

    [Fact]
    public void Names_are_unique_among_both_kinds_and_a_deleted_view_comes_back_whole()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(dir.Path, "a.jpg", 1), b = File_(dir.Path, "b.jpg", 2);
        var lib = Open(data.Path, dir.Path);
        var album = lib.PhotoAlbums.Create("Wakacje", []);
        Assert.Null(lib.PhotoAlbums.CreateView("wakacje", View()));
        var view = lib.PhotoAlbums.CreateView("Rok", View());
        Assert.Null(lib.PhotoAlbums.Create("ROK", []));
        Assert.False(lib.PhotoAlbums.Rename(album, "rok"));
        Assert.False(lib.PhotoAlbums.Rename(view, "WAKACJE"));
        Assert.True(lib.PhotoAlbums.Rename(view, "Rok 2024"));

        lib.PhotoAlbums.TakeOut(view, [a]);
        lib.PhotoAlbums.Add(view, [At(lib, b)]);
        var token = lib.PhotoAlbums.Delete(view);
        Assert.Empty(lib.PhotoAlbums.Both().Views);
        Assert.NotNull(lib.PhotoAlbums.Create("rok 2024", []));
        Assert.True(lib.PhotoAlbums.Undo(token));
        lib = Open(data.Path, dir.Path);
        Assert.Equal("Rok 2024 (2)", TheView(lib).Name);
        Assert.Equal([a], Files(lib, TheView(lib).Out));
        Assert.Equal([b], Files(lib, TheView(lib).Ids));
        Assert.Null(lib.PhotoAlbums.Delete("nie ma"));
    }

    [Fact]
    public void Views_saved_by_an_older_version_are_albums_now()
    {
        using var data = new TempDir();
        File.WriteAllText(Path.Combine(data.Path, "smart-albums.json"), "[{\"id\":\"1\",\"name\":\"Rok\",\"view\":{\"kind\":\"img\"}},{\"id\":\"2\",\"name\":\"rok\",\"view\":{}}]");
        var lib = new Library(data.Path);
        Assert.Equal(["Rok", "rok"], lib.PhotoAlbums.Both().Views.Select(v => v.Name));
        Assert.True(lib.PhotoAlbums.Rename("2", "Inny"));
    }

    [Fact]
    public void Cleaning_up_a_copy_that_was_taken_out_does_not_take_out_the_one_that_stays()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(Path.Combine(dir.Path, "one"), "a.jpg", 1), copy = File_(Path.Combine(dir.Path, "two"), "a.jpg", 1);
        var lib = Open(data.Path, dir.Path);
        var id = lib.PhotoAlbums.CreateView("Rok", View());
        lib.PhotoAlbums.TakeOut(id, [copy]);
        lib.PhotoAlbums.Replaced(At(lib, copy), At(lib, a));
        Assert.Empty(TheView(lib).Out);
    }

    // ------------------------------------------------------------ through the server

    static async Task<JsonElement> Post(HttpClient http, string url, object body)
    {
        var r = await http.PostAsJsonAsync(url, body);
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{url}: {(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Cleaned_up_copy_is_replaced_by_the_one_that_stays_also_after_undo()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        string a = File_(Path.Combine(dir.Path, "one"), "a.jpg", 1), copy = File_(Path.Combine(dir.Path, "two"), "a.jpg", 1);
        var lib = Open(data.Path, dir.Path);
        await using var app = Program.BuildServer(lib, () => null, port: 0);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        http.DefaultRequestHeaders.Add("X-Fototeka", "1");

        var made = await Post(http, "/api/picked", new { name = "Album", ids = new[] { At(lib, copy).Id } });
        var id = made.GetProperty("id").GetString();
        Assert.Equal(1, made.GetProperty("albums")[0].GetProperty("ids").GetArrayLength());
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/picked", new { name = "ALBUM" })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/picked/add", new { id = "nie ma", ids = new[] { 0 } })).StatusCode);

        var r = await Post(http, "/api/dups/apply", new { ids = new[] { At(lib, copy).Id }, action = "move", mode = "name" });
        Assert.Equal(1, r.GetProperty("done").GetInt32());
        Assert.Equal([a], Shown(lib, id));
        Assert.Equal(0, Missing(lib, id));
        await Post(http, "/api/dups/undo", new { token = r.GetProperty("undo").GetString() });
        WaitScan(lib);
        Assert.Equal([a], Shown(lib, id));

        // a shot of a series set aside by the user is no "missing" photo either
        await Post(http, "/api/picked/add", new { id, ids = new[] { At(lib, copy).Id } });
        lib.MovedFile(copy, Path.Combine(dir.Path, "duplicates", "a.jpg"));
        lib.PhotoAlbums.Gone([Path.Combine(dir.Path, "duplicates", "a.jpg")]);
        Assert.Equal(0, Missing(lib, id));
        await app.StopAsync();
    }
}
