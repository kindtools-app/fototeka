using System.Runtime.InteropServices;

namespace Fototeka;

/// <summary>
/// "Zgłoś problem" (Settings, next to "Co nowego"): a new GitHub issue with the version and system filled in. Nothing is
/// sent by the program itself; the user sees the text in the browser and decides. The log is only shown in Explorer,
/// so the user can look at it and attach it if they want (it holds folder and file names).
/// </summary>
public static class ReportProblem
{
    public const string Repository = "kindtools-app/fototeka";

    /// <summary>Address of a new issue with the description template; the edition is "Microsoft Store" or "exe".</summary>
    public static string IssueUrl(string version, bool store, string system)
    {
        var body =
            $"**{T("Co się stało?")}**\n\n\n" +
            $"**{T("Co działo się tuż przed tym?")}**\n\n\n" +
            $"**{T("Jak powinno być?")}**\n\n\n" +
            "---\n" +
            $"Fototeka {version} ({(store ? "Microsoft Store" : "exe")})\n" +
            $"{system}\n" +
            $"{T("Język")}: {Lang}\n\n" +
            T("Jeśli chcesz, przeciągnij tutaj plik fototeka.log (Fototeka właśnie pokazała go w Eksploratorze). Są w nim nazwy folderów i plików, ale nie zdjęcia.");
        return $"https://github.com/{Repository}/issues/new?body={Uri.EscapeDataString(body)}";
    }

    public static string SystemText() => RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture;

    /// <summary>Opens the issue page and, when there is a log, shows it selected in Explorer.</summary>
    public static void Open()
    {
        Shell.OpenUrl(IssueUrl(AppInfo.Version, AppPackage.IsPackaged, SystemText()));
        if (FileOps.LogDir is { } dir && Path.Combine(dir, "fototeka.log") is var log && File.Exists(log))
            Shell.Reveal(log);
    }
}
