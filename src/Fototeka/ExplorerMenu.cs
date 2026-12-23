using System.Text.Json;
using Microsoft.Win32;

namespace Fototeka;

/// <summary>
/// "Dodaj do Fototeki" in Explorer's menu of a folder (right click), on by default (agreed 11.12.2026; Settings can
/// turn it off). Kept per user in HKCU\Software\Classes\Directory\shell (no admin rights), written again at every start
/// with this exe's path and the program's language. On Windows 11 it is under "Show more options".
/// The command runs "Fototeka.exe --add &lt;folder&gt;": a running Fototeka gets the folder (see
/// <see cref="SingleInstance"/>) and comes to the front; without one, Fototeka starts with the folder added to its list
/// (the list is not replaced).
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
}
