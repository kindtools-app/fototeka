using System.Runtime.InteropServices;
using System.Text;

namespace Fototeka;

/// <summary>
/// Finds devices photos can be backed up from:
/// drives with a letter (SD cards, USB sticks/disks, cameras as mass storage), and phones / cameras connected over MTP/PTP
/// (Android "File transfer", iPhone), which Windows shows under "This PC" without a drive letter.
/// </summary>
public sealed class WindowsDeviceProvider : IDeviceProvider
{
    public List<DeviceInfo> List()
    {
        var list = Drives();
        list.AddRange(Phones());
        return list;
    }

    readonly object _lock = new();
    Task<List<DeviceInfo>>? _listing;   // the Shell listing in progress (its STA thread can't be stopped)
    List<DeviceInfo> _lastPhones = [];

    /// <summary>
    /// Phones from the Shell, on an STA thread. When the Shell hangs (it does with some phones), that thread can't be
    /// stopped: no new one is started while it still runs, and the phones seen last time are reported meanwhile — so
    /// hung threads don't pile up, and a phone does not look unplugged (and backed up again when it "reappears").
    /// </summary>
    List<DeviceInfo> Phones()
    {
        Task<List<DeviceInfo>> listing;
        lock (_lock)
        {
            if (_listing == null || _listing.IsCompleted) _listing = Sta.RunAsync(MtpSource.ListDevices);
            listing = _listing;
        }
        try
        {
            if (!listing.Wait(TimeSpan.FromSeconds(15))) { lock (_lock) return [.. _lastPhones]; }
            var phones = listing.Result;
            lock (_lock) _lastPhones = phones;
            return [.. phones];
        }
        catch { return []; } /* shell error: try next time */
    }

    /// <summary>A phone is read through WPD (fast listing, opened read-only) when copying; moving keeps the Shell
    /// (MtpSource), whose deleting from the phone is the tested one.</summary>
    public IMediaSource Open(DeviceInfo device, bool forMove) =>
        device.IsDrive ? new DriveSource(device.Root) : forMove ? new MtpSource(device.Root) : new WpdSource(device.Root);

    static List<DeviceInfo> Drives()
    {
        var list = new List<DeviceInfo>();
        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)) continue;
                // removable media, or any other disk that looks like a camera card (has DCIM)
                bool camera = Directory.Exists(Path.Combine(d.Name, "DCIM"));
                if (d.DriveType != DriveType.Removable && !(camera && d.DriveType == DriveType.Fixed)) continue;
                uint serial = VolumeSerial(d.Name);
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (camera ? "Karta aparatu" : "Dysk wymienny") : d.VolumeLabel;
                var letter = d.Name.TrimEnd('\\');
                // id: volume serial number (same card in another USB port / with another letter = same device)
                list.Add(new DeviceInfo($"drive:{serial:X8}:{label}", label, DeviceInfo.Drive, d.RootDirectory.FullName, letter));
            }
            catch { /* removed meanwhile */ }
        }
        return list;
    }

    static uint VolumeSerial(string root)
    {
        var name = new StringBuilder(261);
        var fs = new StringBuilder(261);
        return GetVolumeInformation(root, name, name.Capacity, out uint serial, out _, out _, fs, fs.Capacity) ? serial : 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformation(string root, StringBuilder volumeName, int volumeNameSize, out uint serial,
        out uint maxComponentLength, out uint flags, StringBuilder fsName, int fsNameSize);
}
