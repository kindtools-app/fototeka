namespace Fototeka;

/// <summary>
/// Phone / camera over MTP for "copy" backups, through the Windows Portable Devices API (<see cref="WpdDevice"/>),
/// opened read-only. Lists the same files as <see cref="MtpSource"/> with the same paths, sizes and dates (so the
/// backup index of earlier runs still matches), but a whole folder per request instead of file by file.
/// "Move" backups use <see cref="MtpSource"/>: this source can't delete.
/// </summary>
public sealed class WpdSource(string devicePath) : IMediaSource, IDisposable
{
    WpdDevice? _dev;

    WpdDevice Dev => _dev ??= WpdDevice.Open(PnpId(devicePath));

    /// <summary>The device interface path inside the Shell path of a phone ("::{20D04FE0-…}\\\?\usb#…", MtpSource.ListDevices).</summary>
    internal static string PnpId(string shellPath)
    {
        int i = shellPath.IndexOf(@"\\?\", StringComparison.Ordinal);
        return i >= 0 ? shellPath[i..] : shellPath;
    }

    public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct)
    {
        var dev = Dev;
        int found = 0;
        var top = dev.List(WpdDevice.Root, ct);
        if (!top.Any(o => o.IsFolder)) throw new IOException(MtpSource.Locked);
        // top level = storages ("Internal shared storage", "SD card")
        foreach (var storage in top.Where(o => o.IsFolder))
        {
            ct.ThrowIfCancellationRequested();
            var start = storage;
            string prefix = Backup.Safe(storage.Name);
            if (scope != BackupScope.All)
            {
                var dcim = dev.List(storage.Id, ct).FirstOrDefault(o => o.IsFolder && IsDcim(o));
                if (dcim == null) continue;
                start = dcim;
                prefix += "\\" + dcim.Name;
            }
            foreach (var f in Walk(dev, start.Id, prefix, ct)) { found++; yield return f; }
        }
        if (found == 0 && scope != BackupScope.All)
        {
            // some cameras expose DCIM at the top level
            foreach (var dcim in top.Where(o => o.IsFolder && IsDcim(o)))
                foreach (var f in Walk(dev, dcim.Id, dcim.Name, ct)) yield return f;
        }
    }

    static bool IsDcim(WpdObject o) => o.Name.Equals("DCIM", StringComparison.OrdinalIgnoreCase);

    IEnumerable<SourceFile> Walk(WpdDevice dev, string folderId, string rel, CancellationToken ct)
    {
        var items = dev.List(folderId, ct);
        // the files first: they are copied as they are found, while the subfolders are still unread
        foreach (var it in items)
            if (!it.IsFolder && Library.IsMedia(it.Name))
                yield return new SourceFile(rel + "\\" + it.Name, Backup.Safe(it.Name), it.Size, it.Modified, it.Id);
        foreach (var it in items)
        {
            if (!it.IsFolder || it.Name.StartsWith('.') || MtpSource.SkipFolders.Contains(it.Name)) continue; // .thumbnails, .trashed, Android…
            ct.ThrowIfCancellationRequested();
            foreach (var f in Walk(dev, it.Id, rel + "\\" + Backup.Safe(it.Name), ct)) yield return f;
        }
    }

    public void CopyTo(SourceFile file, string destPath, CancellationToken ct) => Dev.Read(file.Handle, destPath, ct);

    public void Delete(SourceFile file) =>
        throw new InvalidOperationException(T("Urządzenie jest otwarte tylko do odczytu (kopia bez przenoszenia)."));

    public void Dispose() => _dev?.Dispose();
}
