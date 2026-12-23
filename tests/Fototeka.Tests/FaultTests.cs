using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Fototeka.Tests;

/// <summary>Things going wrong at random moments: a cable pulled out in the middle of a copy, a damaged read, a settings
/// file held or cut short. Whatever happens, nothing the user has may be lost.</summary>
public class FaultTests
{
    /// <summary>A phone whose connection fails as told: one instruction per read.</summary>
    sealed class BadPhone(Dictionary<string, byte[]> files, Queue<int> faults, CancellationTokenSource cts) : IMediaSource
    {
        static int _damage;                              // never damaged twice in the same way
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) =>
            files.OrderBy(f => f.Key).Select((f, i) => new SourceFile(f.Key, Path.GetFileName(f.Key), f.Value.Length, new DateTime(2024, 1 + i % 3, 1), f.Key)).ToList();

        public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
        {
            var b = files[file.Handle];
            switch (faults.Count > 0 ? faults.Dequeue() % 8 : 0)
            {
                case 1: throw new IOException("odłączony");
                case 2: File.WriteAllBytes(destPath, b[..(b.Length / 2)]); throw new IOException("odłączony w połowie");
                case 3: File.WriteAllBytes(destPath, b[..(b.Length / 2)]); return;               // short, without an error
                case 4: var c = (byte[])b.Clone(); int d = _damage++; c[d % c.Length] ^= (byte)(1 + d % 255); File.WriteAllBytes(destPath, c); return; // damaged, right length
                case 5: File.WriteAllBytes(destPath, b[..(b.Length / 2)]); cts.Cancel(); throw new OperationCanceledException();
            }
            File.WriteAllBytes(destPath, b);
        }

