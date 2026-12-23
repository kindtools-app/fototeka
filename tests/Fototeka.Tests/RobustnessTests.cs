using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Fototeka.Tests;

/// <summary>Bugs found in the review of 1.5.6: files held by another program or damaged by a power cut, copies that are
/// gone, one file seen under two paths, photos sorted by their file date.</summary>
[Collection("FileJobs")] // one file operation at a time in the whole process (FileJobs): run beside each other they refuse each other
public class RobustnessTests
{
    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning);
    }

    // the folder list is locked at start; the user, seeing an empty library, adds a folder
    [Fact]
    public void Folder_list_locked_at_start_survives_adding_a_folder()
    {
        using var data = new TempDir();
        using var one = new TempDir();
        using var two = new TempDir();
        using var three = new TempDir();
        var file = Path.Combine(data.Path, "settings.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new { roots = new[] { one.Path, two.Path } }));
        Library lib;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) lib = new Library(data.Path);
        Assert.Empty(lib.Roots);
        lib.SetRoots([three.Path]); // what POST /api/roots does
        WaitScan(lib);
        var again = new Library(data.Path);
        Assert.Contains(one.Path, again.Roots);
        Assert.Contains(two.Path, again.Roots);
        Assert.Contains(three.Path, again.Roots);
    }

    // favourites chosen while the file was locked are lost when it can be read again
    [Fact]
    public void Favourites_chosen_while_locked_are_saved_later()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "favorites.json");
        File.WriteAllText(file, "[\"C:\\\\x\\\\a.jpg\"]");
        Photo P(string p) => new(0, p, Path.GetFileName(p), @"C:\x", false, new Meta(1, 1, null, null, null, "Canon", 1, 0, 0));
        Library lib;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lib = new Library(data.Path);
            lib.SetFavorite([P(@"C:\x\b.jpg")], true);
        }
        lib.SetFavorite([P(@"C:\x\c.jpg")], true);
        var saved = File.ReadAllText(file);
        Assert.Contains("a.jpg", saved);
        Assert.Contains("c.jpg", saved);
        Assert.Contains("b.jpg", saved);
    }

    // the backup folder was deleted (or its disk replaced): the next backup must copy again, not report success
    [Fact]
    public void Backup_after_its_folder_is_gone_copies_again()
    {
        using var card = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_A.jpg"), shade: 10);
        using var parent = new TempDir();
        var cfg = new BackupConfig { Dest = Path.Combine(parent.Path, "Kopie"), Layout = BackupLayout.Flat };
        var index = new Dictionary<string, string>();
        Backup.Run(new DriveSource(card.Path), cfg, index, () => { }, new BackupProgress(), CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(cfg.Dest, "IMG_A.jpg")));
        Directory.Delete(cfg.Dest, true);
        var prog = new BackupProgress();
        Backup.Run(new DriveSource(card.Path), cfg, index, () => { }, prog, CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(cfg.Dest, "IMG_A.jpg")), $"phase {prog.Phase}, copied {prog.Copied}, skipped {prog.Skipped}");
    }

    // the list of backed-up files is held by another program for a moment: it must not be replaced
    [Fact]
    public async Task Locked_backup_index_is_not_replaced()
    {
        using var card = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_A.jpg"), shade: 10);
        using var dest = new TempDir();
        using var data = new TempDir();
        var dev = new DeviceInfo("drive:card", "Karta", DeviceInfo.Drive, card.Path, "X:");
        var provider = new One(dev);
        using var mgr = new DeviceManager(data.Path, provider, null);
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, BackupMode.Copy, dest.Path, BackupScope.Dcim, BackupLayout.Flat, false)));
        Assert.Null(mgr.StartJob(dev.Id));
        Assert.Equal(1, mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!.Copied);
        // the user renames the copy; the index still knows it by the device's file
        File.Move(Path.Combine(dest.Path, "IMG_A.jpg"), Path.Combine(dest.Path, "Wakacje.jpg"));
        var index = Directory.GetFiles(Path.Combine(data.Path, "backup-index")).Single();
        BackupProgress prog;
        var hold = new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(() => { Thread.Sleep(300); hold.Dispose(); });
        Assert.Null(mgr.StartJob(dev.Id));
        prog = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!;
        await release;
        Assert.Equal((0, 1), (prog.Copied, Directory.GetFiles(dest.Path, "*.jpg").Length));
    }

    sealed class One(DeviceInfo d) : IDeviceProvider
    {
        public List<DeviceInfo> List() => [d];
        public IMediaSource Open(DeviceInfo device, bool forMove) => new DriveSource(device.Root);
    }

    // a photo without an EXIF date is sorted by its file date: turning it must not move it to today
    [Theory]
    [InlineData("jpg-tag")]
    [InlineData("jpg-noexif")]
    [InlineData("png")]
    public void Rotation_keeps_the_place_on_the_timeline(string kind)
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var f = Path.Combine(dir.Path, kind == "png" ? "p.png" : "p.jpg");
        if (kind == "jpg-tag") TestFiles.WithOrientationTag(TestFiles.Jpeg(f));
        else
        {
            var src = System.Windows.Media.Imaging.BitmapSource.Create(64, 32, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, new byte[64 * 32 * 3], 64 * 3);
            System.Windows.Media.Imaging.BitmapEncoder enc = kind == "png" ? new System.Windows.Media.Imaging.PngBitmapEncoder() : new System.Windows.Media.Imaging.JpegBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
            using var fs = File.Create(f);
            enc.Save(fs);
        }
        File.SetLastWriteTime(f, new DateTime(2019, 7, 6, 12, 0, 0));
        var lib = new Library(data.Path);
        lib.SetRoots([dir.Path]);
        WaitScan(lib);
        var p = Assert.Single(lib.All);
        Assert.StartsWith("2019-07-06", p.Time);
        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, p.M.Or, true, false));
        var after = lib.Refresh(p.Id)!;
        Assert.NotEqual(Library.CacheKey(p), Library.CacheKey(after)); // a new thumbnail is needed
        Assert.StartsWith("2019-07-06", after.Time);
    }

    // the same folder reached by two paths (a junction): "duplicates" must not remove the only file
    [Fact]
    public async Task The_same_file_seen_twice_is_not_a_duplicate()
    {
        using var dir = new TempDir();
        using var data = new TempDir();
        var real = TestFiles.Jpeg(Path.Combine(dir.Sub("Zdjecia"), "IMG_1.jpg"));
        var link = Path.Combine(dir.Path, "Skrot");
        using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(real)}\"") { CreateNoWindow = true, UseShellExecute = false })!) mk.WaitForExit();
        Assert.True(File.Exists(Path.Combine(link, "IMG_1.jpg")));
        try
        {
            var lib = new Library(data.Path);
            lib.SetRoots([dir.Path]);
            WaitScan(lib);
            lib.StartHashing();
            for (int i = 0; i < 3000 && lib.Hashing; i++) await Task.Delay(20);
            Assert.False(lib.Hashing);
            var groups = lib.ContentGroups().ToList();
            await using var app = Program.BuildServer(lib, () => null, port: 0);
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };
            Assert.Single(groups);
            {
                var req = new HttpRequestMessage(HttpMethod.Post, "/api/dups/apply") { Content = JsonContent.Create(new { ids = new[] { groups[0][1].Id }, action = "move", mode = "content" }) };
                req.Headers.Add(Api.ClientHeader, "1");
                await http.SendAsync(req);
            }
            await app.StopAsync();
            Assert.True(File.Exists(real), $"items {lib.All.Count()}, groups {groups.Count}: the only file left its folder");
        }
        finally { Directory.Delete(link); } // removes the junction only
    }

    static void Junction(string link, string target)
    {
        using var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        mk.WaitForExit();
        Assert.True(Directory.Exists(link));
    }

    // the only file seen under two paths, and beside it another photo with the same name and size: the second path must
    // not pass for the copy that stays
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_same_file_seen_twice_beside_another_photo_of_that_name_stays(bool hashed)
    {
        using var s = new TestServer(t => { t.Photo(@"Zdjecia\IMG_1.jpg", 1); t.Photo(@"Inne\IMG_1.jpg", 2); });
        var link = Path.Combine(s.Lib.Path, "Skrot");
        Junction(link, Path.Combine(s.Lib.Path, "Zdjecia"));
        try
        {
            s.Library.StartScan();
            s.Settle();
            if (hashed) s.Hash();
            Assert.Equal(3, s.Photos.Count);
            foreach (var action in new[] { "move", "trash" })
            {
                var r = s.Post("/api/dups/apply", new { ids = new[] { s.Photos.First(p => p.Path.Contains(@"\Zdjecia\")).Id }, action, mode = "name" });
                Assert.Equal(0, r.GetProperty("done").GetInt32());
                Assert.True(File.Exists(Path.Combine(s.Lib.Path, "Zdjecia", "IMG_1.jpg")), $"{action}: the only file left its folder");
            }
        }
        finally { Directory.Delete(link); }
    }

    // a real copy is left too: the file may go, and ♥ goes to that copy, not to the second path of the file that went
    [Fact]
    public void Favourite_goes_to_the_copy_that_really_stays()
    {
        using var s = new TestServer(t => { t.Photo(@"Zdjecia\IMG_1.jpg", 1); t.Photo(@"zKopia\IMG_1.jpg", 1); });
        var link = Path.Combine(s.Lib.Path, "Skrot");
        Junction(link, Path.Combine(s.Lib.Path, "Zdjecia"));
        try
        {
            s.Library.StartScan();
            s.Settle();
            s.Hash();
            var gone = s.Photos.First(p => p.Path.Contains(@"\Zdjecia\"));
            s.Library.SetFavorite([gone], true);
            Assert.Equal(1, s.Post("/api/dups/apply", new { ids = new[] { gone.Id }, action = "move", mode = "content" }).GetProperty("done").GetInt32());
            Assert.True(s.Library.IsFavorite(s.Photos.First(p => p.Path.Contains(@"\zKopia\"))));
        }
        finally { Directory.Delete(link); }
    }

    // damaged settings.json: how many starts in a row begin with no folders
    [Fact]
    public void Damaged_folder_list_does_not_empty_every_next_start()
    {
        using var data = new TempDir();
        using var one = new TempDir();
        var file = Path.Combine(data.Path, "settings.json");
        var first = new Library(data.Path);
        first.SetRoots([one.Path]);
        WaitScan(first);
        File.WriteAllBytes(file, new byte[File.ReadAllBytes(file).Length]); // zeros: what a power cut leaves of an unflushed file
        Assert.Contains(one.Path, new Library(data.Path).Roots);
    }

    // updates.json locked at start: the user's "don't check" must hold and not be overwritten
    [Fact]
    public void Locked_update_settings_do_not_turn_checking_on()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "updates.json");
        File.WriteAllText(file, "{\"CheckForUpdates\":false}");
        AppUpdates u;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            u = new AppUpdates(data.Path, enabled: true, new Version(1, 5, 6), fetch: _ => Task.FromResult<string?>(null));
        using (u) Assert.False(u.CheckForUpdates);
    }

    [Fact]
    public void Programs_of_Windows_are_started_by_their_full_path()
    {
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), Shell.WindowsProgram("schtasks.exe"), ignoreCase: true);
        Assert.True(File.Exists(Shell.WindowsProgram("schtasks.exe")));
        Assert.True(File.Exists(Shell.WindowsProgram("explorer.exe")));
    }

    static Photo P(string p) => new(0, p, Path.GetFileName(p), Path.GetDirectoryName(p)!, false, new Meta(1, 1, null, null, null, "Canon", 1, 0, 0));

    static bool Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) Thread.Sleep(20);
        return done();
    }

    // nobody clicks anything: the folders and favourites come back by themselves when the file is free again
    [Fact]
    public void Lists_held_at_start_appear_without_a_restart()
    {
        using var data = new TempDir();
        using var photos = new TempDir();
        var photo = TestFiles.Jpeg(Path.Combine(photos.Path, "a.jpg"));
        var settings = Path.Combine(data.Path, "settings.json");
        var favs = Path.Combine(data.Path, "favorites.json");
        File.WriteAllText(settings, JsonSerializer.Serialize(new { roots = new[] { photos.Path } }));
        File.WriteAllText(favs, JsonSerializer.Serialize(new[] { photo }));
        Library lib;
        long gen;
        using (new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(favs, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lib = new Library(data.Path);
            gen = lib.Gen;
            Assert.Equal(["favorites.json", "settings.json"], lib.Unread.Order());
            Assert.False(lib.UnreadDamaged); // only held: worth waiting for
        }
        Assert.True(Until(() => lib.Unread.Count == 0));
        Assert.Equal([photos.Path], lib.Roots);
        Assert.NotEqual(gen, lib.Gen);
        WaitScan(lib);
        Assert.True(lib.IsFavorite(Assert.Single(lib.All)));
    }

    // changed while another program held the file: after it is free the change is on the disk too, not only on the screen
    [Fact]
    public void A_change_made_while_the_file_was_held_is_saved_afterwards()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "favorites.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { @"C:\a.jpg" }));
        JsonStore<HashSet<string>> store;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store = JsonStore.PathSet(file);
            store.Update(s => s.Add(@"C:\b.jpg"));
        }
        Assert.True(store.TryReload());
        Assert.Equal([@"C:\a.jpg", @"C:\b.jpg"], JsonStore.PathSet(file).Read(s => s.Order().ToArray()));
    }

    // the same damaged settings are kept aside once, not again at every start
    [Fact]
    public void A_damaged_settings_file_is_kept_aside_once()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "settings.json");
        File.WriteAllText(file, "{ połowa");
        var first = FileOps.KeepBadCopy(file);
        Assert.Equal(first, FileOps.KeepBadCopy(file));
        Assert.Equal(first, Assert.Single(Directory.GetFiles(data.Path, "settings.json.bad-*")));
        File.WriteAllText(file, "{ inna połowa");
        File.Move(first!, first + "x"); // made in the same second: the name must be free
        Assert.NotEqual(first + "x", FileOps.KeepBadCopy(file));
        Assert.Equal(2, Directory.GetFiles(data.Path, "settings.json.bad-*").Length);
    }

    [Fact]
    public void The_page_only_adds_and_removes_what_the_user_changed()
    {
        using var data = new TempDir();
        using var a = new TempDir();
        using var b = new TempDir();
        using var c = new TempDir();
        using var backup = new TempDir();
        var lib = new Library(data.Path);
        lib.SetRoots([a.Path, b.Path, backup.Path]);
        WaitScan(lib);
        lib.SetRoots([a.Path, c.Path], known: [a.Path, b.Path]); // the page did not know yet about the backup's folder
        WaitScan(lib);
        Assert.Equal(new[] { a.Path, backup.Path, c.Path }.Order(), lib.Roots.Order());
        lib.SetRoots([c.Path], known: lib.Roots);
        WaitScan(lib);
        Assert.Equal([c.Path], new Library(data.Path).Roots);
    }

    [Fact]
    public void Damaged_or_emptied_favourites_come_back_from_the_last_good_copy()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "favorites.json");
        new Library(data.Path).SetFavorite([P(@"C:\x\a.jpg"), P(@"C:\x\b.jpg")], true);
        foreach (var damage in new[] { "[\"C:", "" })
        {
            File.WriteAllText(file, damage);
            var lib = new Library(data.Path);
            Assert.True(lib.IsFavorite(P(@"C:\x\b.jpg")));
            Assert.Empty(lib.Unread);
            Assert.Contains("b.jpg", File.ReadAllText(file)); // the file itself is good again
        }
        Assert.Equal("[\"C:", File.ReadAllText(Assert.Single(Directory.GetFiles(data.Path, "favorites.json.bad-*"))));
    }

    [Fact]
    public void The_good_copy_follows_a_file_changed_by_an_older_version()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "favorites.json");
        new Library(data.Path).SetFavorite([P(@"C:\x\old.jpg")], true);
        File.WriteAllText(file, "[\"C:\\\\x\\\\new.jpg\"]"); // 1.5.6 writes no .bak
        _ = new Library(data.Path);
        File.WriteAllText(file, "{");
        var lib = new Library(data.Path);
        Assert.True(lib.IsFavorite(P(@"C:\x\new.jpg")));
        Assert.False(lib.IsFavorite(P(@"C:\x\old.jpg")));
    }

    [Fact]
    public void Damaged_list_without_a_good_copy_is_reported()
    {
        using var data = new TempDir();
        File.WriteAllText(Path.Combine(data.Path, "settings.json"), "{\"roots\":[");
        var lib = new Library(data.Path);
        Assert.Equal(["settings.json"], lib.Unread);
        Assert.True(lib.UnreadDamaged);
    }

    [Fact]
    public void Backup_to_a_missing_drive_is_an_error_not_a_success()
    {
        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var free = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).Last(c => !used.Contains(c));
        using var card = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_A.jpg"));
        var file = new DriveSource(card.Path).Enumerate("dcim", CancellationToken.None).Single();
        var index = new Dictionary<string, string> { [Backup.Key(file)] = "IMG_A.jpg" };
        var cfg = new BackupConfig { Dest = $@"{free}:\Kopie", Layout = BackupLayout.Flat };
        Assert.Throws<IOException>(() => Backup.Run(new DriveSource(card.Path), cfg, index, () => { }, new BackupProgress(), CancellationToken.None));
        Assert.Single(index); // the drive may only be unplugged: the list stays
    }

    // hard links are two names of one content: one can go, the other keeps it
    [Fact]
    public void A_junction_is_the_same_file_and_a_hard_link_is_not()
    {
        using var dir = new TempDir();
        var a = TestFiles.Jpeg(Path.Combine(dir.Sub("A"), "a.jpg"));
        var hard = Path.Combine(dir.Path, "hard.jpg");
        var copy = Path.Combine(dir.Path, "copy.jpg");
        var link = Path.Combine(dir.Path, "L");
        File.Copy(a, copy);
        using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(a)}\"") { CreateNoWindow = true, UseShellExecute = false })!) mk.WaitForExit();
        try
        {
            bool Same(string x, string y) => FileIdentity.Same(FileIdentity.Of(x)!, FileIdentity.Of(y)!);
            Assert.True(Same(a, Path.Combine(link, "a.jpg")));
            Assert.False(Same(a, copy));
            using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /H \"{hard}\" \"{a}\"") { CreateNoWindow = true, UseShellExecute = false })!) mk.WaitForExit();
            Assert.True(File.Exists(hard));
            Assert.False(Same(a, hard));
            Assert.True(Same(a, Path.Combine(link, "a.jpg")));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Flushing_a_read_only_copy_keeps_its_mark()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "a.jpg");
        File.WriteAllText(f, "x");
        File.SetAttributes(f, FileAttributes.ReadOnly);
        FileOps.FlushToDisk(f);
        Assert.True((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0);
        File.SetAttributes(f, FileAttributes.Normal);
    }

    [Fact]
    public void Held_reminder_settings_are_not_taken_for_the_defaults()
    {
        using var d = new TempDir();
        Reminder.Save(d.Path, new ReminderSettings { Enabled = false });
        using (new FileStream(Reminder.SettingsFile(d.Path), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Reminder.Load(d.Path, out bool held);
            Assert.True(held);
        }
        Assert.False(Reminder.Load(d.Path, out bool after).Enabled);
        Assert.False(after);
    }
}
