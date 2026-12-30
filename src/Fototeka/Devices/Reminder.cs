using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Fototeka;

/// <summary>Reminder settings (reminder.json in the data folder; also written by the reminder popup, see below).</summary>
public sealed class ReminderSettings
{
    public const int DefaultDays = 60;
    public bool Enabled { get; set; } = true;
    public int Days { get; set; } = DefaultDays;
    /// <summary>"Przypomnij za tydzień": no reminder before this time.</summary>
    public DateTime? SnoozeUntil { get; set; }
}

/// <summary>
/// "Time to back up your phone" reminder that works while Fototeka is closed: a task in the Windows Task Scheduler
/// (current user, no admin rights, run once a day and after a missed run) starts "Fototeka.exe --przypomnienie". That
/// run starts no server and touches no photos: it reads devices.json and reminder.json, and only when the last backup
/// of a device (with the reminder on) is older than <see cref="ReminderSettings.Days"/> it shows a small window.
/// </summary>
public static class Reminder
{
    public const string Arg = "--przypomnienie";
    /// <summary>Start Fototeka with the Devices window open (the popup's "Otwórz Fototekę").</summary>
    public const string OpenDevicesArg = "--urzadzenia";
    public const string TaskName = "Fototeka - przypomnienie o kopii zdjęć";
    /// <summary>The Store build has its own task (and its own data folder), so it never repoints the exe's task.</summary>
    public const string StoreTaskName = "Kindtools Fototeka (Microsoft Store) - przypomnienie o kopii zdjęć";
    public static string CurrentTaskName => AppPackage.IsPackaged ? StoreTaskName : TaskName;

    public static string SettingsFile(string dataDir) => Path.Combine(dataDir, "reminder.json");

    public static ReminderSettings Load(string dataDir) => Load(dataDir, out _);

    /// <param name="held">another program holds the file: the defaults returned are not the user's settings, so nothing may
    /// be saved or decided by them (the user may have turned the reminder off)</param>
    public static ReminderSettings Load(string dataDir, out bool held)
    {
        held = false;
        try
        {
            if (FileOps.ReadTextPatiently(SettingsFile(dataDir)) is { } text) return JsonSerializer.Deserialize<ReminderSettings>(text) ?? new();
        }
        catch (Exception logEx) { held = FileOps.IsHeld(logEx); FileOps.LogQuiet("wczytanie ustawień przypomnienia", logEx); }
        return new();
    }

    public static void Save(string dataDir, ReminderSettings s)
    {
        s.Days = Math.Clamp(s.Days, 1, 3650);
        FileOps.WriteAtomic(SettingsFile(dataDir), JsonSerializer.SerializeToUtf8Bytes(s, FileOps.Indented));
    }

    public sealed record Due(string Name, int Days, DateTime LastRun);

    /// <summary>The reminder's sentence after the name of the device.</summary>
    internal static string LastBackupText(Due d)
    {
        var lang = I18n.Lang;
        var format = lang switch { "de" => "d. MMMM yyyy", "es" => "d 'de' MMMM 'de' yyyy", _ => "d MMMM yyyy" };
        var date = d.LastRun.ToString(format, CultureInfo.GetCultureInfo(lang));
        return d.Days == 1 ? T(": ostatnia kopia 1 dzień temu ({0}).", date) : T(": ostatnia kopia {0} dni temu ({1}).", d.Days, date);
    }

    /// <summary>Devices whose last complete backup is older than the set number of days (never backed up ones are not counted).</summary>
    public static List<Due> DueDevices(IEnumerable<BackupConfig> configs, ReminderSettings s, DateTime now)
    {
        if (!s.Enabled || s.SnoozeUntil > now) return [];
        var due = new List<Due>();
        foreach (var c in configs)
        {
            if (!c.Remind || !DateTime.TryParse(c.LastBackup, CultureInfo.InvariantCulture, DateTimeStyles.None, out var last)) continue;
            int days = (int)(now - last).TotalDays;
            if (days >= s.Days) due.Add(new(c.Name, days, last));
        }
        return due.OrderByDescending(d => d.Days).ToList();
    }

    /// <summary>Read only: the reminder run never writes devices.json or a copy of it (Fototeka itself does that).</summary>
    public static List<BackupConfig> LoadConfigs(string dataDir) =>
        BackupConfig.LoadAll(Path.Combine(dataDir, "devices.json"), keepBadCopy: false);

    /// <summary>The reminder should run: on, and at least one remembered device has it on.</summary>
    public static bool Wanted(string dataDir) => Load(dataDir).Enabled && LoadConfigs(dataDir).Any(c => c.Remind);

    // ------------------------------------------------------------------ Task Scheduler

    static readonly object TaskLock = new();

