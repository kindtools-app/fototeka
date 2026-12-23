using System.Diagnostics;

namespace Fototeka;

/// <summary>Launching Explorer, the default program and VLC.</summary>
public static class Shell
{
    /// <summary>A program of Windows by its full path. By name alone Windows looks into the folder of Fototeka.exe first
    /// (often Downloads), where any file with that name would be started.</summary>
    public static string WindowsProgram(string name) => name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), name)
        : Path.Combine(Environment.SystemDirectory, name);

    public static void Reveal(string path) =>
        Process.Start(new ProcessStartInfo(WindowsProgram("explorer.exe"), $"/select,\"{path}\"") { UseShellExecute = true });

    public static void OpenFolder(string dir) =>
        Process.Start(new ProcessStartInfo(WindowsProgram("explorer.exe"), $"\"{dir}\"") { UseShellExecute = true });

    /// <summary>A web address in the default browser (only fixed addresses of the program, never one from the page).</summary>
    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public static void OpenDefault(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>VLC if asked for and installed, otherwise the default program.</summary>
    public static void Play(string path, bool vlc)
    {
        var exe = vlc ? FindVlc() : null;
        if (exe != null) Process.Start(new ProcessStartInfo(exe) { ArgumentList = { path }, UseShellExecute = false });
        else OpenDefault(path);
    }

    static readonly Lazy<string?> Vlc = new(LocateVlc);

    public static string? FindVlc() => Vlc.Value;

    static string? LocateVlc()
    {
        try
        {
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                using var hk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view)
                    .OpenSubKey(@"SOFTWARE\VideoLAN\VLC");
                if (hk?.GetValue(null) is string exe && File.Exists(exe)) return exe;
                if (hk?.GetValue("InstallDir") is string dir && File.Exists(Path.Combine(dir, "vlc.exe"))) return Path.Combine(dir, "vlc.exe");
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("szukanie VLC w rejestrze", logEx); }
        foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var exe = Path.Combine(Environment.GetFolderPath(pf), "VideoLAN", "VLC", "vlc.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }
}
