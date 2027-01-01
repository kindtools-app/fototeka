using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Fototeka.Tests;

/// <summary>The real server on a temp library, for tests that join several modules. Every photo carries a mark at its end
/// ("#M007#"), so it can be recognised after being moved, renamed or rotated.</summary>
public sealed class TestServer : IDisposable
{
    public readonly TempDir Lib = new(), Data = new(), Out = new();
    public readonly Library Library;
    readonly WebApplication _app;
    public readonly HttpClient Http;

    public TestServer(Action<TestServer>? prepare = null, string[]? roots = null)
    {
        prepare?.Invoke(this);
        Library = new Library(Data.Path);
        _app = Program.BuildServer(Library, () => null, port: 0);
        _app.StartAsync().GetAwaiter().GetResult();
        Http = new HttpClient { BaseAddress = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };
        SetRoots(roots ?? [Lib.Path]);
    }

    public void SetRoots(params string[] roots)
    {
        Library.SetRoots([.. roots]);
        Settle();
    }

    public void Settle()
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        Thread.Sleep(20);
        while ((Library.Scanning || Library.Hashing || Library.Gen == 0) && DateTime.UtcNow < until) Thread.Sleep(10);
        Assert.False(Library.Scanning);
    }

    static readonly byte[] Picture = MakePicture();
    static byte[] MakePicture()
    {
        using var t = new TempDir();
        return File.ReadAllBytes(TestFiles.Jpeg(Path.Combine(t.Path, "x.jpg"), taken: new DateTime(2023, 1, 2, 3, 4, 5)));
    }

    /// <summary>A photo with the mark; two photos with different marks have the same size.</summary>
    public string Photo(string relative, int mark, string? root = null)
    {
        var path = Path.Combine(root ?? Lib.Path, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [.. Picture, .. Encoding.ASCII.GetBytes($"#M{mark:000}#")]);
        return path;
    }

    public static int MarkOf(string path)
    {
        var b = File.ReadAllBytes(path);
        for (int i = b.Length - 6; i >= 0; i--)
            if (b[i] == '#' && b[i + 1] == 'M' && b[i + 5] == '#') return int.Parse(Encoding.ASCII.GetString(b, i + 2, 3));
        return -1;
    }

    public static IEnumerable<string> Files(string dir) => Directory.EnumerateFiles(dir, "*.jpg", SearchOption.AllDirectories);

    public JsonElement Post(string path, object body, HttpStatusCode? expect = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        req.Headers.Add(Api.ClientHeader, "1");
        using var r = Http.SendAsync(req).GetAwaiter().GetResult();
        var text = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (expect != null) Assert.Equal(expect, r.StatusCode);
        return text.StartsWith('{') || text.StartsWith('[') ? JsonDocument.Parse(text).RootElement.Clone() : default;
    }

    public void WaitJob(JsonElement started)
    {
        if (!started.TryGetProperty("job", out var job)) return;
        for (int i = 0; i < 2000; i++)
        {
            if (Http.GetFromJsonAsync<JsonElement>($"/api/job/{job.GetString()}").GetAwaiter().GetResult().GetProperty("finished").GetBoolean()) return;
            Thread.Sleep(10);
        }
        throw new TimeoutException("job");
    }

    public void Hash()
    {
        for (int i = 0; i < 2000; i++)
        {
            if (Post("/api/hash/start", new { }).GetProperty("ready").GetBoolean()) return;
            Thread.Sleep(10);
        }
        throw new TimeoutException("hash");
    }

    public List<Photo> Photos => Library.All.ToList();

    public void Dispose()
    {
        Settle();
        Http.Dispose();
        _app.StopAsync().GetAwaiter().GetResult();
        ((IDisposable)_app).Dispose();
        Lib.Dispose(); Data.Dispose(); Out.Dispose();
    }
}

/// <summary>Where one part of the app meets another: duplicates and favourites, albums and scanning, moving and undoing.</summary>
[Collection("FileJobs")] // one file operation at a time in the whole process (FileJobs): run beside each other they refuse each other
public class ConnectionTests
{
    // ------------------------------------------------------------ any series of operations keeps every photo

