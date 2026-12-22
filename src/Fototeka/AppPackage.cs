using System.Runtime.InteropServices;

namespace Fototeka;

/// <summary>
/// The Microsoft Store build runs from an MSIX package (packaging\). There the program folder is read-only, so data go
/// to %LOCALAPPDATA%\Fototeka (DataLocation), and a program started from outside (the Task Scheduler) must use the
/// package's command alias instead of the exe's own path, which changes with every update.
/// </summary>
public static class AppPackage
{
    /// <summary>Command alias declared in packaging\AppxManifest.template.xml (uap5:AppExecutionAlias).</summary>
    public const string AliasName = "kindtools-fototeka.exe";

    static readonly Lazy<bool> _packaged = new(() =>
    {
        try
        {
            int len = 0;
            return GetCurrentPackageFullName(ref len, null) != AppModelErrorNoPackage;
        }
        catch { return false; } // Windows without the package API
    });

    public static bool IsPackaged => _packaged.Value;

    /// <summary>Name, version and publisher of the package this process runs in, or null outside a package.</summary>
    public static string? FullName
    {
        get
        {
            if (!IsPackaged) return null;
            int len = 0;
            _ = GetCurrentPackageFullName(ref len, null);
            var name = new char[len];
            return len > 1 && GetCurrentPackageFullName(ref len, name) == 0 ? new string(name, 0, len - 1) : null;
        }
    }

    /// <summary>The alias in %LOCALAPPDATA%\Microsoft\WindowsApps that starts the installed package.</summary>
    public static string AliasPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", AliasName);

    const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}