    /// <summary>
    /// <see cref="SyncTask"/> in the background, for the real profile only: an instance on a test profile (FOTOTEKA_DATA)
    /// must never add, change or remove the user's scheduled task.
    /// </summary>
    public static void SyncTaskInBackground(string dataDir)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA")) || Environment.ProcessPath is not { } exe) return;
        // only the program itself (never a test runner or another host process) may point the task at itself
        if (!Path.GetFileName(exe).StartsWith("Fototeka", StringComparison.OrdinalIgnoreCase)) return;
        // Store build: the exe's own path changes with every update and can't be started from outside the package,
        // so the task starts the package's command alias
        if (AppPackage.IsPackaged) exe = AppPackage.AliasPath;
        Task.Run(() => SyncTask(dataDir, exe, CurrentTaskName));
    }

    /// <summary>Makes the scheduled task match the settings: there (pointing at this exe) when wanted, gone otherwise.</summary>
    public static void SyncTask(string dataDir, string exe, string taskName = TaskName)
    {
        lock (TaskLock)
        try
        {
            Load(dataDir, out bool held);
            if (held) return; // not known whether the user wants it: the task stays as it is
            bool wanted = Wanted(dataDir);
            var current = TaskCommand(taskName);
            if (wanted)
            {
                if (current == null || !current.Contains(exe, StringComparison.OrdinalIgnoreCase))
                {
                    Register(exe, taskName, dataDir);
                    FileOps.Log($"przypomnienie: zadanie w Harmonogramie zadań {(current == null ? "dodane" : "zaktualizowane")} ({exe})");
                }
            }
            else if (current != null)
            {
                Unregister(taskName);
                FileOps.Log("przypomnienie: zadanie usunięte z Harmonogramu zadań");
            }
        }
        catch (Exception ex) { FileOps.Log($"przypomnienie: Harmonogram zadań: {ex.Message}"); }
    }

    /// <summary>The task's XML (with its command line), or null when there is no such task.</summary>
    internal static string? TaskCommand(string taskName)
    {
        var (code, output) = Schtasks("/Query", "/TN", taskName, "/XML");
        return code == 0 ? output : null;
    }

    internal static void Register(string exe, string taskName, string tempDir)
    {
        var xml = TaskXml(exe);
        Directory.CreateDirectory(tempDir);
        var file = Path.Combine(tempDir, "fototeka-task-" + Guid.NewGuid().ToString("N")[..8] + ".xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode); // schtasks wants UTF-16
            var (code, output) = Schtasks("/Create", "/TN", taskName, "/XML", file, "/F");
            if (code != 0) throw new IOException("schtasks: " + output.Trim());
        }
        finally { try { File.Delete(file); } catch { } }
    }

    internal static void Unregister(string taskName)
    {
        var (code, output) = Schtasks("/Delete", "/TN", taskName, "/F");
        if (code != 0) throw new IOException("schtasks: " + output.Trim());
    }

    /// <summary>Daily at 19:00, also soon after a missed run (computer was off); for the current user, no elevation.</summary>
    internal static string TaskXml(string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Fototeka: raz dziennie sprawdza, czy ostatnia kopia zdjęć z telefonu nie jest za stara, i tylko wtedy pokazuje przypomnienie. Wyłączanie: Fototeka, okno Urządzenia.</Description>
          </RegistrationInfo>
          <Triggers>
            <CalendarTrigger>
              <StartBoundary>2026-01-01T19:00:00</StartBoundary>
              <Enabled>true</Enabled>
              <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
            </CalendarTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>LeastPrivilege</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <ExecutionTimeLimit>PT12H</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(exe)}</Command>
              <Arguments>{Arg}</Arguments>
              <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "")}</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;

    static (int Code, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Shell.WindowsProgram("schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(20_000)) { try { p.Kill(); } catch { } return (-1, "schtasks nie odpowiada"); }
        return (p.ExitCode, outTask.Result + err);
    }

    // ------------------------------------------------------------------ the popup run

    /// <summary>"Fototeka.exe --przypomnienie": shows the reminder window when a backup is due, otherwise exits at once.</summary>
    public static void RunFromTask(string dataDir)
    {
        var settings = Load(dataDir, out bool held);
        if (held) { FileOps.Log("przypomnienie: ustawienia zajęte przez inny program — następne sprawdzenie jutro"); return; }
        var due = DueDevices(LoadConfigs(dataDir), settings, DateTime.Now);
        FileOps.Log($"przypomnienie: sprawdzenie — {(due.Count == 0 ? "nic do przypomnienia" : string.Join(", ", due.Select(d => $"{d.Name} {d.Days} dni")))}");
        if (due.Count == 0) return;
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        app.Run(new ReminderWindow(dataDir, due, settings.Days));
    }

    /// <summary>"Otwórz Fototekę": the running Fototeka is brought to the front, otherwise started with the Devices window.</summary>
    public static void OpenFototeka()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var me = Environment.ProcessId;
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))
            .FirstOrDefault(p => p.Id != me && p.MainWindowHandle != IntPtr.Zero);
        if (running != null)
        {
            if (IsIconic(running.MainWindowHandle)) ShowWindow(running.MainWindowHandle, 9 /* SW_RESTORE */);
            SetForegroundWindow(running.MainWindowHandle);
            return;
        }
        Process.Start(new ProcessStartInfo(exe, OpenDevicesArg) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
}
