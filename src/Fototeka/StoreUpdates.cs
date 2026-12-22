using System.Runtime.InteropServices;

namespace Fototeka;

/// <summary>
/// Asks the Microsoft Store whether it has a newer version of this package (Windows.Services.Store.StoreContext).
/// Called through the raw interfaces: the ready-made .NET projection would add a 25 MB library for this one question.
/// Slot numbers are the methods' places in the interfaces, from the Windows SDK (winmd).
/// </summary>
public static unsafe class StoreUpdates
{
    /// <summary>What the Store said. Version: the new one, or null when the Store does not tell.</summary>
    public sealed record Answer(bool Available, Version? Version);

    const string OurPackage = "Kindtools.KindtoolsFototeka_";

    /// <summary>The page of Fototeka in the Store app (Store ID 9PFL0DP0GBS6), with its Update button.</summary>
    public const string Page = "ms-windows-store://pdp/?ProductId=9PFL0DP0GBS6";

    /// <summary>This program runs from its own Store package (not merely started by another packaged program).</summary>
    public static bool Supported => AppPackage.FullName?.StartsWith(OurPackage, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Throws when the Store can't be asked (no network, Store switched off…).</summary>
    public static Task<Answer> AskAsync() => Task.Run(Ask); // a pool thread: waiting must not hold the window

    static Answer Ask()
    {
        nint name = 0, statics = 0, context = 0, op = 0, info = 0, list = 0;
        try
        {
            const string cls = "Windows.Services.Store.StoreContext";
            Check(WindowsCreateString(cls, cls.Length, out name));
            Check(RoGetActivationFactory(name, new Guid("9c06ee5f-15c0-4e72-9330-d6191cebd19c"), out statics)); // IStoreContextStatics
            context = Get(statics, 6);                                    // GetDefault
            op = Get(context, 23);                                        // GetAppAndOptionalStorePackageUpdatesAsync
            Check(Marshal.QueryInterface(op, new Guid("00000036-0000-0000-c000-000000000046"), out info)); // IAsyncInfo
            int status = 0; // 0 started, 1 completed, 2 cancelled, 3 error
            for (var until = Environment.TickCount64 + 60_000; ; Thread.Sleep(100))
            {
                Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 7))(info, &status));
                if (status != 0) break;
                if (Environment.TickCount64 > until)
                {
                    ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, 9))(info); // Cancel
                    throw new TimeoutException("Sklep nie odpowiedział w 60 s");
                }
            }
            if (status != 1)
            {
                int error = 0;
                ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 8))(info, &error); // ErrorCode
                throw new COMException("Sklep nie odpowiedział", error);
            }
            list = Get(op, 8);                                            // GetResults: IVectorView<StorePackageUpdate>
            uint count = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(list, 7))(list, &count)); // Size
            Version? version = null;
            for (uint i = 0; i < count; i++)
                if (VersionOf(list, i) is { } v && (version == null || v > version)) version = v;
            return new Answer(count > 0, version);
        }
        finally
        {
            foreach (var p in new[] { list, info, op, context, statics }) if (p != 0) Marshal.Release(p);
            if (name != 0) WindowsDeleteString(name);
        }
    }

    /// <summary>The version of one update, or null when it can't be read (the update is there all the same).</summary>
    static Version? VersionOf(nint list, uint i)
    {
        nint update = 0, package = 0, id = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(list, 6))(list, i, &update)); // GetAt
            package = Get(update, 6);                                     // Package
            id = Get(package, 6);                                         // Id
            PackageVersion v;
            Check(((delegate* unmanaged[Stdcall]<nint, PackageVersion*, int>)Slot(id, 7))(id, &v)); // Version
            return new Version(v.Major, v.Minor, v.Build);
        }
        catch (Exception ex) { FileOps.LogQuiet("wersja aktualizacji ze Sklepu", ex); return null; }
        finally { foreach (var p in new[] { id, package, update }) if (p != 0) Marshal.Release(p); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PackageVersion { public ushort Major, Minor, Build, Revision; }

    static nint Slot(nint o, int i) => (*(nint**)o)[i];

    /// <summary>A method that only gives back an object.</summary>
    static nint Get(nint o, int slot)
    {
        nint r = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(o, slot))(o, &r));
        return r != 0 ? r : throw new InvalidOperationException("Sklep: pusta odpowiedź");
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out nint h);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(nint h);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint cls, in Guid iid, out nint factory);
}
