using System.Text.Json;
using System.Xml.Linq;

namespace Fototeka.Tests;

/// <summary>Backup reminder: when it is due, its settings, the scheduled task definition.</summary>
public class ReminderTests
{
    static readonly DateTime Now = new(2026, 11, 29, 19, 0, 0);

    static BackupConfig Dev(string name, int daysAgo, bool remind = true) =>
        new() { Name = name, Remind = remind, LastRun = Now.AddDays(-daysAgo).ToString("s") };

    [Fact]
    public void Due_only_after_the_set_number_of_days_and_only_for_devices_with_the_reminder_on()
    {
        var s = new ReminderSettings(); // defaults: on, 60 days
        Assert.True(s.Enabled);
        Assert.Equal(60, s.Days);
        var configs = new[]
        {
            Dev("Fold", 61),
            Dev("Świeży", 59),
            Dev("S7", 200, remind: false),
            new BackupConfig { Name = "Nigdy", LastRun = null }, // never backed up: nothing to remind about
            Dev("Stary", 120),
        };
        var due = Reminder.DueDevices(configs, s, Now);
        Assert.Equal(["Stary", "Fold"], due.Select(d => d.Name));
        Assert.Equal(61, due[1].Days);

        Assert.Empty(Reminder.DueDevices(configs, new ReminderSettings { Enabled = false }, Now));
        Assert.Empty(Reminder.DueDevices(configs, new ReminderSettings { SnoozeUntil = Now.AddDays(3) }, Now));
        Assert.Equal(2, Reminder.DueDevices(configs, new ReminderSettings { SnoozeUntil = Now.AddDays(-1) }, Now).Count);
        Assert.Equal(3, Reminder.DueDevices(configs, new ReminderSettings { Days = 30 }, Now).Count);
    }

    [Fact]
    public void Days_count_from_the_last_complete_backup_not_the_last_attempt()
    {
        var failedYesterday = new BackupConfig { Name = "Fold", LastRun = Now.AddDays(-1).ToString("s"), LastOk = Now.AddDays(-70).ToString("s") };
        var due = Reminder.DueDevices([failedYesterday], new ReminderSettings(), Now).Single();
        Assert.Equal((70, Now.AddDays(-70)), (due.Days, due.LastRun));
        // saved by an older version: only the last attempt is known
        Assert.Equal(61, Reminder.DueDevices([Dev("Stary", 61)], new ReminderSettings(), Now).Single().Days);
    }

    sealed class Phone(DeviceInfo dev) : IDeviceProvider
    {
        public bool Locked;
        public List<DeviceInfo> List() => [dev];
        public IMediaSource Open(DeviceInfo device, bool forMove) => Locked ? new LockedSource() : new DriveSource(device.Root);
    }

