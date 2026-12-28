using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Fototeka;

/// <summary>One object on a portable device: a file, a folder or a storage ("Internal storage", "SD card").</summary>
internal sealed record WpdObject(string Id, string Name, long Size, DateTime Modified, bool IsFolder);

/// <summary>
/// A phone / camera through the Windows Portable Devices API, opened read-only. <see cref="List"/> asks for the name,
/// size and date of every object of a folder in one request (a handful of MTP transactions for the whole folder);
/// the Shell asks file by file, ~12 ms each, a minute for a Camera folder the first time after the phone is plugged in.
/// </summary>
internal sealed class WpdDevice : IDisposable
{
    public const string Root = "DEVICE"; // WPD_DEVICE_OBJECT_ID: its children are the storages

    readonly IPortableDevice _dev;
    readonly IPortableDeviceContent _content;
    readonly IPortableDeviceProperties _props;
    readonly IPortableDeviceResources _res;
    bool _noBulk;

    WpdDevice(IPortableDevice dev)
    {
        _dev = dev;
        dev.Content(out _content);
        _content.Properties(out _props);
        _content.Transfer(out _res);
    }

    /// <param name="pnpId">the device interface path, "\\?\usb#vid_…#{6ac27878-…}"</param>
    public static WpdDevice Open(string pnpId)
    {
        var info = New<IPortableDeviceValues>(CLSID_PortableDeviceValues);
        var dev = New<IPortableDevice>(CLSID_PortableDeviceFTM);
        try
        {
            info.SetStringValue(ref CLIENT_NAME, "Fototeka");
            info.SetUnsignedIntegerValue(ref CLIENT_MAJOR_VERSION, 1);
            info.SetUnsignedIntegerValue(ref CLIENT_MINOR_VERSION, 0);
            info.SetUnsignedIntegerValue(ref CLIENT_REVISION, 0);
            info.SetUnsignedIntegerValue(ref CLIENT_SECURITY_QUALITY_OF_SERVICE, 0x00020000); // SECURITY_IMPERSONATION
            info.SetUnsignedIntegerValue(ref CLIENT_DESIRED_ACCESS, 0x80000000);               // GENERIC_READ: nothing on the device can be changed
            dev.Open(pnpId, info);
            return new WpdDevice(dev);
        }
        catch (COMException ex)
        {
            Marshal.ReleaseComObject(dev);
            throw new IOException(T("Nie można otworzyć urządzenia — czy jest odblokowane i w trybie przesyłania plików?"), ex);
        }
        finally { Marshal.ReleaseComObject(info); }
    }

    public void Dispose()
    {
        try { _dev.Close(); } catch (Exception ex) { FileOps.LogQuiet("telefon: zamknięcie połączenia", ex); }
        foreach (var o in new object[] { _res, _props, _content, _dev }) try { Marshal.ReleaseComObject(o); } catch { }
    }