    [Property(MaxTest = 60)]
    public void No_photo_is_ever_lost(byte[] steps)
    {
        using var s = new TestServer(t =>
        {
            t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 1); t.Photo(@"b\IMG_1 (2).jpg", 1);
            t.Photo(@"a\IMG_2.jpg", 2); t.Photo(@"c\inna.jpg", 2);
            t.Photo(@"a\IMG_3.jpg", 3); t.Photo(@"c\IMG_3.jpg", 4);   // same name and size, another picture
            t.Photo("solo.jpg", 5);
        });
        string? undo = null;
        var log = new List<string>();
        for (int i = 0; i < steps.Length && i < 14; i++)
        {
            int op = steps[i] % 9, arg = steps[i] / 9;
            var all = s.Photos;
            var ids = all.Where((_, k) => ((arg + 1) * 7 + k * 5 + i) % 3 != 0).Select(p => p.Id).ToArray();
            log.Add($"{op}:{string.Join(',', ids)}");
            switch (op)
            {
                case 0: case 1:
                    if (op == 0) s.Hash();
                    var r = s.Post("/api/dups/apply", new { ids, action = "move", mode = op == 0 ? "content" : "name" });
                    if (r.TryGetProperty("undo", out var u) && u.ValueKind == JsonValueKind.String) undo = u.GetString();
                    break;
                case 2: if (undo != null) s.Post("/api/dups/undo", new { token = undo }); break;
                case 3: s.WaitJob(s.Post("/api/transfer", new { ids, dest = s.Out.Path, move = true })); break;
                case 4: s.WaitJob(s.Post("/api/transfer", new { ids, dest = Path.Combine(s.Lib.Path, "a"), move = true })); break;
                case 5: s.WaitJob(s.Post("/api/transfer", new { ids, dest = s.Out.Path, move = false })); break;
                case 6: if (ids.Length > 0) s.Post($"/api/rotate/{ids[0]}?dir=right", new { }); break;
                case 7: s.WaitJob(s.Post("/api/transfer", new { ids, dest = Path.Combine(s.Lib.Path, "a"), move = false })); break;
                case 8: s.Library.StartScan(); break;
            }
            s.Settle();
            var there = TestServer.Files(s.Lib.Path).Concat(TestServer.Files(s.Out.Path)).Select(TestServer.MarkOf).ToHashSet();
            for (int m = 1; m <= 5; m++) Assert.True(there.Contains(m), $"zdjęcie {m} zniknęło po: {string.Join(" | ", log)}");
            Assert.DoesNotContain(-1, there);                         // nothing half written
            Assert.Empty(Directory.GetFiles(s.Lib.Path, "*.tmp", SearchOption.AllDirectories));
            // the list shows files that are there, each once
            Assert.All(s.Photos, p => Assert.True(File.Exists(p.Path), $"na liście brak pliku {p.Path} po: {string.Join(" | ", log)}"));
            Assert.Equal(s.Photos.Count, s.Photos.Select(p => p.Path.ToLowerInvariant()).Distinct().Count());
        }
    }

    // ------------------------------------------------------------ duplicates

    // cameras count from IMG_0001 again: the same name and size do not make two photos the same
    [Theory]
    [InlineData("name")]
    [InlineData(null)]
    public void Same_name_and_size_but_another_picture_is_not_a_copy(string? mode)
    {
        using var s = new TestServer(t => { t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 2); });
        var one = s.Photos.First(p => TestServer.MarkOf(p.Path) == 2);
        var r = s.Post("/api/dups/apply", new { ids = new[] { one.Id }, action = "move", mode });
        Assert.Equal(0, r.GetProperty("done").GetInt32());
        Assert.Equal(1, r.GetProperty("failed").GetArrayLength());
        Assert.True(File.Exists(one.Path));
    }

    [Fact]
    public void A_favourite_stays_a_favourite_when_its_copy_is_cleaned_up()
    {
        using var s = new TestServer(t => { t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1 (2).jpg", 1); });
        var copy = s.Photos.First(p => p.Name.Contains("(2)"));
        s.Post("/api/fav", new { ids = new[] { copy.Id }, on = true });
        s.Post("/api/other", new { ids = new[] { copy.Id }, on = true });
        s.Hash();
        Assert.Equal(1, s.Post("/api/dups/apply", new { ids = new[] { copy.Id }, action = "move", mode = "content" }).GetProperty("done").GetInt32());
        var left = Assert.Single(s.Photos);
        Assert.True(s.Library.IsFavorite(left), "ulubione zniknęło razem z kopią");
        Assert.True(s.Library.IsOther(left), "znak „Inne” zniknął razem z kopią");
    }

    [Fact]
    public void Undo_brings_back_files_and_their_marks()
    {
        using var s = new TestServer(t => { t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 1); });
        var copy = s.Photos.First(p => p.Path.Contains(@"\b\"));
        s.Post("/api/fav", new { ids = new[] { copy.Id }, on = true });
        var r = s.Post("/api/dups/apply", new { ids = new[] { copy.Id }, action = "move", mode = "name" });
        s.Post("/api/dups/undo", new { token = r.GetProperty("undo").GetString() }, HttpStatusCode.OK);
        s.Settle();
        Assert.Equal(2, s.Photos.Count);
        Assert.True(s.Library.IsFavorite(s.Photos.First(p => p.Path.Contains(@"\b\"))));
        Assert.False(Directory.Exists(Path.Combine(s.Lib.Path, "duplicates")));
    }

    // "Według folderów" (1.7.1): the copies of whole folders go at once. The page never sends a whole group, and if it did,
    // the group would stay
    [Fact]
    public void Copies_of_chosen_folders_go_and_come_back_and_a_whole_group_stays()
    {
        using var s = new TestServer(t =>
        {
            t.Photo(@"Photos from 2016\IMG_1.jpg", 1); t.Photo(@"Gruzja\IMG_1.jpg", 1); t.Photo(@"Druk\IMG_1.jpg", 1);
            t.Photo(@"Photos from 2016\IMG_2.jpg", 2); t.Photo(@"Photos from 2017\IMG_2.jpg", 2);
            t.Photo(@"Photos from 2017\IMG_3.jpg", 3); t.Photo(@"Gruzja\inna.jpg", 3);
        });
        s.Hash();
        var before = TestServer.Files(s.Lib.Path).Order().ToList();
        var ids = s.Photos.Where(p => p.Path.Contains("Photos from")).Select(p => p.Id).ToArray();
        var r = s.Post("/api/dups/apply", new { ids, action = "move", mode = "content" });
        Assert.Equal(2, r.GetProperty("done").GetInt32());
        Assert.Equal(2, r.GetProperty("failed").GetArrayLength()); // both copies of IMG_2
        s.Settle();
        Assert.Equal([1, 1, 2, 2, 3], s.Photos.Select(p => TestServer.MarkOf(p.Path)).Order());
        s.Post("/api/dups/undo", new { token = r.GetProperty("undo").GetString() }, HttpStatusCode.OK);
        s.Settle();
        Assert.Equal(before, TestServer.Files(s.Lib.Path).Order());
    }

    // main folder "Z": the copy in "a" stays too (its folder was unticked) and comes first, but the ♥ belongs to the file in "Z"
    [Theory]
    [InlineData("Z", true)]
    [InlineData("z\\", true)]
    [InlineData(null, false)]
    public void The_mark_of_a_copy_goes_to_the_file_in_the_main_folder(string? main, bool toMain)
    {
        using var s = new TestServer(t =>
        {
            t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 1); t.Photo(@"Z\sub\IMG_1.jpg", 1); t.Photo(@"Z 2\IMG_1.jpg", 1);
        });
        s.Hash();
        Photo At(string dir) => s.Photos.First(p => p.Path.EndsWith(@"\" + dir + @"\IMG_1.jpg"));
        s.Library.SetFavorite([At("b")], true);
        var r = s.Post("/api/dups/apply", new { ids = new[] { At("b").Id }, action = "move", mode = "content", keep = main == null ? null : Path.Combine(s.Lib.Path, main) });
        Assert.Equal(1, r.GetProperty("done").GetInt32());
        s.Settle();
        Assert.Equal(toMain, s.Library.IsFavorite(At(@"Z\sub")));
        if (toMain) { Assert.False(s.Library.IsFavorite(At("a"))); Assert.False(s.Library.IsFavorite(At("Z 2"))); }
    }

    [Fact]
    public void Only_the_newest_move_of_copies_can_be_undone_and_only_once()
    {
        using var s = new TestServer(t =>
        {
            t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 1);
            t.Photo(@"a\IMG_2.jpg", 2); t.Photo(@"b\IMG_2.jpg", 2);
        });
        string? Move(string name) => s.Post("/api/dups/apply", new
        {
            ids = new[] { s.Photos.First(p => p.Path.EndsWith(@"\b\" + name)).Id }, action = "move", mode = "name",
        }).GetProperty("undo").GetString();
        var first = Move("IMG_1.jpg");
        var second = Move("IMG_2.jpg");
        s.Post("/api/dups/undo", new { token = first }, HttpStatusCode.Conflict);
        s.Post("/api/dups/undo", new { token = second }, HttpStatusCode.OK);
        s.Settle();
        s.Post("/api/dups/undo", new { token = second }, HttpStatusCode.Conflict);
        Assert.Equal(3, s.Photos.Count); // IMG_1 from "b" stays in "duplicates"
    }

    // copies were moved aside while "Wakacje" was the library folder; then the user adds the folder above it instead
    [Fact]
    public void Copies_moved_aside_stay_aside_when_the_parent_folder_is_added()
    {
        using var s = new TestServer(t => { t.Photo(@"Wakacje\a\IMG_1.jpg", 1); t.Photo(@"Wakacje\b\IMG_1.jpg", 1); });
        s.SetRoots(Path.Combine(s.Lib.Path, "Wakacje"));
        s.Post("/api/dups/apply", new { ids = new[] { s.Photos[1].Id }, action = "move", mode = "name" });
        Assert.Single(s.Photos);
        s.SetRoots(s.Lib.Path);
        Assert.Single(s.Photos);
    }

    // ------------------------------------------------------------ albums

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void Album_copies_never_show_as_duplicates(int depth)
    {
        using var s = new TestServer(t => t.Photo("IMG_1.jpg", 1));
        var parent = s.Lib.Sub([.. Enumerable.Range(0, depth).Select(i => "p" + i)]);
        TestFiles.OldCopies(parent, "Lato", s.Photos[0].Path);
        s.Library.StartScan();
        s.Settle();
        Assert.Single(s.Photos);
    }

    // ------------------------------------------------------------ rotating

    [Fact]
    public void Rotated_photo_is_shown_rotated_and_its_copy_is_no_longer_a_copy()
    {
        using var s = new TestServer(t => { t.Photo(@"a\IMG_1.jpg", 1); t.Photo(@"b\IMG_1.jpg", 1); });
        s.Hash();
        var p = s.Photos[0];
        var before = s.Http.GetByteArrayAsync($"/api/thumb/{p.Id}").GetAwaiter().GetResult();
        s.Post($"/api/rotate/{p.Id}?dir=right", new { }, HttpStatusCode.OK);
        var after = s.Http.GetByteArrayAsync($"/api/thumb/{p.Id}").GetAwaiter().GetResult();
        Assert.False(before.SequenceEqual(after));
        var r = s.Post("/api/dups/apply", new { ids = new[] { p.Id }, action = "move", mode = "content" });
        Assert.Equal(0, r.GetProperty("done").GetInt32());
    }

    // ------------------------------------------------------------ requests that make no sense

    public static TheoryData<string> Bodies => new() { "", "null", "{}", "[]", "{\"ids\":null}", "{\"ids\":[-1,0,2147483647]}", "{\"ids\":\"x\"}",
        "{\"dest\":\"?*<>\",\"ids\":[0]}", "{\"name\":\"..\\\\..\",\"parent\":\"Z:\\\\nope\",\"ids\":[0]}", "{\"roots\":[null,\"\",\"\\u0000\"]}", "{\"view\":5,\"name\":\"x\"}" };

    [Theory]
    [MemberData(nameof(Bodies))]
    public void Bad_requests_are_refused_and_change_nothing(string body)
    {
        using var s = new TestServer(t => t.Photo("IMG_1.jpg", 1));
        string[] posts = ["/api/fav", "/api/other", "/api/screenshot", "/api/trash", "/api/copypaths", "/api/dups/apply", "/api/dups/undo", "/api/transfer",
            "/api/openfolder", "/api/picked", "/api/picked/add", "/api/picked/remove", "/api/picked/forget", "/api/picked/rename", "/api/picked/delete", "/api/picked/undo", "/api/rotate/99", "/api/rotate/-1", "/api/job/x/cancel", "/api/clientlog"];
        if (!body.Contains("[-1,0")) posts = [.. posts, "/api/roots"];
        var bad = new List<string>();
        foreach (var path in posts)
        {
            // photo 0 is real: only operations that would act on it as asked are left out
            if (body.Contains("0") && path is "/api/trash" or "/api/dups/apply") continue;
            var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.Add(Api.ClientHeader, "1");
            using var r = s.Http.SendAsync(req).GetAwaiter().GetResult();
            if ((int)r.StatusCode >= 500) bad.Add($"{path} → {(int)r.StatusCode}");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.Equal(1, TestServer.MarkOf(Path.Combine(s.Lib.Path, "IMG_1.jpg")));
    }

    [Fact]
    public void Odd_addresses_never_break_the_server()
    {
        using var s = new TestServer(t => t.Photo("IMG_1.jpg", 1));
        string[] gets = ["/api/thumb/99", "/api/thumb/-1", "/api/bigthumb/99", "/api/view/99", "/api/full/99", "/api/motion/0", "/api/slowmo/0", "/api/job/x",
            "/api/browse?path=%3F%2A", "/api/browse?path=Z%3A%5Cnope" , "/api/browse/count?path=%00", "/api/fthumb?path=Z%3A%5Cx.jpg",
            "/api/ai/search?q=", "/api/similar", "/api/hash", "/api/players", "/api/state", "/api/picked", "/api/picked/missing?id=%00", "/api/whatsnew", "/nope.js", "/..%2f..%2fx"];
        var bad = gets.Select(g => (g, code: (int)s.Http.GetAsync(g).GetAwaiter().GetResult().StatusCode)).Where(x => x.code >= 500).ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }
}

/// <summary>Empty and damaged files in the library (NoPreview.cs): found, still counted, never taken for copies.</summary>
[Collection("FileJobs")]
public class NoPreviewTests
{
    static void Put(TestServer s, string name, byte[] content)
    {
        var path = Path.Combine(s.Lib.Path, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    static List<string> Found(TestServer s)
    {
        for (int i = 0; i < 2000; i++)
        {
            var st = s.Post("/api/nopreview/start", new { });
            if (st.GetProperty("ready").GetBoolean())
                return st.GetProperty("ids").EnumerateArray().Select(e => s.Library.Get(e.GetInt32())!.Name).Order(StringComparer.Ordinal).ToList();
            Thread.Sleep(10);
        }
        throw new TimeoutException("nopreview");
    }

    [Fact]
    public void Empty_and_damaged_files_are_found_and_stay_in_the_library()
    {
        using var s = new TestServer(t =>
        {
            t.Photo("dobre.jpg", 1);
            Put(t, "puste.jpg", []);
            Put(t, "pusty.mp4", []);
            Put(t, "uszkodzone.jpg", Encoding.UTF8.GetBytes("to nie jest zdjęcie"));
        });
        Assert.Equal(["puste.jpg", "pusty.mp4", "uszkodzone.jpg"], Found(s));
        Assert.Equal(4, s.Photos.Count);
    }

    [Fact]
    public void A_file_put_right_is_no_longer_reported()
    {
        using var s = new TestServer(t => Put(t, "a.jpg", Encoding.UTF8.GetBytes("to nie jest zdjęcie")));
        Assert.Equal(["a.jpg"], Found(s));
        s.Photo("a.jpg", 7);
        s.SetRoots(s.Lib.Path);
        Assert.Empty(Found(s));
    }

    [Fact]
    public void A_damaged_file_held_by_another_program_is_not_called_damaged()
    {
        using var s = new TestServer(t => Put(t, "a.jpg", Encoding.UTF8.GetBytes("to nie jest zdjęcie")));
        using var held = new FileStream(Path.Combine(s.Lib.Path, "a.jpg"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Empty(Found(s));
    }

    [Theory, InlineData("content"), InlineData("name")]
    public void Empty_files_are_not_copies_of_each_other(string mode)
    {
        using var s = new TestServer(t => { Put(t, @"a\puste.jpg", []); Put(t, @"b\puste.jpg", []); t.Photo(@"a\x.jpg", 1); t.Photo(@"b\x.jpg", 1); });
        s.Hash();
        Assert.Equal(["x.jpg", "x.jpg"], s.Library.ContentGroups().SelectMany(g => g).Select(p => p.Name));
        var group = s.Library.GroupLookup(mode);
        foreach (var p in s.Photos) Assert.Equal(p.Name == "x.jpg" ? 2 : 1, group(p).Count);
    }
}

/// <summary>Damaged and hostile files given to the app's own readers: no crash, no endless loop, no huge memory use.</summary>
public class DamagedFileTests
{
    static readonly string Media = Path.Combine(Path.GetDirectoryName(TempDir.Root)!, "..", "tests", "Fototeka.WindowTest", "media");

    static void ReadEverything(string path)
    {
        long size = new FileInfo(path).Length;
        Library.ReadMeta(path, size, 1);
        Library.ReadVideoMeta(path, size, 1);
        Library.Mp4Location(path);
        Motion.LooksLikeMotionPhoto(path);
        SlowMotion.HasStretchedSound(path);
        HeifThumb.Extract(path, 0);
        try { Motion.FindMp4(File.ReadAllBytes(path)); } catch (IndexOutOfRangeException) { throw new Xunit.Sdk.XunitException("FindMp4 poza końcem pliku"); }
    }

    static void InTime(Action a, string what)
    {
        Exception? ex = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { ex = e; } }) { IsBackground = true };
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(20)), $"{what}: czytanie nie kończy się");
        Assert.True(ex == null, $"{what}: {ex}");
    }

    [Property(MaxTest = 400)]
    public void Damaged_media_is_read_without_errors(byte pick, int[] places, byte[] values, ushort cut)
    {
        using var t = new TempDir();
        string[] seeds = ["a00.jpg", "p02-h264.mp4", "p06-hevc-rot.mp4", "s01-slow.mp4"];
        var name = seeds[pick % seeds.Length];
        var b = File.ReadAllBytes(Path.Combine(Media, name));
        // the headers are at both ends: half of the changes go there
        for (int i = 0; i < places.Length && values.Length > 0; i++)
        {
            int at = (int)(Math.Abs((long)places[i] * 7919) % (i % 2 == 0 ? Math.Min(2048, b.Length) : b.Length));
            b[i % 4 == 3 ? b.Length - 1 - at : at] = values[i % values.Length];
        }
        if (cut % 3 == 0) b = b[..Math.Max(1, b.Length - cut % b.Length)];
        var path = Path.Combine(t.Path, "x" + Path.GetExtension(name));
        File.WriteAllBytes(path, b);
        InTime(() => ReadEverything(path), name);
    }

    static byte[] Be64(ulong v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); return b; }

    // a 64-bit box size just below the largest number: position + size wraps round and the reader goes back for ever
    [Fact]
    public void Box_with_a_huge_size_does_not_hang_the_heic_reader()
    {
        using var t = new TempDir();
        var first = TestFiles.Box("free", new byte[8]);                                      // children start at 4: this one at 4..20
        byte[] huge = [0, 0, 0, 1, .. "free"u8, .. Be64((ulong)long.MaxValue - 15)];         // next position: 20 - 16 = 4 again
        byte[] meta = [0, 0, 0, 0, .. first, .. huge, .. new byte[16]];
        var path = Path.Combine(t.Path, "x.heic");
        File.WriteAllBytes(path, [.. TestFiles.Box("ftyp", "heic\0\0\0\0heic"u8.ToArray()), .. TestFiles.Box("meta", meta)]);
        InTime(() => HeifThumb.Extract(path, 0), "heic");
    }

    [Fact]
    public void Box_with_a_huge_size_does_not_break_the_motion_photo_reader()
    {
        byte[] huge = [0, 0, 0, 1, .. "free"u8, .. Be64((ulong)long.MaxValue - 15), .. new byte[32]];
        byte[] b = [.. new byte[2048], .. TestFiles.Box("ftyp", "mp42\0\0\0\0mp42"u8.ToArray()), .. huge];
        InTime(() => Assert.Null(Motion.FindMp4(b)), "motion");
    }
}
