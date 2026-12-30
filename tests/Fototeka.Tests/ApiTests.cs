using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Fototeka.Tests;

/// <summary>Runs the real HTTP server on a random port against a temp library.</summary>
[Collection("FileJobs")] // one file operation at a time in the whole process (FileJobs): run beside each other they refuse each other
public sealed class ApiTests : IAsyncLifetime
{
    readonly TempDir _lib = new();
    readonly TempDir _data = new();
    WebApplication _app = null!;
    HttpClient _http = null!;
    Library _library = null!;
    // the developer copy's models\ (the model is downloaded by the app, not in git)
    internal static readonly AiModel RepoModel = new(Path.Combine(Path.GetDirectoryName(TempDir.Root)!, "..", "models"));

    public async Task InitializeAsync()
    {
        TestFiles.Jpeg(Path.Combine(_lib.Sub("a"), "IMG_1.jpg"), taken: new DateTime(2023, 1, 2, 3, 4, 5), shade: 50);
        File.Copy(Path.Combine(_lib.Path, "a", "IMG_1.jpg"), Path.Combine(_lib.Sub("b"), "IMG_1.jpg"));
        TestFiles.Jpeg(Path.Combine(_lib.Path, "IMG_2.jpg"), shade: 200);

        Environment.SetEnvironmentVariable("FOTOTEKA_AI_MODELS", RepoModel.Folder);
        _library = new Library(_data.Path);
        _app = Program.BuildServer(_library, () => null, port: 0);
        await _app.StartAsync();
        var url = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _http = new HttpClient { BaseAddress = new Uri(url) };

        var r = await Post("/api/roots", new { roots = new[] { _lib.Path } });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        for (int i = 0; i < 300 && (_library.Scanning || _library.Gen == 0); i++) await Task.Delay(20);
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        // a scan started by the test would write its cache into the deleted folder
        for (int i = 0; i < 500 && (_library.Scanning || _library.Hashing); i++) await Task.Delay(20);
        _lib.Dispose();
        _data.Dispose();
    }