    sealed class LockedSource : IMediaSource
    {
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) => throw new DeviceLockedException();
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct) => throw new InvalidOperationException();
        public void Delete(SourceFile file) => throw new InvalidOperationException();
    }

    /// <summary>One backup through DeviceManager; Dispose waits for the job to save devices.json.</summary>
    static BackupConfig BackupOnce(string data, Phone phone, DeviceInfo dev)
    {
        using (var mgr = new DeviceManager(data, phone, null))
        {
            mgr.Poll();
            Assert.Null(mgr.StartJob(dev.Id));
            Assert.NotNull(mgr.Wait(dev.Id, TimeSpan.FromSeconds(30)));
        }
        return Reminder.LoadConfigs(data).Single();
    }

    [Fact]
    public void A_backup_that_fails_moves_the_last_attempt_but_not_the_last_complete_backup()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        using var dest = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_1.jpg"), shade: 60);
        var dev = new DeviceInfo("mtp:test", "Galaxy", DeviceInfo.Phone, card.Path);
        // devices.json of an older version: one run on 1 September, nothing else known
        File.WriteAllText(Path.Combine(data.Path, "devices.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = dev.Id, Name = dev.Name, Kind = dev.Kind, Mode = "copy", Dest = dest.Path, Scope = "dcim", Layout = "flat", AddToLibrary = false, LastRun = "2026-09-01T10:00:00", LastResult = "Skopiowano 3, pominięto 0" },
        }));
        var phone = new Phone(dev) { Locked = true };

        var c = BackupOnce(data.Path, phone, dev);
        Assert.StartsWith("Błąd: Telefon nie udostępnia", c.LastResult);
        Assert.Equal("2026-09-01T10:00:00", c.LastOk);
        Assert.NotEqual("2026-09-01T10:00:00", c.LastRun);

        phone.Locked = false;
        c = BackupOnce(data.Path, phone, dev);
        Assert.Equal("Skopiowano 1, pominięto 0", c.LastResult);
        Assert.Equal(c.LastRun, c.LastOk);
        Assert.Empty(Reminder.DueDevices([c], new ReminderSettings { Days = 1 }, DateTime.Now));
    }

    /// <summary>A phone unplugged after it was listed: every file still to be read fails, the known ones are skipped.</summary>
    sealed class Unplugged(DeviceInfo dev) : IDeviceProvider
    {
        public bool Gone;
        public List<DeviceInfo> List() => [dev];
        public IMediaSource Open(DeviceInfo device, bool forMove) => Gone ? new GoneSource(new DriveSource(device.Root)) : new DriveSource(device.Root);
    }

    sealed class GoneSource(IMediaSource listed) : IMediaSource
    {
        public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct) => listed.Enumerate(scope, ct);
        public void CopyTo(SourceFile file, string destPath, CancellationToken ct) => throw new IOException("urządzenie odłączone");
        public void Delete(SourceFile file) => throw new InvalidOperationException();
    }

    /// <summary>Found with a real phone on 28.12.2026: 19 files copied, cable out, 51 errors — and it counted as a full backup.</summary>
    [Fact]
    public void A_backup_with_files_that_could_not_be_copied_is_not_a_complete_one()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        using var dest = new TempDir();
        var dcim = card.Sub("DCIM");
        TestFiles.Jpeg(Path.Combine(dcim, "IMG_1.jpg"), shade: 60);
        var dev = new DeviceInfo("mtp:test", "Galaxy", DeviceInfo.Phone, card.Path);
        void Saved(string? lastOk) => File.WriteAllText(Path.Combine(data.Path, "devices.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = dev.Id, Name = dev.Name, Kind = dev.Kind, Mode = "copy", Dest = dest.Path, Scope = "dcim", Layout = "flat", AddToLibrary = false, LastRun = lastOk, LastOk = lastOk },
        }));
        BackupConfig Backup(bool gone)
        {
            using (var mgr = new DeviceManager(data.Path, new Unplugged(dev) { Gone = gone }, null))
            {
                mgr.Poll();
                Assert.Null(mgr.StartJob(dev.Id));
                Assert.Equal("done", mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!.Phase);
            }
            return Reminder.LoadConfigs(data.Path).Single();
        }

        Saved("2026-09-01T10:00:00");
        var c = Backup(gone: true);
        Assert.Equal("Skopiowano 0, pominięto 0, błędy: 1", c.LastResult);
        Assert.Equal("2026-09-01T10:00:00", c.LastOk);
        Assert.NotEqual(c.LastOk, c.LastRun);
        Assert.Single(Reminder.DueDevices([c], new ReminderSettings { Days = 1 }, DateTime.Now));

        c = Backup(gone: false); // plugged in again: the rest is copied, and this one is complete
        Assert.Equal("Skopiowano 1, pominięto 0", c.LastResult);
        Assert.Equal(c.LastRun, c.LastOk);

        // the first backup of a device: there is no earlier date, so the days count from it (one photo that can never be
        // read must not turn the reminder off for good)
        TestFiles.Jpeg(Path.Combine(dcim, "IMG_2.jpg"), shade: 90);
        Saved(null);
        c = Backup(gone: true);
        Assert.EndsWith("błędy: 1", c.LastResult);
        Assert.Equal(c.LastRun, c.LastOk);
    }

    [Fact]
    public void An_automatic_backup_of_a_phone_plugged_in_locked_starts_by_itself_once_it_is_unlocked()
    {
        using var data = new TempDir();
        using var card = new TempDir();
        using var dest = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM"), "IMG_1.jpg"), shade: 60);
        var dev = new DeviceInfo("mtp:test", "Galaxy", DeviceInfo.Phone, card.Path);
        File.WriteAllText(Path.Combine(data.Path, "devices.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = dev.Id, Name = dev.Name, Kind = dev.Kind, Auto = true, Mode = "copy", Dest = dest.Path, Scope = "dcim", Layout = "flat", AddToLibrary = false },
        }));
        var phone = new Phone(dev) { Locked = true };
        var every = DeviceManager.RetryLockedEvery;
        DeviceManager.RetryLockedEvery = TimeSpan.Zero;
        try
        {
            using var mgr = new DeviceManager(data.Path, phone, null);
            mgr.Poll(); // plugged in: automatic backup, phone locked
            var first = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!;
            Assert.True(first.Waiting);
            Assert.Equal("cancelled", first.Phase);
            Assert.Null(Reminder.LoadConfigs(data.Path).Single().LastRun); // waiting is not a failed backup

            mgr.Poll(); // still locked: tried again, still waiting
            Assert.True(mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!.Waiting);

            phone.Locked = false;
            mgr.Poll(); // unlocked: the backup runs without a click
            var done = mgr.Wait(dev.Id, TimeSpan.FromSeconds(30))!;
            Assert.Equal(("done", 1, true), (done.Phase, done.Copied, done.Retry));

            mgr.Poll(); // nothing more to wait for: no new backup
            Assert.Same(done, mgr.Wait(dev.Id, TimeSpan.FromSeconds(30)));
        }
        finally { DeviceManager.RetryLockedEvery = every; }
    }

    [Fact]
    public void A_new_device_whose_first_backup_fails_has_no_backup_to_count_from()
    {
        using var data = new TempDir();
        using var dest = new TempDir();
        var dev = new DeviceInfo("mtp:test", "Galaxy", DeviceInfo.Phone, dest.Path);
        File.WriteAllText(Path.Combine(data.Path, "devices.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = dev.Id, Name = dev.Name, Kind = dev.Kind, Mode = "copy", Dest = dest.Path, AddToLibrary = false },
        }));
        var c = BackupOnce(data.Path, new Phone(dev) { Locked = true }, dev);
        Assert.NotNull(c.LastRun);
        Assert.Null(c.LastBackup);
        Assert.Empty(Reminder.DueDevices([c], new ReminderSettings { Days = 1 }, DateTime.Now.AddDays(10)));
    }

    [Fact]
    public void Settings_default_to_on_and_60_days_and_survive_a_save()
    {
        using var d = new TempDir();
        var s = Reminder.Load(d.Path);
        Assert.True(s.Enabled);
        Assert.Equal(60, s.Days);
        s.Days = 45;
        s.SnoozeUntil = Now;
        Reminder.Save(d.Path, s);
        var back = Reminder.Load(d.Path);
        Assert.Equal(45, back.Days);
        Assert.Equal(Now, back.SnoozeUntil);
        File.WriteAllText(Reminder.SettingsFile(d.Path), "{ broken");
        Assert.Equal(60, Reminder.Load(d.Path).Days); // unreadable file: defaults
    }

    [Fact]
    public void Devices_saved_by_older_versions_have_the_reminder_on()
    {
        var old = """[{"Id":"x","Name":"Galaxy","Kind":"phone","Auto":true,"Mode":"copy","Dest":"D:\\K","Scope":"all","Layout":"flat","AddToLibrary":true,"LastRun":"2026-09-01T10:00:00"}]""";
        var c = JsonSerializer.Deserialize<List<BackupConfig>>(old)!.Single();
        Assert.True(c.Remind);
        using var d = new TempDir();
        File.WriteAllText(Path.Combine(d.Path, "devices.json"), old);
        Assert.True(Reminder.Wanted(d.Path));
        Reminder.Save(d.Path, new ReminderSettings { Enabled = false });
        Assert.False(Reminder.Wanted(d.Path));
    }

    /// <summary>
    /// Real Task Scheduler round trip under a throw-away task name (removed again). Runs only when asked
    /// (FOTOTEKA_SCHTASKS_TEST=1), so a normal test run never touches the scheduled tasks.
    /// </summary>
    [Fact]
    public void Task_can_be_registered_updated_and_removed()
    {
        if (Environment.GetEnvironmentVariable("FOTOTEKA_SCHTASKS_TEST") != "1") return;
        using var d = new TempDir();
        var name = "Fototeka TEST " + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(Path.Combine(d.Path, "devices.json"), JsonSerializer.Serialize(new[] { Dev("Fold", 1) }));
        try
        {
            Reminder.SyncTask(d.Path, @"D:\x\Fototeka.exe", name);
            Assert.Contains(@"D:\x\Fototeka.exe", Reminder.TaskCommand(name));
            Reminder.SyncTask(d.Path, @"D:\y\Fototeka.exe", name);          // exe moved: the task follows
            Assert.Contains(@"D:\y\Fototeka.exe", Reminder.TaskCommand(name));
            Reminder.Save(d.Path, new ReminderSettings { Enabled = false }); // turned off: the task goes
            Reminder.SyncTask(d.Path, @"D:\y\Fototeka.exe", name);
            Assert.Null(Reminder.TaskCommand(name));
        }
        finally { try { Reminder.Unregister(name); } catch { } }
    }

    [Fact]
    public void Scheduled_task_runs_this_exe_daily_for_the_current_user_without_elevation()
    {
        var exe = @"D:\Moje & programy\Fototeka\Fototeka.exe";
        var x = XDocument.Parse(Reminder.TaskXml(exe));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal(exe, x.Descendants(ns + "Command").Single().Value);
        Assert.Equal(Reminder.Arg, x.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("LeastPrivilege", x.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("true", x.Descendants(ns + "StartWhenAvailable").Single().Value);
        Assert.Equal("1", x.Descendants(ns + "DaysInterval").Single().Value);
        Assert.Empty(x.Descendants(ns + "UserId")); // the user who registers it
    }
}

/// <summary>Switches the language of the whole program, so not at the same time as other tests.</summary>
[Collection(nameof(ClosingTests))]
public class ReminderLanguageTests
{
    [Fact]
    public void The_reminder_says_when_the_last_backup_was_in_the_language_of_the_program()
    {
        var due = new Reminder.Due("Fold", 60, new DateTime(2026, 10, 5));
        try
        {
            string In(string lang) { I18n.Set(lang); return Reminder.LastBackupText(due); }
            Assert.Equal(": ostatnia kopia 60 dni temu (5 października 2026).", In("pl"));
            Assert.Equal(": last backup 60 days ago (5 October 2026).", In("en"));
            Assert.Equal(": letzte Sicherung vor 60 Tagen (5. Oktober 2026).", In("de"));
            Assert.Equal(": última copia hace 60 días (5 de octubre de 2026).", In("es"));
            Assert.Equal(" : dernière sauvegarde il y a 60 jours (5 octobre 2026).", In("fr"));
            Assert.Equal(": ultimo backup 60 giorni fa (5 ottobre 2026).", In("it"));
            due = due with { Days = 1 };
            Assert.Equal(": ostatnia kopia 1 dzień temu (5 października 2026).", In("pl"));
            Assert.Equal(": last backup 1 day ago (5 October 2026).", In("en"));
            Assert.Equal(": letzte Sicherung vor 1 Tag (5. Oktober 2026).", In("de"));
            Assert.Equal(": última copia hace 1 día (5 de octubre de 2026).", In("es"));
            Assert.Equal(" : dernière sauvegarde il y a 1 jour (5 octobre 2026).", In("fr"));
            Assert.Equal(": ultimo backup 1 giorno fa (5 ottobre 2026).", In("it"));
        }
        finally { I18n.Set("pl"); }
    }
}
