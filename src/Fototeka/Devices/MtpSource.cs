using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Fototeka;

/// <summary>
/// Phone / camera over MTP, through the Windows Shell (the same view as in Explorer): enumerate with Shell.Application,
/// read files as streams, delete with IFileOperation. Must be used on an STA thread (the backup job runs on one).
/// </summary>
/// <summary>The phone is connected but shows no storage: locked, or not in "file transfer" mode (yet).</summary>
public sealed class DeviceLockedException() : IOException(MtpSource.Locked);

public sealed class MtpSource(string devicePath) : IMediaSource, IDisposable
{
    // Folders that never hold the user's photos but can be huge on phones.
    internal static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase) { "Android", "LOST.DIR", "System Volume Information" };

    /// <summary>A locked phone shows no storage over MTP (an automatic backup on plugging in would find nothing, silently).</summary>
    internal static string Locked => T("Telefon nie udostępnia swojej pamięci — odblokuj go (i wybierz „Przesyłanie plików”), potem uruchom backup jeszcze raz.");

    static dynamic NewShell() => Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;

    /// <summary>Devices without a drive letter in "This PC" (portable devices).</summary>
    public static List<DeviceInfo> ListDevices()
    {
        var list = new List<DeviceInfo>();
        // called every few seconds: every COM object is released here, not left to pile up until some GC
        object? shell = null, pc = null, items = null;
        try
        {
            shell = NewShell();
            pc = ((dynamic)shell).NameSpace(17); // ssfDRIVES = This PC
            if (pc == null) return list;
            items = ((dynamic)pc).Items();
            int n = ((dynamic)items).Count;
            for (int i = 0; i < n; i++)
            {
                object? itObj = ((dynamic)items).Item(i);
                if (itObj == null) continue;
                try
                {
                    dynamic it = itObj;
                    bool fs = it.IsFileSystem;
                    string path = it.Path ?? "";
                    // portable devices: "::{20D04FE0-…}\\\?\usb#vid_…#{6ac27878-a6fa-4155-ba85-f98f491d4f33}" (WPD)
                    if (fs || !path.StartsWith("::", StringComparison.Ordinal) || !path.Contains(@"\\?\", StringComparison.Ordinal)) continue;
                    string name = it.Name ?? T("Urządzenie");
                    list.Add(new DeviceInfo("mtp:" + path.ToLowerInvariant(), name, DeviceInfo.Phone, path));
                }
                finally { ShellInterop.Release(itObj); }
            }
            return list;
        }
        finally
        {
            ShellInterop.Release(items);
            ShellInterop.Release(pc);
            ShellInterop.Release(shell);
        }
    }

    /// <summary>Lazily yields the photos/videos (so the UI can show how many were found while the phone is being scanned).</summary>
    public IEnumerable<SourceFile> Enumerate(string scope, CancellationToken ct)
    {
        dynamic shell = NewShell();
        object? devObj = shell.NameSpace(devicePath);
        if (devObj == null) throw new IOException(T("Nie można otworzyć urządzenia — czy jest odblokowane i w trybie przesyłania plików?"));
        int found = 0;
        // top level = storages ("Internal shared storage", "SD card", or directly folders on some cameras)
        var storages = Children(devObj, foldersOnly: true).ToList();
        if (storages.Count == 0) throw new DeviceLockedException();
        foreach (var (storage, storageName) in storages)
        {
            ct.ThrowIfCancellationRequested();
            object? start = storage;
            string prefix = Backup.Safe(storageName);
            if (scope != BackupScope.All)
            {
                start = null;
                foreach (var (sub, subName) in Children((object)storage.GetFolder, foldersOnly: true))
                    if (subName.Equals("DCIM", StringComparison.OrdinalIgnoreCase)) { start = sub; prefix += "\\" + subName; break; }
                if (start == null) continue;
            }
            foreach (var f in Walk((object)((dynamic)start).GetFolder, prefix, ct)) { found++; yield return f; }
        }
        if (found == 0 && scope != BackupScope.All)
        {
            // some cameras expose DCIM at the top level
            foreach (var (sub, subName) in Children(devObj, foldersOnly: true))
                if (subName.Equals("DCIM", StringComparison.OrdinalIgnoreCase))
                    foreach (var f in Walk((object)((dynamic)sub).GetFolder, subName, ct)) yield return f;
        }
    }

    // Shell items of the files found by Enumerate, by handle. Their FolderItem.Path (an MTP object-id path) is not accepted
    // by SHCreateItemFromParsingName (E_INVALIDARG), so files are opened from the FolderItem itself (via its PIDL).
    readonly Dictionary<string, object> _items = new();

    /// <summary>Releases the phone's COM objects collected while listing (one per file) when the job ends.</summary>
    public void Dispose()
    {
        foreach (var o in _items.Values) try { Marshal.ReleaseComObject(o); } catch { }
        _items.Clear();
    }

    IEnumerable<SourceFile> Walk(object folder, string rel, CancellationToken ct)
    {
        foreach (var (it, display) in Children(folder, foldersOnly: false))
        {
            ct.ThrowIfCancellationRequested();
            bool isFolder = it.IsFolder;
            if (isFolder)
            {
                if (display.StartsWith('.') || SkipFolders.Contains(display)) continue; // .thumbnails, .trashed…
                foreach (var f in Walk((object)it.GetFolder, rel + "\\" + Backup.Safe(display), ct)) yield return f;
                continue;
            }
            // The display name hides the extension when Explorer is set to hide extensions: use the real file name.
            string name = display;
            try { if (it.ExtendedProperty("System.FileName") is string fn && fn.Length > 0) name = fn; } catch (Exception ex) { FileOps.LogQuiet("telefon: nazwa pliku", ex); }
            if (!Library.IsMedia(name)) continue;
            long size = 0;
            try { size = Convert.ToInt64(it.ExtendedProperty("System.Size") ?? 0); } catch (Exception ex) { FileOps.LogQuiet("telefon: rozmiar pliku", ex); }
            string handle = (string)it.Path;
            _items[handle] = (object)it;
            yield return new SourceFile(rel + "\\" + name, Backup.Safe(name), size, Modified(it), handle);
        }
    }

    /// <summary>Phones report System.DateModified in UTC; FolderItem.ModifyDate is often empty (1899) over MTP.</summary>
    static DateTime Modified(dynamic it)
    {
        try
        {
            if (it.ExtendedProperty("System.DateModified") is DateTime d && d.Year > 1970)
                return DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime();
        }
        catch (Exception logEx) { FileOps.LogQuiet("data pliku z urządzenia", logEx); }
        try
        {
            DateTime m = it.ModifyDate;
            if (m.Year > 1970) return m;
        }
        catch (Exception logEx) { FileOps.LogQuiet("data pliku z urządzenia (zapas)", logEx); }
        return DateTime.MinValue;
    }

    static IEnumerable<(dynamic Item, string Name)> Children(object? folderObj, bool foldersOnly)
    {
        if (folderObj == null) yield break;
        dynamic folder = folderObj;
        dynamic items = folder.Items();
        int n = items.Count;
        for (int i = 0; i < n; i++)
        {
            dynamic it = items.Item(i);
            if (it == null) continue;
            if (foldersOnly && !(bool)it.IsFolder) continue;
            yield return (it, (string)(it.Name ?? ""));
        }
    }

    public void CopyTo(SourceFile file, string destPath, CancellationToken ct)
    {
        var item = CreateItem(file.Handle);
        try
        {
            item.BindToHandler(IntPtr.Zero, BHID_Stream, typeof(IStream).GUID, out var obj);
            var stream = (IStream)obj;
            try
            {
                using var output = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
                var buf = new byte[1 << 20];
                IntPtr readPtr = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        stream.Read(buf, buf.Length, readPtr);
                        int read = Marshal.ReadInt32(readPtr);
                        if (read <= 0) break;
                        output.Write(buf, 0, read);
                    }
                }
                finally { Marshal.FreeHGlobal(readPtr); }
            }
            finally { Marshal.ReleaseComObject(stream); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    /// <summary>Deletes the file on the device (phones have no Recycle Bin; called only after the copy was verified).</summary>
    public void Delete(SourceFile file)
    {
        var item = CreateItem(file.Handle);
        var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation)!)!;
        try
        {
            op.SetOperationFlags(FOF_NO_UI);
            op.DeleteItem(item, IntPtr.Zero);
            op.PerformOperations();
            if (op.GetAnyOperationsAborted()) throw new IOException(T("nie udało się usunąć z urządzenia"));
        }
        finally
        {
            Marshal.ReleaseComObject(op);
            Marshal.ReleaseComObject(item);
        }
    }

    ShellInterop.IShellItem CreateItem(string handle)
    {
        var iid = typeof(ShellInterop.IShellItem).GUID;
        if (_items.TryGetValue(handle, out var folderItem))
        {
            int h = ShellInterop.SHGetIDListFromObject(folderItem, out var pidl);
            if (h == 0)
            {
                try
                {
                    h = ShellInterop.SHCreateItemFromIDList(pidl, ref iid, out var fromPidl);
                    if (h == 0) return (ShellInterop.IShellItem)fromPidl;
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        int hr = ShellInterop.SHCreateItemFromParsingName(handle, IntPtr.Zero, ref iid, out var item);
        if (hr != 0) throw new IOException(T("Plik nie jest już dostępny na urządzeniu."), hr);
        return (ShellInterop.IShellItem)item;
    }

    static readonly Guid BHID_Stream = new("1CEBB3AB-7C10-499a-A417-92CA16C4CB83");
    static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    const uint FOF_NO_UI = 0x0614; // silent, no confirmation, no error UI, no confirm-mkdir

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IntPtr pfops, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        void SetProgressDialog(IntPtr popd);
        void SetProperties(IntPtr pproparray);
        void SetOwnerWindow(IntPtr hwndOwner);
        void ApplyPropertiesToItem(ShellInterop.IShellItem psiItem);
        void ApplyPropertiesToItems(IntPtr punkItems);
        void RenameItem(ShellInterop.IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        void RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void MoveItem(ShellInterop.IShellItem psiItem, ShellInterop.IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        void MoveItems(IntPtr punkItems, ShellInterop.IShellItem psiDestinationFolder);
        void CopyItem(ShellInterop.IShellItem psiItem, ShellInterop.IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszCopyName, IntPtr pfopsItem);
        void CopyItems(IntPtr punkItems, ShellInterop.IShellItem psiDestinationFolder);
        void DeleteItem(ShellInterop.IShellItem psiItem, IntPtr pfopsItem);
        void DeleteItems(IntPtr punkItems);
        void NewItem(ShellInterop.IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IntPtr pfopsItem);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }
}
