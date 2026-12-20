namespace Fototeka;

/// <summary>Device with a drive letter: SD card, USB stick / disk, camera in mass-storage mode.</summary>
public sealed class DriveSource(string root) : IMediaSource
{
    static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    public string? LocalRoot => root;

    /// <summary>A folder whose files are never listed (the backup destination; Backup.Run refuses one on the device
    /// anyway — this keeps our own copies out even if that check is ever bypassed).</summary>
    public string? Exclude { get; set; }

    public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct)
    {
        var start = root;
        if (scope != BackupScope.All)
        {
            var dcim = Path.Combine(root, "DCIM");
            if (Directory.Exists(dcim)) start = dcim;
        }
        var exclude = Exclude;
        foreach (var f in Directory.EnumerateFiles(start, "*", Opts))
        {
            ct.ThrowIfCancellationRequested();
            if (!Library.IsMedia(f)) continue;
            var rel = Path.GetRelativePath(root, f);
            // our temp folder at any depth (it is hidden, but FAT cards / other tools may lose the attribute)
            if (rel.Split('\\').Any(part => part.Equals(Backup.TempFolder, StringComparison.OrdinalIgnoreCase))) continue;
            if (exclude != null && Backup.IsInside(f, exclude)) continue;
            var fi = new FileInfo(f);
            yield return new SourceFile(rel, fi.Name, fi.Length, fi.LastWriteTime, f);
        }
    }

    public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
    {
        using var input = new FileStream(file.Handle, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var output = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        input.CopyToAsync(output, 1 << 20, ct).GetAwaiter().GetResult();
    }

    public void Delete(SourceFile file) => File.Delete(file.Handle);
}
