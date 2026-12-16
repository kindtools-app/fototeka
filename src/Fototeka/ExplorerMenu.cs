using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Fototeka;

/// <summary>
/// "Dodaj do Fototeki" in Explorer's menu of a folder (right click), on by default (agreed 11.12.2026; Settings can
/// turn it off). Kept per user in HKCU\Software\Classes\Directory\shell (no admin rights), written again at every start
/// with this exe's path and the program's language. On Windows 11 it is under "Show more options".
/// The command runs "Fototeka.exe --add &lt;folder&gt;": a running Fototeka gets the folder through a pipe and comes to the
/// front; without one, Fototeka starts with the folder added to its list (the list is not replaced).
/// </summary>
public static class ExplorerMenu
{
    public const string AddArg = "--add";
    const string KeyPath = @"Software\Classes\Directory\shell\Fototeka.AddFolder";

    /// <summary>Test profiles (FOTOTEKA_DATA) never touch the registry, unless a test asks for it.</summary>
    static bool RealProfile => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOTOTEKA_DATA"))
                               || Environment.GetEnvironmentVariable("FOTOTEKA_MENU_TEST") == "1";

    static string SettingsFile(string dataDir) => Path.Combine(dataDir, "explorer-menu.json");

    /// <summary>The setting; no file = on.</summary>
    public static bool Enabled(string dataDir)
    {
        try
        {
            var f = SettingsFile(dataDir);
            return !File.Exists(f) || JsonDocument.Parse(File.ReadAllText(f)).RootElement.GetProperty("enabled").GetBoolean();
        }
        catch { return true; }
    }

    public static void SetEnabled(string dataDir, bool on)
    {
        FileOps.WriteAtomic(SettingsFile(dataDir), JsonSerializer.SerializeToUtf8Bytes(new { enabled = on }));
        Sync(dataDir);
    }

    /// <summary>
    /// The menu item is not offered for now (decided 11.12.2026): the Microsoft Store package can't write it to the
    /// registry, and the item should be in no version until the Store one has it too (an Explorer extension declared in
    /// the package, backlog). Every start removes the item that the 11.12.2026 build put in place. To bring it back, restore
    /// writing the key, the Settings switch and its texts from the history.
    /// </summary>
    public const bool Offered = false;

    /// <summary>Puts the menu item in place (or removes it) to match the setting, this exe and the language.</summary>
    public static void Sync(string dataDir)
    {
        if (!RealProfile || Environment.ProcessPath is not { } exe) return;
        try
        {
            if (!Offered || AppPackage.IsPackaged || !Enabled(dataDir)) { Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false); return; }
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue("", T("Dodaj do Fototeki"));
            key.SetValue("Icon", $"\"{exe}\",0");
            using var cmd = key.CreateSubKey("command");
            cmd.SetValue("", $"\"{exe}\" {AddArg} \"%1\"");
        }
        catch (Exception ex) { FileOps.Log($"menu folderu w Eksploratorze: {ex.Message}"); }
    }

    /// <summary>What the menu item runs now (tests, Settings).</summary>
    public static string? Command()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath + @"\command");
        return key?.GetValue("") as string;
    }

    /// <summary>The folders after <see cref="AddArg"/> on the command line (none: not started from the menu).</summary>
    public static List<string> FoldersToAdd(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(AddArg, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? [] : args.Skip(i + 1).Select(a => a.Trim().Trim('"')).Where(a => a.Length > 0).ToList();
    }

    // ---------------------------------------------------------------- handing the folder to a running Fototeka

    /// <summary>Per Windows session and data folder (a test profile has its own Fototeka).</summary>
    static string PipeName(string dataDir) => $"Fototeka-{System.Diagnostics.Process.GetCurrentProcess().SessionId}-{DataHash(dataDir)}";

    /// <summary>Short hash of the data folder: names the pipe and the single-instance lock of that data folder.</summary>
    public static string DataHash(string dataDir) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToLowerInvariant())))[..12];

    /// <summary>Sent instead of folders by a second start: the running Fototeka only comes to the front.</summary>
    public const string ShowRequest = "\u0001show";

    /// <summary>Second start without folders: brings the running Fototeka to the front. False when none answers.</summary>
    public static bool ShowRunning(string dataDir) => SendToRunning(dataDir, [ShowRequest]);

    /// <summary>Second start: gives the folders to the Fototeka that runs with this data folder. False when none runs.</summary>
    public static bool SendToRunning(string dataDir, IReadOnlyList<string> folders)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(dataDir), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            AllowSetForegroundWindow(-1); // so the running window may come to the front
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", folders));
            pipe.Write(bytes);
            pipe.Flush();
            return true;
        }
        catch { return false; }
    }

    /// <summary>The running Fototeka: listens for folders from the menu until <paramref name="ct"/> ends.</summary>
    public static void Listen(string dataDir, Action<List<string>> received, CancellationToken ct)
    {
        var name = PipeName(dataDir);
        Task.Run(async () =>
        {
            bool first = true;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var pipe = Server(name, first);
                    first = false;
                    await pipe.WaitForConnectionAsync(ct);
                    using var ms = new MemoryStream();
                    var readAll = pipe.CopyToAsync(ms, ct);
                    if (await Task.WhenAny(readAll, Task.Delay(5000, ct)) != readAll) continue; // a client that sends nothing
                    var lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    bool show = lines.Contains(ShowRequest);
                    var folders = lines.Where(l => l != ShowRequest).Take(50).ToList();
                    if (folders.Count > 0 || show) received(folders); // no folders: just come to the front
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) when (first) { return; } // another Fototeka with this data folder already listens
                catch (Exception ex)
                {
                    FileOps.Log($"menu folderu: {ex.Message}");
                    try { await Task.Delay(1000, ct); } catch { return; }
                }
            }
        }, ct);
    }

    /// <summary>Only this user, never over the network, and the name claimed by the first instance.</summary>
    static NamedPipeServerStream Server(string name, bool first)
    {
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User!;
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}
