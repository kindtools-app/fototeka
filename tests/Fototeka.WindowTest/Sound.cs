using System.Runtime.InteropServices;

namespace Fototeka.WindowTest;

/// <summary>Whether Windows has a program's sound muted (its line in the volume mixer). Windows remembers that after the
/// program is closed, so a mute left behind would silence every later video.</summary>
static class Sound
{
    /// <summary>null = the program has no sound of its own yet, or there is no sound device.</summary>
    public static bool? Muted(int pid)
    {
        try
        {
            var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0) return null;
            var id = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref id, 23, 0, out var o) != 0) return null;
            if (((IAudioSessionManager2)o).GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out var n) != 0) return null;
            bool? muted = null;
            for (int i = 0; i < n; i++)
            {
                if (sessions.GetSession(i, out var s) != 0 || s is not IAudioSessionControl2 c || c.GetProcessId(out var p) != 0 || p != pid) continue;
                if (((ISimpleAudioVolume)s).GetMute(out var m) == 0) muted = (muted ?? false) || m;
            }
            return muted;
        }
        catch (COMException) { return null; }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint id, int flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint id, int flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl first: only the order counts, these are never called
        void GetState(); void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam(); void Register(); void Unregister();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out int pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        void SetMasterVolume(); void GetMasterVolume(); void SetMute();
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
