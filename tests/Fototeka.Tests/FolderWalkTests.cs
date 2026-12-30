namespace Fototeka.Tests;

/// <summary>Folder links that lead back to a folder above them (#85).</summary>
public class FolderWalkTests
{
    /// <summary>A junction: unlike a symbolic link it needs no rights. False where it can't be made.</summary>
    static bool Link(string path, string target)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(10_000);
            if (Directory.Exists(path)) return true;
        }
        catch { /* no cmd */ }
        try { Directory.CreateSymbolicLink(path, target); return Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static List<string> Names(string root) => [.. FolderWalk.Files(root).Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_visible_file_is_listed_once()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "1.jpg"), "");
        File.WriteAllText(Path.Combine(dir.Sub("a", "b"), "2.jpg"), "");
        var hidden = dir.Sub("ukryty");
        File.WriteAllText(Path.Combine(hidden, "3.jpg"), "");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Assert.Equal(["1.jpg", @"a\b\2.jpg"], Names(dir.Path));
        Assert.Equal(["1.jpg"], FolderWalk.Folders(dir.Path, d => d.EndsWith(@"\a")).SelectMany(f => f.Files).Select(Path.GetFileName));
        Assert.Throws<DirectoryNotFoundException>(() => FolderWalk.Files(Path.Combine(dir.Path, "nie-ma")).ToList());
    }

    [Fact]
    public void A_link_to_a_folder_above_it_is_left_out_and_others_are_followed()
    {
        using var dir = new TempDir();
        using var other = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "1.jpg"), "");
        var a = dir.Sub("a");
        File.WriteAllText(Path.Combine(a, "2.jpg"), "");
        File.WriteAllText(Path.Combine(other.Path, "3.jpg"), "");
        if (!Link(Path.Combine(a, "w-gore"), dir.Path)) return;
        Assert.True(Link(Path.Combine(a, "inny"), other.Path));
        try { Assert.Equal(["1.jpg", @"a\2.jpg", @"a\inny\3.jpg"], Names(dir.Path)); }
        finally { Directory.Delete(Path.Combine(a, "w-gore")); Directory.Delete(Path.Combine(a, "inny")); } // only the links
        Assert.True(File.Exists(Path.Combine(other.Path, "3.jpg")));
    }
}