        public void Delete(SourceFile file) => files.Remove(file.Handle);
    }

    [Property(MaxTest = 150)]
    public void Moving_from_a_phone_with_a_bad_cable_loses_nothing(byte[] faults, byte setup)
    {
        using var dest = new TempDir();
        // the same name in two folders, the same photo twice, the same name and size with other bytes
        var all = new Dictionary<string, byte[]>
        {
            [@"DCIM\100\IMG_1.jpg"] = Encoding.ASCII.GetBytes("zdjęcie-A"), [@"DCIM\101\IMG_1.jpg"] = Encoding.ASCII.GetBytes("zdjęcie-B"),
            [@"DCIM\100\IMG_2.jpg"] = Encoding.ASCII.GetBytes("zdjęcie-C"), [@"DCIM\101\IMG_2.jpg"] = Encoding.ASCII.GetBytes("zdjęcie-C"),
            [@"DCIM\100\film.mp4"] = Encoding.ASCII.GetBytes("film-długi-D"),
        };
        var phone = new Dictionary<string, byte[]>(all);
        var cfg = new BackupConfig { Dest = dest.Path, Mode = setup % 4 == 0 ? BackupMode.Copy : BackupMode.Move, Layout = (setup / 4 % 3) switch { 0 => BackupLayout.Flat, 1 => BackupLayout.Month, _ => BackupLayout.Device } };
        var index = new Dictionary<string, string>();
        var left = new Queue<int>(faults.Select(b => (int)b));
        bool copy = cfg.Mode == BackupMode.Copy, damaged = faults.Any(b => b % 8 == 4);

        List<string> Saved() => Directory.EnumerateFiles(dest.Path, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Backup.TempFolder)).Select(f => Encoding.ASCII.GetString(File.ReadAllBytes(f))).ToList();

        for (int run = 0; run < 4; run++)
        {
            if (run == 3) left.Clear();                  // the last time the cable is good
            using var cts = new CancellationTokenSource();
            try { Backup.Run(new BadPhone(phone, left, cts), cfg, index, () => { }, new BackupProgress(), cts.Token); }
            catch (IOException) { }
            var saved = Saved();
            foreach (var (name, bytes) in all)
                Assert.True(phone.ContainsKey(name) || saved.Contains(Encoding.ASCII.GetString(bytes)), $"{name} zniknął z telefonu i nie ma go w kopii (próba {run})");
            if (copy) Assert.Equal(all.Count, phone.Count);
            Assert.False(Directory.Exists(Path.Combine(dest.Path, Backup.TempFolder)) && Directory.EnumerateFiles(Path.Combine(dest.Path, Backup.TempFolder)).Any(), "został plik tymczasowy");
        }
        if (copy && damaged) return;                     // a read damaged without an error can only be noticed when moving
        var end = Saved();
        foreach (var b in all.Values.Select(Encoding.ASCII.GetString).Distinct()) Assert.Contains(b, end);
        if (!copy) Assert.Empty(phone);
    }

    // ------------------------------------------------------------ the user's own lists (favourites, folders, albums)

    [Property(MaxTest = 60)]
    public void Favourites_survive_locked_and_damaged_files(byte[] steps)
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "f.json");
        var store = JsonStore.PathSet(file);
        var expected = new HashSet<string>();
        FileStream? held = null;
        try
        {
            for (int i = 0; i < steps.Length && i < 12; i++)
                switch (steps[i] % 6)
                {
                    case 0: case 1: { var p = $"C:\\x\\{i}.jpg"; store.Update(s => s.Add(p)); expected.Add(p); break; }
                    case 2: if (held == null && File.Exists(file)) held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); break;
                    case 3: held?.Dispose(); held = null; store.TryReload(); break;
                    case 4: // the program is started again
                        held?.Dispose(); held = null;
                        store.TryReload(); store.Update(_ => true);
                        store = JsonStore.PathSet(file);
                        break;
                    case 5: // a power cut left rubbish in the file
                        if (held != null || !File.Exists(file)) break;
                        store.Update(_ => true);
                        File.WriteAllText(file, steps[i] % 2 == 0 ? "" : "[\"C:\\\\x");
                        store = JsonStore.PathSet(file);
                        break;
                }
        }
        finally { held?.Dispose(); }
        store.TryReload();
        store.Update(_ => true);
        Assert.Equal(expected.Order(), JsonStore.PathSet(file).Read(s => s.Order().ToList()));
    }

    // ------------------------------------------------------------ rotating

    [Property(MaxTest = 60)]
    public void Any_turns_add_up(byte start, bool[] turns, bool bigEndian, bool tagged)
    {
        using var t = new TempDir();
        var path = TestFiles.Jpeg(Path.Combine(t.Path, "x.jpg"), 64, 32, new DateTime(2020, 5, 5));
        int or = 1;
        if (tagged) TestFiles.WithOrientationTag(path, or = start % 8 + 1, bigEndian);
        var time = File.GetLastWriteTimeUtc(path);
        int expect = or;
        foreach (var right in turns.Take(8))
        {
            expect = Rotate.Compose(expect, right);
            Assert.Equal(Rotate.Result.Done, Rotate.Apply(path, Library.ReadMeta(path, 1, 1).Or, right, false));
        }
        var m = Library.ReadMeta(path, 1, 1);
        Assert.Equal(expect, m.Or);
        Assert.StartsWith("2020-05-05", m.Taken);
        Assert.Equal(turns.Take(8).Count() % 2 == 0 == or is < 5 ? (64, 32) : (32, 64), (m.Shown.W, m.Shown.H));
    }

    // ------------------------------------------------------------ the device window's requests

    sealed class One(DeviceInfo dev) : IDeviceProvider
    {
        public List<DeviceInfo> List() => [dev];
        public IMediaSource Open(DeviceInfo device, bool forMove) => new DriveSource(device.Id == dev.Id ? dev.Root! : "");
    }

    [Fact]
    public async Task Device_window_whole_way_and_bad_requests()
    {
        using var card = new TempDir();
        using var data = new TempDir();
        using var dest = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_A.jpg"), taken: new DateTime(2023, 6, 7));
        var library = new Library(data.Path);
        using var mgr = new DeviceManager(data.Path, new One(new DeviceInfo("drive:T", "Karta", "drive", card.Path, "X:")), library);
        mgr.Poll();
        await using var app = Program.BuildServer(library, () => null, port: 0, devices: mgr);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };
        async Task<HttpResponseMessage> Post(string p, string body)
        {
            var q = new HttpRequestMessage(HttpMethod.Post, "/api/devices/" + p) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            q.Headers.Add(Api.ClientHeader, "1");
            return await http.SendAsync(q);
        }
        // nonsense first: refused with a reason, never an error of the server
        foreach (var p in new[] { "config", "run", "sort", "cancel", "space", "forget", "opendest" })
            foreach (var b in new[] { "{}", "null", "{\"id\":\"nie ma\"}", "{\"id\":\"drive:T\",\"mode\":\"x\",\"layout\":\"y\",\"scope\":\"z\",\"dest\":\"?:\\\\\"}" })
            {
                if (p == "run" && b.Contains("drive:T") || p == "forget" && b.Contains("drive:T")) continue;
                var code = (int)(await Post(p, b)).StatusCode;
                Assert.True(code < 500, $"{p} {b} → {code}");
            }
        foreach (var days in new[] { "0", "-5", "99999" }) Assert.Equal(HttpStatusCode.BadRequest, (await Post("reminder", $"{{\"enabled\":false,\"days\":{days}}}")).StatusCode);

        var d = JsonSerializer.Serialize(dest.Path);
        Assert.Equal(HttpStatusCode.OK, (await Post("config", $"{{\"id\":\"drive:T\",\"mode\":\"copy\",\"scope\":\"dcim\",\"layout\":\"flat\",\"addToLibrary\":true,\"dest\":{d}}}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post("run", "{\"id\":\"drive:T\"}")).StatusCode);
        Assert.Equal("done", mgr.Wait("drive:T", TimeSpan.FromSeconds(30))!.Phase);
        Assert.True(File.Exists(photo));
        Assert.True(File.Exists(Path.Combine(dest.Path, "IMG_A.jpg")));
        for (int i = 0; i < 500 && (library.Scanning || !library.All.Any()); i++) await Task.Delay(20);
        Assert.Single(library.All);
        library.SetFavorite(library.All, true);

        // sorted into months: the photo, its favourite and the backup's memory all follow
        Assert.Equal(HttpStatusCode.OK, (await Post("sort", "{\"id\":\"drive:T\"}")).StatusCode);
        Assert.Equal("done", mgr.Wait("drive:T", TimeSpan.FromSeconds(30))!.Phase);
        for (int i = 0; i < 100; i++) { await Task.Delay(20); if (!library.Scanning && library.All.All(x => x.Path.Contains("2023-06"))) break; }
        var moved = Assert.Single(library.All);
        Assert.Equal(Path.Combine(dest.Path, "2023", "2023-06", "IMG_A.jpg"), moved.Path);
        Assert.True(library.IsFavorite(moved));
        Assert.Equal(HttpStatusCode.OK, (await Post("run", "{\"id\":\"drive:T\"}")).StatusCode);
        Assert.Equal(0, mgr.Wait("drive:T", TimeSpan.FromSeconds(30))!.Copied);
        Assert.Single(Directory.GetFiles(dest.Path, "IMG_A*", SearchOption.AllDirectories));
        for (int i = 0; i < 500 && library.Scanning; i++) await Task.Delay(20);
        await app.StopAsync();
    }
}