    /// <summary>The objects directly in a folder (or the storages of the device, for <see cref="Root"/>).</summary>
    public List<WpdObject> List(string parentId, CancellationToken ct)
    {
        var ids = ChildIds(parentId);
        if (ids.Count == 0) return [];
        var found = new Dictionary<string, Info>();
        if (parentId != Root && !_noBulk)
        {
            try { Bulk(parentId, found, ct); }
            catch (COMException ex) { _noBulk = true; found.Clear(); FileOps.LogQuiet("telefon: lista całego folderu naraz nie działa, pliki po kolei", ex); }
        }
        var list = new List<WpdObject>(ids.Count);
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            // anything the folder request did not describe in full is asked for separately: no file is left out
            if (!found.TryGetValue(id, out var o) || !o.Complete) o = One(id);
            if (o.Name is { Length: > 0 } name) list.Add(new WpdObject(id, name, o.Size, o.Modified, o.IsFolder));
        }
        return list;
    }

    /// <summary>Copies the file's content into <paramref name="dest"/> (a new file).</summary>
    public void Read(string objectId, string dest, CancellationToken ct)
    {
        uint optimal = 0;
        var key = RESOURCE_DEFAULT;
        try { _res.GetStream(objectId, ref key, 0 /* STGM_READ */, ref optimal, out var s); Copy(s, dest, (int)optimal, ct); }
        catch (COMException ex)
        {
            throw new IOException(T("odczyt z urządzenia nie powiódł się ({0}) — czy telefon jest nadal podłączony i odblokowany?", $"0x{ex.HResult:X8}"), ex);
        }
    }

    static void Copy(IStream stream, string dest, int optimal, CancellationToken ct)
    {
        try
        {
            var buf = new byte[Math.Clamp(optimal, 256 << 10, 4 << 20)];
            using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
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

    List<string> ChildIds(string parentId)
    {
        var ids = new List<string>();
        _content.EnumObjects(0, parentId, null, out var e);
        try
        {
            var buf = new IntPtr[512];
            while (true)
            {
                uint got = 0;
                e.Next((uint)buf.Length, buf, ref got);
                for (int i = 0; i < got; i++) { ids.Add(Marshal.PtrToStringUni(buf[i]) ?? ""); Marshal.FreeCoTaskMem(buf[i]); }
                if (got < buf.Length) break;
            }
        }
        finally { Marshal.ReleaseComObject(e); }
        return ids;
    }

    /// <summary>One request for every object directly in the folder. The answers come per property (an object's name,
    /// size… in separate results), so they are put together by object id.</summary>
    void Bulk(string parentId, Dictionary<string, Info> found, CancellationToken ct)
    {
        var bulk = (IPortableDevicePropertiesBulk)_props;
        var keys = Keys();
        var cb = new BulkCallback(found);
        var format = FORMAT_ALL;
        try
        {
            bulk.QueueGetValuesByObjectFormat(ref format, parentId, 1, keys, cb, out var context);
            bulk.Start(ref context);
            if (WaitHandle.WaitAny([cb.Done, ct.WaitHandle]) == 1)
            {
                try { bulk.Cancel(ref context); } catch (Exception ex) { FileOps.LogQuiet("telefon: przerwanie listy folderu", ex); }
                cb.Done.WaitOne(TimeSpan.FromSeconds(10));
                ct.ThrowIfCancellationRequested();
            }
            if (cb.Status < 0) throw new COMException("WPD: lista folderu", cb.Status);
        }
        finally
        {
            Marshal.ReleaseComObject(keys);
            cb.Done.Dispose();
        }
        // only the folder's own children (the folder itself comes too)
        foreach (var id in found.Where(kv => kv.Value.Parent != parentId).Select(kv => kv.Key).ToList()) found.Remove(id);
    }

    Info One(string id)
    {
        var info = new Info();
        var keys = Keys();
        try
        {
            _props.GetValues(id, keys, out var v);
            try { info.Add(v); }
            finally { Marshal.ReleaseComObject(v); }
        }
        catch (COMException ex) { FileOps.LogQuiet("telefon: plik bez opisu, pominięty", ex); } // gone meanwhile: no name, left out
        finally { Marshal.ReleaseComObject(keys); }
        return info;
    }

    static IPortableDeviceKeyCollection Keys()
    {
        var c = New<IPortableDeviceKeyCollection>(CLSID_PortableDeviceKeyCollection);
        foreach (var key in new[] { OBJECT_PARENT_ID, OBJECT_NAME, OBJECT_ORIGINAL_FILE_NAME, OBJECT_SIZE, OBJECT_DATE_MODIFIED, OBJECT_CONTENT_TYPE })
        {
            var k = key;
            c.Add(ref k);
        }
        return c;
    }

    static T New<T>(Guid clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;

    /// <summary>What is known of one object so far.</summary>
    sealed class Info
    {
        public string? Parent;
        public long Size;
        public DateTime Modified = DateTime.MinValue;
        public bool IsFolder;
        string? _name, _fileName;
        bool _hasType, _hasSize;

        /// <summary>The real file name (with its extension; the display name can hide it), else the display name.</summary>
        public string? Name => _fileName is { Length: > 0 } ? _fileName : _name;
        /// <summary>Folders have no size; a file without one is asked for again.</summary>
        public bool Complete => _hasType && (IsFolder || _hasSize) && Name != null;

        public void Add(IPortableDeviceValues v)
        {
            v.GetCount(out var n);
            for (uint i = 0; i < n; i++)
            {
                v.GetAt(i, out var key, out var pv);
                try { Set(key, ref pv); }
                finally { pv.Clear(); }
            }
        }

        void Set(PropertyKey key, ref PropVariant pv)
        {
            if (key.fmtid != ObjectProps) return;
            switch (key.pid)
            {
                case 3: Parent = pv.String(); break;
                case 4: _name = pv.String(); break;
                case 12: _fileName = pv.String(); break;
                case 11 when pv.vt is VT_UI8 or VT_I8: Size = pv.data; _hasSize = true; break;
                case 11 when pv.vt is VT_UI4 or VT_I4: Size = (uint)pv.data; _hasSize = true; break;
                case 19 when pv.vt == VT_DATE:
                    // the phone's own clock time (what the Shell shows as UTC): the same value as the Shell gave before,
                    // so the backup index (path | size | date) still matches the files backed up earlier
                    var d = DateTime.FromOADate(BitConverter.Int64BitsToDouble(pv.data));
                    if (d.Year > 1970) Modified = DateTime.SpecifyKind(d, DateTimeKind.Local);
                    break;
                case 7 when pv.vt == VT_CLSID && pv.data != 0:
                    var type = Marshal.PtrToStructure<Guid>((IntPtr)pv.data);
                    IsFolder = type == CONTENT_TYPE_FOLDER || type == CONTENT_TYPE_FUNCTIONAL_OBJECT;
                    _hasType = true;
                    break;
            }
        }
    }

    [ComVisible(true)]
    sealed class BulkCallback(Dictionary<string, Info> found) : IPortableDevicePropertiesBulkCallback
    {
        public readonly ManualResetEvent Done = new(false);
        public int Status;

        public void OnStart(ref Guid context) { }

        public void OnProgress(ref Guid context, IPortableDeviceValuesCollection results)
        {
            try
            {
                results.GetCount(out var n);
                for (uint i = 0; i < n; i++)
                {
                    results.GetAt(i, out var v);
                    try
                    {
                        var idKey = OBJECT_ID;
                        v.GetStringValue(ref idKey, out var id);
                        lock (found)
                        {
                            if (!found.TryGetValue(id, out var info)) found[id] = info = new Info();
                            info.Add(v);
                        }
                    }
                    catch (COMException ex) { FileOps.LogQuiet("telefon: wynik bez numeru pliku", ex); } // a result without an object id: the object is asked for separately
                    finally { Marshal.ReleaseComObject(v); }
                }
            }
            finally { Marshal.ReleaseComObject(results); }
        }

        public void OnEnd(ref Guid context, int hrStatus)
        {
            Status = hrStatus;
            try { Done.Set(); } catch (ObjectDisposedException) { }
        }
    }

    // ---- WPD constants (PortableDevice.h) ----

    static readonly Guid CLSID_PortableDeviceFTM = new("f7c0039a-4762-488a-b4b3-760ef9a1ba9b");
    static readonly Guid CLSID_PortableDeviceValues = new("0c15d503-d017-47ce-9016-7b3f978721cc");
    static readonly Guid CLSID_PortableDeviceKeyCollection = new("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
    static readonly Guid ObjectProps = new("ef6b490d-5cd8-437a-affc-da8b60ee4a3c");
    static readonly Guid ClientProps = new("204d9f0c-2292-4080-9f42-40664e70f859");
    static readonly Guid CONTENT_TYPE_FOLDER = new("27e2e392-a111-48e0-ab0c-e17705a05f85");
    static readonly Guid CONTENT_TYPE_FUNCTIONAL_OBJECT = new("99ed0160-17ff-4c44-9d98-1d7a6f941921");
    static Guid FORMAT_ALL = new("c1f62eb2-4bb3-479c-9cfa-05b5f3a57b22");
    static PropertyKey OBJECT_ID = new(ObjectProps, 2), OBJECT_PARENT_ID = new(ObjectProps, 3), OBJECT_NAME = new(ObjectProps, 4),
        OBJECT_CONTENT_TYPE = new(ObjectProps, 7), OBJECT_SIZE = new(ObjectProps, 11), OBJECT_ORIGINAL_FILE_NAME = new(ObjectProps, 12),
        OBJECT_DATE_MODIFIED = new(ObjectProps, 19);
    static PropertyKey CLIENT_NAME = new(ClientProps, 2), CLIENT_MAJOR_VERSION = new(ClientProps, 3), CLIENT_MINOR_VERSION = new(ClientProps, 4),
        CLIENT_REVISION = new(ClientProps, 5), CLIENT_SECURITY_QUALITY_OF_SERVICE = new(ClientProps, 8), CLIENT_DESIRED_ACCESS = new(ClientProps, 9);
    static PropertyKey RESOURCE_DEFAULT = new(new Guid("e81e79be-34f0-41bf-b53f-f1a06ae87842"), 0);
    const ushort VT_I4 = 3, VT_DATE = 7, VT_UI4 = 19, VT_I8 = 20, VT_UI8 = 21, VT_LPWSTR = 31, VT_CLSID = 72;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort vt;
        ushort r1, r2, r3;
        public long data;
        public IntPtr data2;
        public readonly string? String() => vt == VT_LPWSTR && data != 0 ? Marshal.PtrToStringUni((IntPtr)data) : null;
        public void Clear() => PropVariantClear(ref this);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);
    }

    // ---- WPD COM interfaces (only the methods used, in vtable order) ----

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string pnpDeviceId, IPortableDeviceValues clientInfo);
        void SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
        void Content(out IPortableDeviceContent content);
        void Capabilities(out IntPtr capabilities);
        void Cancel();
        void Close();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parentObjectId, IPortableDeviceValues? filter, out IEnumPortableDeviceObjectIDs e);
        void Properties(out IPortableDeviceProperties properties);
        void Transfer(out IPortableDeviceResources resources);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumPortableDeviceObjectIDs
    {
        [PreserveSig] int Next(uint cObjects, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] objIds, ref uint fetched);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceProperties
    {
        void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IPortableDeviceKeyCollection keys);
        void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, out IPortableDeviceValues attributes);
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string objectId, IPortableDeviceKeyCollection keys, out IPortableDeviceValues values);
    }

    [ComImport, Guid("482b05c0-4056-44ed-9e0f-5e23b009da93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevicePropertiesBulk
    {
        void QueueGetValuesByObjectList(IntPtr objectIds, IPortableDeviceKeyCollection keys, IPortableDevicePropertiesBulkCallback callback, out Guid context);
        void QueueGetValuesByObjectFormat(ref Guid format, [MarshalAs(UnmanagedType.LPWStr)] string parentObjectId, uint depth,
            IPortableDeviceKeyCollection keys, IPortableDevicePropertiesBulkCallback callback, out Guid context);
        void QueueSetValuesByObjectList(IntPtr values, IPortableDevicePropertiesBulkCallback callback, out Guid context);
        void Start(ref Guid context);
        void Cancel(ref Guid context);
    }

    [ComImport, Guid("9deacb80-11e8-40e3-a9f3-f557986a7845"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevicePropertiesBulkCallback
    {
        void OnStart(ref Guid context);
        void OnProgress(ref Guid context, IPortableDeviceValuesCollection results);
        void OnEnd(ref Guid context, int hrStatus);
    }

    [ComImport, Guid("6e3f2d79-4e07-48c4-8208-d8c2e5af4a99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceValuesCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, out IPortableDeviceValues values);
    }

    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceResources
    {
        void GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IPortableDeviceKeyCollection keys);
        void GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, out IPortableDeviceValues attributes);
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, uint mode, ref uint optimalBufferSize, out IStream stream);
    }

    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceKeyCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void Add(ref PropertyKey key);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceValues
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetStringValue(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetStringValue(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
        void SetUnsignedIntegerValue(ref PropertyKey key, uint value);
    }
}
