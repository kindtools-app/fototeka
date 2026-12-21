using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace Fototeka;

// Reading the metadata of one file: date taken, GPS, camera, orientation, size, video length, motion photo flag.
public sealed partial class Library
{
    static bool Sane(DateTime d) => d.Year >= 1971 && d <= DateTime.Now.AddYears(1);

    static string Fmt(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    internal static Meta ReadMeta(string path, long size, long mtime)
    {
        string? taken = null, fallbackTaken = null, make = null, model = null;
        double? lat = null, lon = null;
        int or = 1, w = 0, h = 0;
        try
        {
            foreach (var d in ImageMetadataReader.ReadMetadata(path))
            {
                switch (d)
                {
                    case ExifSubIfdDirectory sub:
                        if (taken == null &&
                            (sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt) ||
                             sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out dt)) && Sane(dt))
                            taken = Fmt(dt);
                        if (w == 0 && sub.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out var ww) &&
                            sub.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out var hh))
                        { w = ww; h = hh; }
                        break;
                    case ExifIfd0Directory ifd0:
                        make ??= ifd0.GetString(ExifDirectoryBase.TagMake)?.Trim('\0', ' ');
                        model ??= ifd0.GetString(ExifDirectoryBase.TagModel)?.Trim('\0', ' ');
                        if (ifd0.TryGetInt32(ExifDirectoryBase.TagOrientation, out var o)) or = o;
                        // a TIFF keeps the picture's size here (in a JPEG / HEIC these tags may be left over from before an edit)
                        if (w == 0 && IsTiff(path) && ifd0.TryGetInt32(ExifDirectoryBase.TagImageWidth, out var iw) &&
                            ifd0.TryGetInt32(ExifDirectoryBase.TagImageHeight, out var ih) && iw > 0 && ih > 0)
                        { w = iw; h = ih; }
                        if (fallbackTaken == null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt0) && Sane(dt0))
                            fallbackTaken = Fmt(dt0);
                        break;
                    case GpsDirectory gps:
                        if (gps.GetGeoLocation() is { } g && !g.IsZero && !double.IsNaN(g.Latitude) && !double.IsNaN(g.Longitude)
                            && Math.Abs(g.Latitude) <= 90 && Math.Abs(g.Longitude) <= 180)
                        { lat = Math.Round(g.Latitude, 6); lon = Math.Round(g.Longitude, 6); }
                        break;
                    default:
                        // JPEG/PNG/HEIF/WebP header dimensions when EXIF has none.
                        if (w == 0)
                        {
                            int tw = 0, th = 0;
                            foreach (var tag in d.Tags)
                            {
                                if (tag.Name == "Image Width") d.TryGetInt32(tag.Type, out tw);
                                else if (tag.Name == "Image Height") d.TryGetInt32(tag.Type, out th);
                            }
                            if (tw > 0 && th > 0) { w = tw; h = th; }
                        }
                        break;
                }
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("odczyt metadanych zdjęcia", logEx); }
        if (or is >= 5 and <= 8) (w, h) = (h, w);

        var ext = System.IO.Path.GetExtension(path);
        bool mp = Rotate.IsJpeg(ext) && Motion.LooksLikeMotionPhoto(path);
        return new Meta(size, mtime, taken ?? fallbackTaken, lat, lon, Camera(make, model), or, w, h, null, mp);
    }

    static bool IsTiff(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff";

    static string? Camera(string? make, string? model)
    {
        if (!string.IsNullOrWhiteSpace(model))
            return !string.IsNullOrWhiteSpace(make) && !model.StartsWith(make.Split(' ')[0], StringComparison.OrdinalIgnoreCase)
                ? $"{make} {model}" : model;
        return string.IsNullOrWhiteSpace(make) ? null : make;
    }

    // ISO 6709, e.g. "+52.2297+021.0122+100.000/" (iPhone / Android MP4 location)
    [GeneratedRegex(@"^\s*([+-]\d{1,2}(?:\.\d+)?)([+-]\d{1,3}(?:\.\d+)?)")]
    private static partial Regex Iso6709();

    internal static bool IsMpegTs(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[377];
            return fs.Read(b, 0, b.Length) == b.Length && b[0] == 0x47 && b[188] == 0x47 && b[376] == 0x47;
        }
        catch { return false; }
    }

    /// <summary>Android MediaRecorder (and many phones) store the location in moov/udta/©xyz
    /// as an ISO 6709 string, e.g. "+52.2297+021.0122/". MetadataExtractor does not read that box.</summary>
    internal static (double, double)? Mp4Location(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 14);
            using var br = new BinaryReader(fs);

            // Returns (payload start, payload end) of the first child box of the given type inside [start, end).
            (long, long)? Find(long start, long end, string type)
            {
                long pos = start;
                while (pos + 8 <= end)
                {
                    fs.Position = pos;
                    var hdr = br.ReadBytes(8);
                    long size = (uint)(hdr[0] << 24 | hdr[1] << 16 | hdr[2] << 8 | hdr[3]);
                    var t = System.Text.Encoding.Latin1.GetString(hdr, 4, 4);
                    long hlen = 8;
                    if (size == 1)
                    {
                        var ext = br.ReadBytes(8);
                        size = 0;
                        foreach (var b in ext) size = size << 8 | b;
                        hlen = 16;
                    }
                    else if (size == 0) size = end - pos;
                    if (size < hlen || pos + size > end) return null;
                    if (t == type) return (pos + hlen, pos + size);
                    pos += size;
                }
                return null;
            }

            if (Find(0, fs.Length, "moov") is not var (ms, me)) return null;
            if (Find(ms, me, "udta") is not var (us, ue)) return null;
            if (Find(us, ue, "©xyz") is not var (xs, xe) || xe - xs < 5 || xe - xs > 256) return null;
            fs.Position = xs + 4; // 2 bytes string length + 2 bytes language
            var s = System.Text.Encoding.UTF8.GetString(br.ReadBytes((int)(xe - xs - 4)));
            if (Iso6709().Match(s) is { Success: true } m
                && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                && (la != 0 || lo != 0) && Math.Abs(la) <= 90 && Math.Abs(lo) <= 180)
                return (la, lo);
        }
        catch (Exception logEx) { FileOps.LogQuiet("odczyt GPS z filmu", logEx); }
        return null;
    }

    /// <summary>Best effort for MP4/MOV/AVI: creation date, duration, GPS, camera. Tags are matched by name
    /// so it works across the container formats MetadataExtractor understands.</summary>
    internal static Meta ReadVideoMeta(string path, long size, long mtime)
    {
        string? taken = null, make = null, model = null;
        double? lat = null, lon = null, dur = null;
        int w = 0, h = 0, rot = 0;
        try
        {
            foreach (var d in ImageMetadataReader.ReadMetadata(path))
            {
                foreach (var tag in d.Tags)
                {
                    var name = tag.Name;
                    switch (name)
                    {
                        case "Rotation":
                            // track header matrix as degrees (phones: -90 for upright recordings); only on rotated tracks
                            if (rot == 0 && int.TryParse(d.GetDescription(tag.Type)?.Split(' ')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r))
                                rot = ((r % 360) + 360) % 360;
                            break;
                        case "Creation Date" or "Datetime Original" or "Date/Time Original":
                            // Apple/Android metadata header: local time with zone offset in the string.
                            if (d.GetString(tag.Type) is { } cs &&
                                DateTimeOffset.TryParse(Regex.Replace(cs.Trim(), @"([+-]\d\d)(\d\d)$", "$1:$2"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto) &&
                                Sane(dto.LocalDateTime))
                                taken = Fmt(dto.LocalDateTime);
                            else if (d.TryGetDateTime(tag.Type, out var dt2) && Sane(dt2))
                                taken ??= Fmt(dt2);
                            break;
                        case "Created":
                            // MP4 movie header: UTC
                            if (taken == null && d.TryGetDateTime(tag.Type, out var dt) && Sane(dt))
                                taken = Fmt(DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime());
                            break;
                        case "Duration" or "Duration in Seconds":
                            if (dur == null)
                            {
                                var obj = d.GetObject(tag.Type);
                                if (obj is TimeSpan ts) dur = ts.TotalSeconds;
                                else if (TimeSpan.TryParse(d.GetDescription(tag.Type), CultureInfo.InvariantCulture, out var ts2)) dur = ts2.TotalSeconds;
                                else if (double.TryParse(d.GetDescription(tag.Type)?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec)) dur = sec;
                            }
                            break;
                        case "Width" or "Image Width":
                            if (w == 0 && d.TryGetInt32(tag.Type, out var tw) && tw > 0) w = tw;
                            break;
                        case "Height" or "Image Height":
                            if (h == 0 && d.TryGetInt32(tag.Type, out var th) && th > 0) h = th;
                            break;
                        case "Make":
                            make ??= d.GetString(tag.Type)?.Trim('\0', ' ');
                            break;
                        case "Model":
                            model ??= d.GetString(tag.Type)?.Trim('\0', ' ');
                            break;
                        default:
                            if (lat == null && (name.Contains("GPS", StringComparison.OrdinalIgnoreCase) || name.Contains("Location", StringComparison.OrdinalIgnoreCase))
                                && d.GetString(tag.Type) is { } gs && Iso6709().Match(gs) is { Success: true } m
                                && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                                && (la != 0 || lo != 0))
                            { lat = la; lon = lo; }
                            break;
                    }
                }
            }
        }
        catch (Exception logEx) { FileOps.LogQuiet("odczyt metadanych filmu", logEx); }
        if (lat == null && Mp4Location(path) is { } loc) (lat, lon) = loc;
        if (dur is <= 0 or > 100 * 3600) dur = null;
        if (w == 0 || h == 0) w = h = 0;
        return new Meta(size, mtime, taken, lat, lon, Camera(make, model), 1, w, h, dur, Rot: rot);
    }
}
