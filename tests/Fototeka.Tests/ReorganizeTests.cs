using System.Security.Cryptography;

namespace Fototeka.Tests;

/// <summary>Sorting a flat backup folder into yyyy\yyyy-MM: only moves, never loses or overwrites a file.</summary>
public class ReorganizeTests
{
    static Dictionary<string, string> Hashes(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), StringComparer.OrdinalIgnoreCase);

    static BackupProgress Run(string dest, Dictionary<string, string> index, string journal, Action<IReadOnlyList<(string, string)>>? moved = null)
    {
        var prog = new BackupProgress { Kind = "sort" };
        Reorganize.Run(dest, index, () => { }, moved ?? (_ => { }), prog, journal, CancellationToken.None);
        return prog;
    }

    [Fact]
    public void Sorts_only_photos_lying_in_the_folder_and_keeps_every_byte()
    {
        using var dest = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(dest.Path, "IMG_A.jpg"), taken: new DateTime(2023, 5, 4, 10, 0, 0), shade: 10);
        var b = TestFiles.Jpeg(Path.Combine(dest.Path, "IMG_B.jpg"), shade: 90);
        File.SetLastWriteTime(b, new DateTime(2021, 2, 3, 12, 0, 0));                       // no EXIF date: file date
        File.WriteAllText(Path.Combine(dest.Path, "notes.txt"), "not a photo");               // not media: stays
        TestFiles.Jpeg(Path.Combine(dest.Sub("Already", "sorted"), "IMG_C.jpg"), shade: 30); // in a subfolder: stays
        var hidden = TestFiles.Jpeg(Path.Combine(dest.Path, "hidden.jpg"), shade: 60);
        File.SetAttributes(hidden, FileAttributes.Hidden);                                     // hidden: stays
        var before = Hashes(dest.Path);

        var journal = Path.Combine(data.Path, "j.txt");
        var p = Run(dest.Path, new(), journal);

        Assert.Equal("done", p.Phase);
        Assert.Equal(2, p.Copied);
        Assert.Equal(0, p.Failed);
        Assert.True(File.Exists(Path.Combine(dest.Path, "2023", "2023-05", "IMG_A.jpg")));
        Assert.True(File.Exists(Path.Combine(dest.Path, "2021", "2021-02", "IMG_B.jpg")));
        Assert.True(File.Exists(Path.Combine(dest.Path, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(dest.Path, "Already", "sorted", "IMG_C.jpg")));
        Assert.True(File.Exists(hidden));

        // the same set of contents, same number of files: nothing lost, nothing duplicated
        var after = Hashes(dest.Path);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Values.OrderBy(x => x), after.Values.OrderBy(x => x));
        // the journal lists each move (old TAB new)
        var moves = File.ReadAllLines(journal).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        Assert.Equal(2, moves.Count);
        Assert.All(moves, m => { Assert.False(File.Exists(m[0])); Assert.True(File.Exists(m[1])); Assert.Equal(before[m[0]], after[m[1]]); });

        // a second run has nothing to do
        Assert.Equal(0, Run(dest.Path, new(), journal).Copied);
    }

    [Fact]
    public void A_file_of_the_same_name_in_the_month_folder_is_never_overwritten()
    {
        using var dest = new TempDir();
        using var data = new TempDir();
        var existing = TestFiles.Jpeg(Path.Combine(dest.Sub("2023", "2023-05"), "IMG_A.jpg"), shade: 200, w: 128);
        var existingBytes = File.ReadAllBytes(existing);
        TestFiles.Jpeg(Path.Combine(dest.Path, "IMG_A.jpg"), taken: new DateTime(2023, 5, 4), shade: 10);
        var flatBytes = File.ReadAllBytes(Path.Combine(dest.Path, "IMG_A.jpg"));

        var p = Run(dest.Path, new(), Path.Combine(data.Path, "j.txt"));

        Assert.Equal(1, p.Copied);
        Assert.Equal(existingBytes, File.ReadAllBytes(existing));
        Assert.Equal(flatBytes, File.ReadAllBytes(Path.Combine(dest.Path, "2023", "2023-05", "IMG_A (2).jpg")));
    }

    [Fact]
    public void Backup_index_follows_the_files_so_the_next_backup_copies_nothing_again()
    {
        // first a normal backup into one folder, then sorting, then the backup again
        using var card = new TempDir();
        using var dest = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "Camera"), "IMG_A.jpg"), taken: new DateTime(2023, 5, 4), shade: 10);
        TestFiles.Jpeg(Path.Combine(card.Sub("DCIM", "Camera"), "IMG_B.jpg"), taken: new DateTime(2024, 7, 1), shade: 90);
        var index = new Dictionary<string, string>();
        var cfg = new BackupConfig { Dest = dest.Path, Scope = "dcim", Layout = "flat" };
        Backup.Run(new DriveSource(card.Path), cfg, index, () => { }, new BackupProgress(), CancellationToken.None);
        Assert.Equal(2, Directory.GetFiles(dest.Path).Length);

        Assert.Equal(2, Run(dest.Path, index, Path.Combine(data.Path, "j.txt")).Copied);
        Assert.Contains(Path.Combine("2023", "2023-05", "IMG_A.jpg"), index.Values);
        Assert.Contains(Path.Combine("2024", "2024-07", "IMG_B.jpg"), index.Values);

        cfg.Layout = "month";
        var again = new BackupProgress();
        Backup.Run(new DriveSource(card.Path), cfg, index, () => { }, again, CancellationToken.None);
        Assert.Equal(0, again.Copied);
        Assert.Equal(2, again.Skipped);
        Assert.Equal(2, Directory.GetFiles(dest.Path, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Refuses_a_whole_drive_and_a_missing_folder()
    {
        using var data = new TempDir();
        var root = Path.GetPathRoot(data.Path)!;
        Assert.Throws<IOException>(() => Run(root, new(), Path.Combine(data.Path, "j.txt")));
        Assert.Throws<IOException>(() => Run(Path.Combine(data.Path, "nope"), new(), Path.Combine(data.Path, "j.txt")));
    }

    [Fact]
    public void Library_keeps_favorites_and_thumbnails_of_moved_files()
    {
        using var dest = new TempDir();
        using var data = new TempDir();
        TestFiles.Jpeg(Path.Combine(dest.Path, "IMG_A.jpg"), taken: new DateTime(2023, 5, 4), shade: 10);
        var lib = new Library(data.Path);
        lib.SetRoots([dest.Path]);
        WaitScan(lib);
        var p = lib.All.Single();
        lib.SetFavorite([p], true);
        var oldKey = Library.CacheKey(p);
        var thumb = Path.Combine(lib.ThumbDir, oldKey[..2], oldKey + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
        File.WriteAllBytes(thumb, [1, 2, 3]);

        Run(dest.Path, new(), Path.Combine(data.Path, "j.txt"), lib.FilesMoved);
        lib.StartScan();
        WaitScan(lib);

        var moved = lib.All.Single();
        Assert.Equal(Path.Combine(dest.Path, "2023", "2023-05", "IMG_A.jpg"), moved.Path);
        Assert.True(lib.IsFavorite(moved));
        var newKey = Library.CacheKey(moved);
        Assert.NotEqual(oldKey, newKey);
        Assert.True(File.Exists(Path.Combine(lib.ThumbDir, newKey[..2], newKey + ".jpg")));
        Assert.False(File.Exists(thumb));
    }

    static void WaitScan(Library lib)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        Thread.Sleep(50);
        while (lib.Scanning && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.False(lib.Scanning, "scan did not finish");
    }
}
