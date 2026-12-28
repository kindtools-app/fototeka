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
            if (!listing.Wait(TimeSpan.FromSeconds(15)))
            {
                FileOps.LogQuiet("lista telefonów", new TimeoutException("Windows nie odpowiada od 15 s"));
                lock (_lock) return [.. _lastPhones];
            }
            var phones = listing.Result;
            lock (_lock) _lastPhones = phones;
            return [.. phones];
        }
        catch (Exception ex) { FileOps.LogQuiet("lista telefonów", ex.InnerException ?? ex); return []; } /* shell error: try next time */
    }

    /// <summary>A phone is read through WPD (fast listing, opened read-only) when copying; moving keeps the Shell
    /// (MtpSource), whose deleting from the phone is the tested one.</summary>
    public IMediaSource Open(DeviceInfo device, bool forMove) =>
        device.IsDrive ? new DriveSource(device.Root) : forMove ? new MtpSource(device.Root) : new WpdSource(device.Root);

    // Fixed disks checked for a camera's DCIM folder, by root ("E:\\"): looked at once, again only when the set of drive
    // letters changes (a disk plugged in or out). An external USB disk is "fixed" too: asking it every few seconds would keep
    // it from sleeping, or wake it up. Guarded by _drivesLock.
    readonly object _drivesLock = new();
    readonly Dictionary<string, bool> _fixedCamera = new(StringComparer.OrdinalIgnoreCase);
    uint _driveMask;

    List<DeviceInfo> Drives()
    {
        var list = new List<DeviceInfo>();
        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        lock (_drivesLock)
        {
            uint mask = GetLogicalDrives(); // only asks Windows which letters exist, touches no disk
            if (mask != _driveMask) { _fixedCamera.Clear(); _driveMask = mask; }
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)) continue;
                    // the type first: it costs nothing, while asking a network drive or a DVD drive whether it is ready can
                    // take seconds (or spin the disc up)
                    var type = d.DriveType;
                    if (type is not (DriveType.Removable or DriveType.Fixed)) continue;
                    bool camera;
                    if (type == DriveType.Fixed)
                    {
                        // any other disk counts only when it looks like a camera card (has DCIM)
                        if (!_fixedCamera.TryGetValue(d.Name, out camera))
                            _fixedCamera[d.Name] = camera = d.IsReady && Directory.Exists(Path.Combine(d.Name, "DCIM"));
                        if (!camera) continue;
                    }
                    if (!d.IsReady) continue;
                    camera = type == DriveType.Fixed || Directory.Exists(Path.Combine(d.Name, "DCIM"));
                    uint serial = VolumeSerial(d.Name);
                    // a card without a label: the name in the program's language, the id with the Polish words it always had
                    // (devices.json of earlier versions knows the card by it: its settings and dates must stay with it)
                    bool unlabeled = string.IsNullOrWhiteSpace(d.VolumeLabel);
                    var idLabel = unlabeled ? (camera ? "Karta aparatu" : "Dysk wymienny") : d.VolumeLabel;
                    var label = unlabeled ? (camera ? T("Karta aparatu") : T("Dysk wymienny")) : d.VolumeLabel;
                    var letter = d.Name.TrimEnd('\\');
                    // id: volume serial number (same card in another USB port / with another letter = same device)
                    list.Add(new DeviceInfo($"drive:{serial:X8}:{idLabel}", label, DeviceInfo.Drive, d.RootDirectory.FullName, letter));
                }
                catch (Exception ex) { FileOps.LogQuiet("lista dysków i kart", ex); } /* removed meanwhile */
            }
        }
        return list;
    }

    [DllImport("kernel32.dll")]
    static extern uint GetLogicalDrives();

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