    Task<HttpResponseMessage> Post(string path, object? body = null, bool header = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body ?? new { }) };
        if (header) req.Headers.Add(Api.ClientHeader, "1");
        return _http.SendAsync(req);
    }

    async Task<JsonElement> Photos() => (await _http.GetFromJsonAsync<JsonElement>("/api/photos"));

    [Fact]
    public async Task Pictures_load_from_localhost_only_for_our_own_page()
    {
        var id = (await Photos()).GetProperty("photos")[0].GetProperty("id").GetInt32();
        var port = _http.BaseAddress!.Port;
        async Task<HttpStatusCode> Get(string path, string referer, string site = "cross-site")
        {
            var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Add("Sec-Fetch-Site", site);
            req.Headers.Referrer = new Uri(referer);
            return (await _http.SendAsync(req)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Get($"/api/thumb/{id}", $"http://127.0.0.1:{port}/"));        // our page, picture host
        Assert.Equal(HttpStatusCode.OK, await Get($"/api/bigthumb/{id}", $"http://127.0.0.1:{port}/"));     // big tiles: forgotten here once, they stayed blurry
        Assert.Equal(HttpStatusCode.OK, await Get($"/api/view/{id}", $"http://127.0.0.1:{port}/"));
        Assert.Equal(HttpStatusCode.OK, await Get($"/api/full/{id}", $"http://127.0.0.1:{port}/"));
        Assert.Equal(HttpStatusCode.Forbidden, await Get($"/api/bigthumb/{id}", "https://evil.example/"));
        Assert.Equal(HttpStatusCode.Forbidden, await Get($"/api/thumb/{id}", "https://evil.example/"));    // another web site
        Assert.Equal(HttpStatusCode.Forbidden, await Get($"/api/thumb/{id}", $"http://127.0.0.1:{port + 1}/")); // another local app
        Assert.Equal(HttpStatusCode.Forbidden, await Get("/api/photos", $"http://127.0.0.1:{port}/"));      // only pictures, not data
    }

    [Fact]
    public async Task Ai_search_indexes_the_library_and_ranks_every_photo()
    {
        Assert.Empty((await _http.GetFromJsonAsync<JsonElement>("/api/ai/search?q=")).GetProperty("hits").EnumerateArray());
        if (!RepoModel.Ready) // not in git (README: release models-1): without it the search asks for the model
        {
            Assert.True((await _http.GetFromJsonAsync<JsonElement>("/api/ai/search?q=g%C3%B3ry")).GetProperty("needModel").GetBoolean());
            return;
        }
        await _http.GetFromJsonAsync<JsonElement>("/api/ai/search?q=g%C3%B3ry"); // starts indexing
        JsonElement st = default;
        for (int i = 0; i < 600; i++)
        {
            st = await _http.GetFromJsonAsync<JsonElement>("/api/ai");
            if (!st.GetProperty("running").GetBoolean()) break;
            await Task.Delay(50);
        }
        Assert.False(st.GetProperty("running").GetBoolean());
        Assert.Equal(JsonValueKind.Null, st.GetProperty("error").ValueKind);
        Assert.Equal(3, st.GetProperty("indexed").GetInt32());

        var hits = (await _http.GetFromJsonAsync<JsonElement>("/api/ai/search?q=szary%20obrazek")).GetProperty("hits").EnumerateArray().ToList();
        Assert.Equal(3, hits.Count);
        var scores = hits.Select(h => h[1].GetSingle()).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores); // best first
        Assert.True(File.Exists(Path.Combine(_data.Path, "ai-index.bin")));
    }

    [Fact]
    public async Task Album_from_a_view_is_saved_and_deleted_and_never_replaces_another()
    {
        var view = new { kind = "img", fav = true, q = "wakacje", f = new { cam = "", gps = "yes" }, period = new { y = 2025 }, area = (object?)null };
        async Task<JsonElement> Views() => (await _http.GetFromJsonAsync<JsonElement>("/api/picked")).GetProperty("views");
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/picked", new { name = "Wakacje", view })).StatusCode);
        // the page's own list may be out of date or not loaded (#87)
        Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/picked", new { name = "WAKACJE", view = new { kind = "vid" } })).StatusCode);
        var a = Assert.Single((await Views()).EnumerateArray());
        Assert.Equal("img", a.GetProperty("view").GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/api/picked", new { name = "", view })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/api/picked", new { name = "x", view = 5 })).StatusCode);
        await Post("/api/picked/delete", new { id = a.GetProperty("id").GetString() });
        Assert.Empty((await Views()).EnumerateArray());
    }

    /// <summary>Only the program's own scripts run in the page (Program.PagePolicy).</summary>
    [Fact]
    public async Task Every_answer_carries_the_page_policy()
    {
        foreach (var path in new[] { "/", "/core.js", "/api/state", "/api/thumb/999" })
        {
            var r = await _http.GetAsync(path);
            var csp = r.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("script-src 'self';", csp);
            Assert.DoesNotContain("unsafe-eval", csp);
            Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        }
        var html = await _http.GetStringAsync("/");
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)|\son[a-z]+\s*=", html); // an inline script would not run
    }

    [Fact]
    public async Task Lists_photos_and_serves_ui_and_thumbnails()
    {
        var photos = (await Photos()).GetProperty("photos");
        Assert.Equal(3, photos.GetArrayLength());
        var html = await _http.GetStringAsync("/");
        Assert.Contains("<title>Fototeka</title>", html);
        // every local script and stylesheet the page loads is embedded and served
        var local = System.Text.RegularExpressions.Regex.Matches(html, "(?:src|href)=\"([a-z]+\\.(?:js|css))\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("core.js", local);
        Assert.Contains("main.js", local);
        // the scripts share one global scope: a top-level name declared in two files stops the second file entirely
        var owner = new Dictionary<string, string>();
        foreach (var f in local)
        {
            var r = await _http.GetAsync("/" + f);
            Assert.True(r.StatusCode == HttpStatusCode.OK, f + " is not served");
            if (!f.EndsWith(".js")) continue;
            var js = await r.Content.ReadAsStringAsync();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(js, @"^(?:const|let|class|(?:async )?function) (\w+)", System.Text.RegularExpressions.RegexOptions.Multiline))
            {
                var name = m.Groups[1].Value;
                Assert.False(owner.TryGetValue(name, out var other), $"'{name}' is declared in both {other} and {f}");
                owner[name] = f;
            }
        }
        var thumb = await _http.GetAsync($"/api/thumb/{photos[0].GetProperty("id").GetInt32()}");
        Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/thumb/999")).StatusCode);
    }

    [Fact]
    public async Task Big_tiles_get_a_bigger_thumbnail_made_once_and_kept()
    {
        var id = (await Photos()).GetProperty("photos").EnumerateArray().First().GetProperty("id").GetInt32();
        var r = await _http.GetAsync($"/api/bigthumb/{id}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/jpeg", r.Content.Headers.ContentType!.MediaType);
        // kept next to the usual thumbnail, under its own suffix (moves and renames carry it along like the others)
        Assert.Single(Directory.GetFiles(_library.ThumbDir, "*" + Api.BigTileSuffix + ".jpg", SearchOption.AllDirectories));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/bigthumb/999")).StatusCode);
    }

    [Fact]
    public async Task Full_size_picture_has_all_the_pixels_and_is_not_kept_on_disk()
    {
        var path = Path.Combine(_lib.Path, "duzy.tif");
        using (var img = new ImageMagick.MagickImage(ImageMagick.MagickColors.Gray, 3000, 400)) img.Write(path, ImageMagick.MagickFormat.Tiff);
        await Post("/api/scan");
        JsonElement p = default;
        for (int i = 0; i < 300 && p.ValueKind == JsonValueKind.Undefined; i++)
        {
            await Task.Delay(20);
            p = (await Photos()).GetProperty("photos").EnumerateArray().FirstOrDefault(x => x.GetProperty("n").GetString() == "duzy.tif");
        }
        var id = p.GetProperty("id").GetInt32();
        using var full = new ImageMagick.MagickImage(await _http.GetByteArrayAsync($"/api/full/{id}"));
        Assert.Equal((3000u, 400u), (full.Width, full.Height));
        // the page asks for it only when it knows that the preview is smaller than the photo
        Assert.Equal((3000, 400), (p.GetProperty("w").GetInt32(), p.GetProperty("h").GetInt32()));
        Assert.False(Directory.Exists(_library.ThumbDir) && Directory.GetFiles(_library.ThumbDir, Library.CacheKey(_library.Get(id)!) + "*", SearchOption.AllDirectories).Any());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/full/999")).StatusCode);
    }

    [Fact]
    public async Task Big_tile_is_made_from_the_preview_when_there_is_one()
    {
        var id = (await Photos()).GetProperty("photos").EnumerateArray().First().GetProperty("id").GetInt32();
        var p = _library.Get(id)!;
        Assert.Null(Api.BigTileFromPreview(_library, p)); // no preview made yet
        var key = Library.CacheKey(p);
        var preview = Path.Combine(_library.ThumbDir, key[..2], key + "_2560.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(preview)!);
        void Preview(uint w, uint h) { using var img = new ImageMagick.MagickImage(ImageMagick.MagickColors.Gray, w, h); img.Write(preview, ImageMagick.MagickFormat.Jpeg); }
        Preview(2560, 700); // a panorama: too small for a big tile
        Assert.Null(Api.BigTileFromPreview(_library, p));
        Preview(1920, 2560);
        using var big = new ImageMagick.MagickImage(Api.BigTileFromPreview(_library, p)!);
        Assert.Equal((1080u, 1440u), (big.Width, big.Height));
    }

    [Fact]
    public async Task Map_tile_coordinates_are_validated_before_any_download()
    {
        foreach (var u in new[] { "/api/tile/20/0/0", "/api/tile/2/4/0", "/api/tile/2/0/4", "/api/tile/-1/0/0" })
            Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(u)).StatusCode);
    }

    [Fact]
    public async Task Post_without_client_header_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/api/scan", header: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/scan")).StatusCode);
    }

    [Fact]
    public async Task Requests_from_other_sites_or_hosts_are_refused()
    {
        var cross = new HttpRequestMessage(HttpMethod.Get, "/api/photos");
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(cross)).StatusCode);

        var rebinding = new HttpRequestMessage(HttpMethod.Get, "/api/photos");
        rebinding.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(rebinding)).StatusCode);

        var same = new HttpRequestMessage(HttpMethod.Get, "/api/photos");
        same.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(same)).StatusCode);
    }

    [Fact]
    public async Task Duplicates_keep_one_copy_and_move_aside()
    {
        var dups = (await Photos()).GetProperty("photos").EnumerateArray().Where(p => p.GetProperty("n").GetString() == "IMG_1.jpg")
            .Select(p => p.GetProperty("id").GetInt32()).ToArray();
        Assert.Equal(2, dups.Length);

        // both copies selected: refused, nothing moved
        var all = await (await Post("/api/dups/apply", new { ids = dups, action = "move", mode = "name" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, all.GetProperty("done").GetInt32());
        Assert.Equal(2, all.GetProperty("failed").GetArrayLength());

        var one = await (await Post("/api/dups/apply", new { ids = new[] { dups[1] }, action = "move", mode = "name" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, one.GetProperty("done").GetInt32());
        Assert.Single(Directory.GetFiles(Path.Combine(_lib.Path, "duplicates"), "*", SearchOption.AllDirectories));
        Assert.Equal(2, (await Photos()).GetProperty("photos").GetArrayLength());
    }

    [Fact]
    public async Task Duplicates_cleared_in_the_background_give_the_same_result()
    {
        var dups = (await Photos()).GetProperty("photos").EnumerateArray().Where(p => p.GetProperty("n").GetString() == "IMG_1.jpg")
            .Select(p => p.GetProperty("id").GetInt32()).ToArray();
        await Post("/api/fav", new { ids = new[] { dups[1] }, on = true });
        var job = (await (await Post("/api/dups/apply", new { ids = new[] { dups[1] }, action = "move", mode = "name", job = true }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("job").GetString();
        JsonElement st = default;
        for (int i = 0; i < 500; i++)
        {
            st = await _http.GetFromJsonAsync<JsonElement>($"/api/job/{job}");
            if (st.GetProperty("finished").GetBoolean()) break;
            await Task.Delay(20);
        }
        Assert.True(st.GetProperty("finished").GetBoolean());
        Assert.Equal((1, 1), (st.GetProperty("total").GetInt32(), st.GetProperty("processed").GetInt32()));
        Assert.Equal([dups[1]], st.GetProperty("removed").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(dups[0], st.GetProperty("marked")[0].GetProperty("id").GetInt32()); // the heart is on the copy that stays
        Assert.Equal(1, (await (await Post("/api/dups/undo", new { token = st.GetProperty("undo").GetString() })).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("done").GetInt32());
    }

    [Fact]
    public async Task Duplicates_keep_one_copy_also_when_the_other_was_deleted_outside_the_app()
    {
        var dups = (await Photos()).GetProperty("photos").EnumerateArray().Where(p => p.GetProperty("n").GetString() == "IMG_1.jpg").ToArray();
        Assert.Equal(2, dups.Length);
        string PathOf(JsonElement p) => Path.Combine(p.GetProperty("d").GetString()!, p.GetProperty("n").GetString()!);
        File.Delete(PathOf(dups[0]));                     // gone since the scan; the library still lists it

        var r = await (await Post("/api/dups/apply", new { ids = new[] { dups[1].GetProperty("id").GetInt32() }, action = "trash", mode = "name" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, r.GetProperty("done").GetInt32());
        Assert.Equal(1, r.GetProperty("failed").GetArrayLength());
        Assert.True(File.Exists(PathOf(dups[1])));        // the last copy stays
    }

    [Fact]
    public async Task Duplicates_keep_one_copy_also_when_the_kept_copy_was_changed_outside_the_app()
    {
        var dups = (await Photos()).GetProperty("photos").EnumerateArray().Where(p => p.GetProperty("n").GetString() == "IMG_1.jpg").ToArray();
        Assert.Equal(2, dups.Length);
        string PathOf(JsonElement p) => Path.Combine(p.GetProperty("d").GetString()!, p.GetProperty("n").GetString()!);
        // edited in another program since the scan (same size, new time): it may no longer be the same picture
        File.SetLastWriteTimeUtc(PathOf(dups[0]), DateTime.UtcNow.AddMinutes(5));

        var r = await (await Post("/api/dups/apply", new { ids = new[] { dups[1].GetProperty("id").GetInt32() }, action = "trash", mode = "name" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, r.GetProperty("done").GetInt32());
        Assert.Equal(1, r.GetProperty("failed").GetArrayLength());
        Assert.True(File.Exists(PathOf(dups[1])));
    }

    [Fact]
    public async Task Transfer_copy_and_move()
    {
        using var dest = new TempDir();
        var ids = (await Photos()).GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetInt32()).ToArray();

        var copy = await RunTransfer(ids, dest.Path, move: false);
        Assert.Equal(2, copy.GetProperty("done").GetInt32());
        Assert.Equal(1, copy.GetProperty("there").GetInt32()); // the two IMG_1.jpg are the same file
        Assert.Equal(["IMG_1.jpg", "IMG_2.jpg"], Directory.GetFiles(dest.Path).Select(Path.GetFileName).Order());
        copy = await RunTransfer(ids, dest.Path, move: false);
        Assert.Equal((0, 3), (copy.GetProperty("done").GetInt32(), copy.GetProperty("there").GetInt32()));
        Assert.False(File.Exists(Path.Combine(dest.Path, Albums.Marker))); // an ordinary folder: chosen for the library, it shows

        // a whole album: into a folder with its name, the answer says which
        var album = await (await Post("/api/transfer", new { ids, dest = dest.Path, move = false, folder = "Rzym: 1/2" })).Content.ReadFromJsonAsync<JsonElement>();
        var into = Path.Combine(dest.Path, "Rzym- 1-2");
        Assert.Equal(into, album.GetProperty("dest").GetString());
        await JobEnd(album);
        Assert.Equal(["IMG_1.jpg", "IMG_2.jpg"], Directory.GetFiles(into).Select(Path.GetFileName).Order());
        Assert.Equal(2, Directory.GetFiles(dest.Path).Length); // nothing loose beside it

        var move = await RunTransfer([ids[0]], dest.Path, move: true);
        Assert.Equal(1, move.GetProperty("removed").GetArrayLength());
        Assert.Equal(3, Directory.GetFiles(dest.Path).Length); // a moved file is never dropped: IMG_1 (2).jpg
        Assert.Equal(2, (await Photos()).GetProperty("photos").GetArrayLength());

        var bad = await Post("/api/transfer", new { ids, dest = Path.Combine(dest.Path, "nope"), move = false });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    /// <summary>Starts a copy / move of the ids and waits for the background job's last state.</summary>
    async Task<JsonElement> RunTransfer(int[] ids, string dest, bool move)
    {
        var r = await Post("/api/transfer", new { ids, dest, move });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await JobEnd(await r.Content.ReadFromJsonAsync<JsonElement>());
    }

    async Task<JsonElement> JobEnd(JsonElement started)
    {
        var job = started.GetProperty("job").GetString();
        for (int i = 0; i < 500; i++)
        {
            var st = await _http.GetFromJsonAsync<JsonElement>($"/api/job/{job}");
            if (st.GetProperty("finished").GetBoolean()) return st;
            await Task.Delay(20);
        }
        throw new TimeoutException("transfer job did not finish");
    }

    [Fact]
    public async Task Trash_does_not_count_a_file_that_is_no_longer_there()
    {
        var p = (await Photos()).GetProperty("photos").EnumerateArray().First(x => x.GetProperty("n").GetString() == "IMG_2.jpg");
        var path = Path.Combine(p.GetProperty("d").GetString()!, "IMG_2.jpg");
        var moved = Path.Combine(_lib.Sub("2024"), "IMG_2.jpg");
        File.Move(path, moved);                              // e.g. sorted into rok\miesiąc by another job

        var r = await (await Post("/api/trash", new { ids = new[] { p.GetProperty("id").GetInt32() } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, r.GetProperty("done").GetInt32());   // not "Usunięto do Kosza: 1"
        Assert.Equal(1, r.GetProperty("failed").GetArrayLength());
        Assert.True(r.GetProperty("rescan").GetBoolean());
        Assert.True(File.Exists(moved));
        for (int i = 0; i < 300 && _library.Scanning; i++) await Task.Delay(20);
        Assert.Contains((await Photos()).GetProperty("photos").EnumerateArray(), x => x.GetProperty("d").GetString() == Path.GetDirectoryName(moved));
    }

    [Fact]
    public async Task Moved_files_keep_their_place_in_the_list_before_the_rescan()
    {
        var p = (await Photos()).GetProperty("photos").EnumerateArray().First(x => x.GetProperty("n").GetString() == "IMG_2.jpg");
        int id = p.GetProperty("id").GetInt32();
        var from = Path.Combine(p.GetProperty("d").GetString()!, "IMG_2.jpg");
        var to = Path.Combine(_lib.Sub("2024", "2024-05"), "IMG_2.jpg");
        File.Move(from, to);
        _library.FilesMoved([(from, to)]);                   // what sorting a backup folder reports after each move

        Assert.Equal(to, _library.Get(id)!.Path);            // same id, new place: thumbnail, Kosz and "Pokaż w folderze" use it
        var again = (await Photos()).GetProperty("photos").EnumerateArray().First(x => x.GetProperty("id").GetInt32() == id);
        Assert.Equal(Path.GetDirectoryName(to), again.GetProperty("d").GetString());
    }

    [Fact]
    public async Task File_operations_never_run_at_the_same_time()
    {
        using var dest = new TempDir();
        var photos = (await Photos()).GetProperty("photos").EnumerateArray().ToList();
        var ids = photos.Select(p => p.GetProperty("id").GetInt32()).ToArray();
        using (var held = FileJobs.TryEnter())   // another operation is running
        {
            Assert.NotNull(held);
            Assert.Null(FileJobs.TryEnter());
            Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/trash", new { ids = new[] { ids[0] } })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/dups/apply", new { ids = new[] { ids[0] }, action = "trash", mode = "name" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/transfer", new { ids, dest = dest.Path, move = true })).StatusCode);
            Assert.Empty(Directory.GetFiles(dest.Path));
            Assert.Equal(3, (await Photos()).GetProperty("photos").GetArrayLength());
        }
        // free again: a finished job lets the next one in
        Assert.Equal(2, (await RunTransfer(ids, dest.Path, move: false)).GetProperty("done").GetInt32()); // two of the three are the same file
        using var next = FileJobs.TryEnter();
        Assert.NotNull(next);
    }

    [Fact]
    public async Task Favorites_and_rotate()
    {
        var p = (await Photos()).GetProperty("photos").EnumerateArray().First(x => x.GetProperty("n").GetString() == "IMG_2.jpg");
        int id = p.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/fav", new { ids = new[] { id }, on = true })).StatusCode);
        Assert.True((await Photos()).GetProperty("photos").EnumerateArray().First(x => x.GetProperty("id").GetInt32() == id).GetProperty("f").GetBoolean());

        // a WIC-written JPEG has no orientation tag: it gets one, without asking about a re-encode
        var rot = await (await Post($"/api/rotate/{id}?dir=right")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(rot.TryGetProperty("needsReencode", out _));
        Assert.Equal(id, rot.GetProperty("item").GetProperty("id").GetInt32());
        var again = await (await Post($"/api/rotate/{id}?dir=right")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, again.GetProperty("item").GetProperty("id").GetInt32());
    }

    async Task<(int Id, string Path)[]> Pictures() => (await Photos()).GetProperty("photos").EnumerateArray()
        .Select(x => (x.GetProperty("id").GetInt32(), Path.Combine(x.GetProperty("d").GetString()!, x.GetProperty("n").GetString()!))).ToArray();

    /// <summary>Two quick presses on the same photo add up, however close they are.</summary>
    [Fact]
    public async Task Two_rotations_of_one_photo_at_once_make_180_degrees()
    {
        var (id, path) = (await Pictures())[0];
        var both = await Task.WhenAll(Post($"/api/rotate/{id}?dir=right"), Post($"/api/rotate/{id}?dir=right"));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(3, Library.ReadMeta(path, 1, 1).Or); // 3 = upside down
    }

    /// <summary>A photo that takes long (here: held open by another program, so its save is retried for over a second)
    /// does not keep the others waiting (#55).</summary>
    [Fact]
    public async Task Rotating_another_photo_does_not_wait()
    {
        var pics = await Pictures();
        Task<HttpResponseMessage> slow;
        using (new FileStream(pics[0].Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            slow = Post($"/api/rotate/{pics[0].Id}?dir=right");
            await Task.Delay(200); // it is saving now
            Assert.Equal(HttpStatusCode.OK, (await Post($"/api/rotate/{pics[1].Id}?dir=right")).StatusCode);
            Assert.False(slow.IsCompleted, "drugie zdjęcie czekało na pierwsze");
        }
        (await slow).Dispose();
    }

    [Fact]
    public async Task Copy_paths_without_window_returns_text_for_browser_fallback()
    {
        var ids = (await Photos()).GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetInt32()).Take(2).ToArray();
        var r = await (await Post("/api/copypaths", new { ids })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(r.GetProperty("ok").GetBoolean());
        var lines = r.GetProperty("text").GetString()!.Split("\r\n");
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.True(File.Exists(l)));
    }

    [Fact]
    public async Task Folder_browser_lists_subfolders_with_counts_and_previews()
    {
        File.WriteAllText(Path.Combine(_lib.Path, "notes.txt"), "x");
        var l = await _http.GetFromJsonAsync<JsonElement>("/api/browse?path=" + Uri.EscapeDataString(_lib.Path));
        var dirs = l.GetProperty("dirs").EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("media").GetInt32());
        Assert.Equal(1, dirs["a"]);
        Assert.Equal(1, dirs["b"]);
        Assert.Equal(1, l.GetProperty("fileCount").GetInt32()); // IMG_2.jpg; notes.txt is not media
        var file = l.GetProperty("files")[0].GetProperty("path").GetString()!;

        var thumb = await _http.GetAsync("/api/fthumb?path=" + Uri.EscapeDataString(file));
        Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType!.MediaType);
        // only photo/video files can be read through it
        var txt = await _http.GetAsync("/api/fthumb?path=" + Uri.EscapeDataString(Path.Combine(_lib.Path, "notes.txt")));
        Assert.Equal(HttpStatusCode.NotFound, txt.StatusCode);

        var c = await _http.GetFromJsonAsync<JsonElement>("/api/browse/count?path=" + Uri.EscapeDataString(_lib.Path));
        Assert.Equal(3, c.GetProperty("photos").GetInt32());
        Assert.False(c.GetProperty("capped").GetBoolean());

        var start = await _http.GetFromJsonAsync<JsonElement>("/api/browse");
        Assert.True(start.GetProperty("places").GetArrayLength() > 0);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/browse?path=" + Uri.EscapeDataString(Path.Combine(_lib.Path, "nope")))).StatusCode);
    }

    /// <summary>#73: a preview is drawn only for a file directly in a folder that "add folders" has shown.</summary>
    [Fact]
    public async Task Folder_preview_is_drawn_only_for_folders_that_were_shown()
    {
        var inside = Path.Combine(_lib.Path, "IMG_2.jpg");
        var deeper = Directory.GetFiles(_lib.Sub("a"), "*.jpg").Single();
        Task<HttpResponseMessage> Preview(string file) => _http.GetAsync("/api/fthumb?path=" + Uri.EscapeDataString(file));
        Assert.Equal(HttpStatusCode.NotFound, (await Preview(inside)).StatusCode); // nothing was shown yet

        // shown with a trailing backslash and in other letters: still the same folder
        (await _http.GetAsync("/api/browse?path=" + Uri.EscapeDataString(_lib.Path.ToUpperInvariant() + "\\"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Preview(inside)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Preview(deeper)).StatusCode); // a subfolder was only listed, not opened
        Assert.Equal(HttpStatusCode.NotFound, (await Preview(Path.Combine(_lib.Path, "x", "..", "a", Path.GetFileName(deeper)))).StatusCode);

        (await _http.GetAsync("/api/browse?path=" + Uri.EscapeDataString(_lib.Sub("a")))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await Preview(deeper)).StatusCode);
    }

    [Fact]
    public async Task Folder_browser_is_not_readable_from_other_sites()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/browse?path=" + Uri.EscapeDataString(_lib.Path));
        req.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public void Deep_count_skips_duplicates_folder()
    {
        Directory.CreateDirectory(Path.Combine(_lib.Path, "duplicates"));
        File.Copy(Path.Combine(_lib.Path, "IMG_2.jpg"), Path.Combine(_lib.Path, "duplicates", "IMG_2.jpg"));
        File.WriteAllBytes(Path.Combine(_lib.Sub("a"), "clip.mp4"), TestFiles.Mp4(null));
        var c = Browse.CountDeep(_lib.Path, CancellationToken.None);
        Assert.Equal(3, c.Photos);
        Assert.Equal(1, c.Videos);
    }

    [Fact]
    public async Task Roots_validation()
    {
        var r = await Post("/api/roots", new { roots = new[] { _lib.Path, Path.Combine(_lib.Path, "does-not-exist") } });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("nie istnieje", await r.Content.ReadAsStringAsync());
    }
}
