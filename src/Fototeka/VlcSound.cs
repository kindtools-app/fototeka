using System.Runtime.InteropServices;

namespace Fototeka;

/// <summary>
/// The mute of VLC's sound in the Windows mixer (this program's line there). libvlc has a sound output only while a
/// video plays: between videos it ignores MediaPlayer.Mute without a word, so a video could neither start muted nor
/// give the mute back after its end. Windows keeps the setting itself, also between videos and after the program is closed.
/// </summary>
internal static class VlcSound
{
    /// <summary>The audio session VLC 3 plays in (a constant of its mmdevice output).</summary>
    static readonly Guid Session = new("4533F59D-59EE-00C6-ADB2-C68B501A6655");

    /// <summary>false also when there is no sound device.</summary>
    public static bool Muted => Do(v => { Marshal.ThrowExceptionForHR(v.GetMute(out var m)); return m; });

    /// <summary>false = not set: there is no sound device.</summary>
    public static bool Mute(bool on) => Do(v => { Marshal.ThrowExceptionForHR(v.SetMute(on, 0)); return true; });

    static bool Do(Func<ISimpleAudioVolume, bool> use)
    {
        try
        {
            var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Marshal.ThrowExceptionForHR(devices.GetDefaultAudioEndpoint(0, 0, out var device)); // eRender, eConsole: as VLC
            var iid = typeof(IAudioSessionManager).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out var manager));
            var session = Session;
            Marshal.ThrowExceptionForHR(((IAudioSessionManager)manager).GetSimpleAudioVolume(ref session, 0, out var volume));
            return use(volume);
        }
        catch (Exception ex) { FileOps.LogQuiet("wyciszenie filmu w Windows", ex); return false; }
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

    [ComImport, Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager
    {
        [PreserveSig] int GetAudioSessionControl(nint session, int flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid session, int flags, out ISimpleAudioVolume volume);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, nint context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
