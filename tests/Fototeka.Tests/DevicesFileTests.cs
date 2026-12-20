namespace Fototeka.Tests;

/// <summary>devices.json (backup settings and dates of the last backups) is never lost when it can't be read.</summary>
public class DevicesFileTests
{
    sealed class OneDevice(DeviceInfo d) : IDeviceProvider
    {
        public List<DeviceInfo> List() => [d];
        public IMediaSource Open(DeviceInfo device, bool forMove) => new DriveSource(device.Root);
    }

    const string Damaged = "[{\"Id\":\"drive:X\",\"Name\":\"Karta\",\"LastRun\":\"2026-01-0"; // cut off mid-write

    [Fact]
    public void Damaged_devices_file_is_copied_aside_before_it_is_saved_over()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        var file = Path.Combine(data.Path, "devices.json");
        File.WriteAllText(file, Damaged);

        var dev = new DeviceInfo("drive:X", "Karta", DeviceInfo.Drive, card.Path, "X:");
        using var mgr = new DeviceManager(data.Path, new OneDevice(dev), null);
        var bad = Directory.GetFiles(data.Path, "devices.json.bad-*");
        Assert.Single(bad);
        Assert.Equal(Damaged, File.ReadAllText(bad[0]));

        // a change saves a new, readable list; the damaged original stays in its copy
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, "copy", null, null, null, null)));
        Assert.Single(BackupConfig.LoadAll(file, keepBadCopy: false));
        Assert.Equal(Damaged, File.ReadAllText(bad[0]));

        // starting again with the same damaged content does not pile up copies
        File.WriteAllText(file, Damaged);
        using var mgr2 = new DeviceManager(data.Path, new OneDevice(dev), null);
        Assert.Single(Directory.GetFiles(data.Path, "devices.json.bad-*"));
    }

    [Fact]
    public void Devices_file_held_by_another_program_is_not_saved_over_until_it_can_be_read()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        var file = Path.Combine(data.Path, "devices.json");
        const string Saved = "[{\"Id\":\"drive:OLD\",\"Name\":\"Stara karta\",\"LastOk\":\"2026-01-02T10:00:00\"}]";
        File.WriteAllText(file, Saved);
        var dev = new DeviceInfo("drive:X", "Karta", DeviceInfo.Drive, card.Path, "X:");

        DeviceManager mgr;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) // e.g. a backup program holds it
        {
            mgr = new DeviceManager(data.Path, new OneDevice(dev), null);
            mgr.Poll();
            Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, "copy", null, null, null, null)));
        }
        using (mgr)
        {
            Assert.Equal(Saved, File.ReadAllText(file));         // not saved over while it could not be read or copied
            Assert.Empty(Directory.GetFiles(data.Path, "devices.json.bad-*"));

            // readable again: the next change goes on top of what the file holds
            Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, "move", null, null, null, null)));
            var all = BackupConfig.LoadAll(file, keepBadCopy: false);
            Assert.Contains(all, c => c.Id == "drive:OLD" && c.LastOk == "2026-01-02T10:00:00");
            Assert.Contains(all, c => c.Id == "drive:X" && c.Mode == "move");
        }
    }

    [Fact]
    public async Task Device_list_counts_photos_to_sort_in_the_background()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        using var dest = new TempDir();
        for (int i = 0; i < 3; i++) TestFiles.Jpeg(Path.Combine(dest.Path, $"IMG_{i}.jpg"), shade: (byte)(40 * i));
        var dev = new DeviceInfo("drive:X", "Karta", DeviceInfo.Drive, card.Path, "X:");
        using var mgr = new DeviceManager(data.Path, new OneDevice(dev), null);
        mgr.Poll();
        Assert.Null(mgr.Configure(new DeviceManager.ConfigRequest(dev.Id, false, "copy", dest.Path, null, null, null)));

        static int Flat(DeviceManager m) =>
            System.Text.Json.JsonSerializer.SerializeToElement(m.ClientList()).GetProperty("devices")[0].GetProperty("flat").GetInt32();
        Assert.Equal(0, Flat(mgr));                      // answered at once, without waiting for the disk
        await mgr.FlatCounting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, Flat(mgr));                      // the next ask has the count
    }

    [Fact]
    public void Reminder_run_reads_a_damaged_file_without_writing_anything()
    {
        using var data = new TempDir();
        File.WriteAllText(Path.Combine(data.Path, "devices.json"), Damaged);
        Assert.Empty(Reminder.LoadConfigs(data.Path));
        Assert.False(Reminder.Wanted(data.Path));
        Assert.Single(Directory.GetFiles(data.Path)); // only devices.json: no copy, no settings file
    }

    [Fact]
    public void Missing_or_empty_devices_file_means_no_devices_yet()
    {
        using var data = new TempDir();
        var file = Path.Combine(data.Path, "devices.json");
        Assert.Empty(BackupConfig.LoadAll(file, keepBadCopy: true));
        File.WriteAllText(file, "  ");
        Assert.Empty(BackupConfig.LoadAll(file, keepBadCopy: true));
        Assert.Single(Directory.GetFiles(data.Path)); // nothing to keep a copy of
    }
}
