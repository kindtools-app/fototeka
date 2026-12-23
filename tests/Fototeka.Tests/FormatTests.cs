namespace Fototeka.Tests;

public class RotateTests
{
    [Theory]
    [InlineData(1, 6)]
    [InlineData(6, 3)]
    [InlineData(3, 8)]
    [InlineData(8, 1)]
    [InlineData(2, 7)]
    [InlineData(0, 6)] // missing / invalid tag behaves like 1
    public void Compose_clockwise(int from, int expected) => Assert.Equal(expected, Rotate.Compose(from, true));

    [Fact]
    public void Compose_four_turns_and_inverse_return_to_start()
    {
        for (int o = 1; o <= 8; o++)
        {
            int x = o;
            for (int i = 0; i < 4; i++) x = Rotate.Compose(x, true);
            Assert.Equal(o, x);
            Assert.Equal(o, Rotate.Compose(Rotate.Compose(o, true), false));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jpeg_with_orientation_tag_is_rotated_losslessly(bool bigEndian)
    {
        using var dir = new TempDir();
        var f = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"), 64, 32), 1, bigEndian);
        var before = File.ReadAllBytes(f);

        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, clockwise: true, allowReencode: false));

        var after = File.ReadAllBytes(f);
        Assert.Equal(before.Length, after.Length);
        Assert.Equal(1, before.Zip(after).Count(t => t.First != t.Second)); // only the orientation value changed
        var m = Library.ReadMeta(f, after.Length, 0);
        Assert.Equal(6, m.Or);
        Assert.Equal((32, 64), (m.W, m.H)); // reported as displayed
    }

    [Fact]
    public void Orientation_stored_as_LONG_is_written_back_as_SHORT()
    {
        // e.g. Facebook screenshots on Samsung phones: the WebView and Windows ignore a LONG orientation
        using var dir = new TempDir();
        var f = TestFiles.WithOrientationTag(TestFiles.Jpeg(Path.Combine(dir.Path, "l.jpg"), 64, 32), 1);
        var b = File.ReadAllBytes(f);
        byte[] shortEntry = [0x12, 0x01, 3, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        int at = b.AsSpan().IndexOf(shortEntry);
        Assert.True(at > 0);
        b[at + 2] = 4; // LONG, value 1 (little-endian: the same bytes)
        File.WriteAllBytes(f, b);
        Assert.Equal(1, Library.ReadMeta(f, b.Length, 0).Or);

        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, true, allowReencode: false));
        var after = File.ReadAllBytes(f);
        Assert.Equal(b.Length, after.Length);
        Assert.Equal(new byte[] { 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0 }, after.AsSpan(at, 12).ToArray());
        Assert.Equal(6, Library.ReadMeta(f, after.Length, 0).Or);
    }

    /// <summary>The bytes from the first table / frame segment to the end: the picture itself.</summary>
    static byte[] Picture(string f)
    {
        var b = File.ReadAllBytes(f);
        int pos = 2;
        while (b[pos + 1] is >= 0xE0 and <= 0xEF) pos += 2 + (b[pos + 2] << 8 | b[pos + 3]);
        return b[pos..];
    }

    [Fact]
    public void Jpeg_with_exif_but_no_orientation_tag_gets_one_without_reencoding()
    {
        using var dir = new TempDir();
        var f = TestFiles.Jpeg(Path.Combine(dir.Path, "b.jpg"), 64, 32, taken: new DateTime(2021, 5, 6, 7, 8, 9), gps: (52.23, 21.01));
        var picture = Picture(f);
        Assert.Equal(1, Library.ReadMeta(f, new FileInfo(f).Length, 0).Or);

        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, true, allowReencode: false)); // no question asked
        var m = Library.ReadMeta(f, new FileInfo(f).Length, 0);
        Assert.Equal(6, m.Or);
        Assert.Equal((32, 64), (m.W, m.H));                // reported as displayed
        Assert.Equal("2021-05-06T07:08:09", m.Taken);      // date kept
        Assert.Equal(52.23, m.Lat!.Value, 3);              // GPS kept
        Assert.Equal("TestMake Cam 1", m.Cam);
        Assert.Equal(picture, Picture(f));                 // the picture itself untouched
        Assert.Equal(["b.jpg"], Directory.GetFiles(dir.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void Jpeg_without_exif_gets_an_orientation_tag_and_turns_four_times_without_loss()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "c.jpg");
        var px = new byte[64 * 32 * 3];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i % 251);
        var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(64, 32, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, px, 64 * 3)));
        using (var fs = File.Create(f)) enc.Save(fs); // no metadata at all (like a screenshot or a picture from a messenger)
        var picture = Picture(f);
        int or = Library.ReadMeta(f, new FileInfo(f).Length, 0).Or;
        Assert.Equal(1, or);

        long size = 0;
        foreach (var expected in new[] { 6, 3, 8, 1 })
        {
            Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, or, true, allowReencode: false));
            or = Library.ReadMeta(f, new FileInfo(f).Length, 0).Or;
            Assert.Equal(expected, or);
            Assert.Equal(picture, Picture(f));
            if (size == 0) size = new FileInfo(f).Length;
            else Assert.Equal(size, new FileInfo(f).Length); // only the first turn adds the small EXIF block
        }
    }

    [Fact]
    public void Unsupported_format_is_reported()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "x.heic");
        File.WriteAllBytes(f, new byte[10]);
        Assert.Equal(Rotate.Result.Unsupported, Rotate.Apply(f, 1, true, true));
    }

    // the orientation is there, but written as text: only a new compression can turn it, so the user is asked first
    [Fact]
    public void A_photo_that_must_be_compressed_again_is_not_touched_without_a_yes()
    {
        using var dir = new TempDir();
        var f = TestFiles.Jpeg(Path.Combine(dir.Path, "a.jpg"), taken: new DateTime(2024, 1, 2));
        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, true, false)); // makes sure that there is an Orientation tag
        var b = File.ReadAllBytes(f);
        int at = Enumerable.Range(0, 4000).First(k => (b[k], b[k + 1], b[k + 2], b[k + 3]) is (0x12, 0x01, 3, 0) or (0x01, 0x12, 0, 3));
        b[b[at] == 0x12 ? at + 2 : at + 3] = 2; // SHORT → ASCII
        File.WriteAllBytes(f, b);
        Assert.Equal(Rotate.Result.NeedsReencode, Rotate.Apply(f, 1, true, allowReencode: false));
        Assert.Equal(b, File.ReadAllBytes(f));
        Assert.Equal(Rotate.Result.Done, Rotate.Apply(f, 1, true, allowReencode: true));
        Assert.NotEqual(b, File.ReadAllBytes(f));
    }
}

public class MotionTests
{
    [Fact]
    public void Finds_mp4_appended_to_jpeg_and_ignores_trailer()
    {
        var jpg = new byte[5000];
        jpg[0] = 0xFF; jpg[1] = 0xD8;
        var mp4 = TestFiles.Mp4();
        var trailer = "MotionPhoto_Data\0\0\0\0SEFT"u8.ToArray();
        byte[] file = [.. jpg, .. "MotionPhoto_Data"u8.ToArray(), .. mp4, .. trailer];

        var r = Motion.FindMp4(file);

        Assert.NotNull(r);
        Assert.Equal(jpg.Length + 16, r!.Value.Off);
        Assert.Equal(mp4.Length, r.Value.Len);
    }

    [Fact]
    public void Plain_jpeg_has_no_motion()
    {
        using var dir = new TempDir();
        var f = TestFiles.Jpeg(Path.Combine(dir.Path, "p.jpg"), 400, 300);
        Assert.False(Motion.LooksLikeMotionPhoto(f));
        Assert.Null(Motion.FindMp4(File.ReadAllBytes(f)));
    }

    [Fact]
    public void Samsung_trailer_is_detected_and_clip_extracted()
    {
        using var dir = new TempDir();
        var jpg = File.ReadAllBytes(TestFiles.Jpeg(Path.Combine(dir.Path, "src.jpg"), 400, 300));
        var mp4 = TestFiles.Mp4();
        var pad = new byte[70_000]; // motion photos are always bigger than 64 KB
        var f = Path.Combine(dir.Path, "20240101_120000.jpg");
        File.WriteAllBytes(f, [.. jpg, .. pad, .. "MotionPhoto_Data"u8.ToArray(), .. mp4, .. "MotionPhoto_Data....SEFT"u8.ToArray()]);

        Assert.True(Motion.LooksLikeMotionPhoto(f));
        var clip = Motion.Extract(f, dir.Sub("cache"), "key");
        Assert.NotNull(clip);
        Assert.Equal(mp4, File.ReadAllBytes(clip!));
    }
}

public class VideoMetaTests
{
    [Theory]
    [InlineData("+52.2297+021.0122/", 52.2297, 21.0122)]
    [InlineData("-33.8688+151.2093+012.000/", -33.8688, 151.2093)]
    public void Android_xyz_location_is_read(string iso, double lat, double lon)
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "VID.mp4");
        File.WriteAllBytes(f, TestFiles.Mp4(iso));
        Assert.Equal((lat, lon), Library.Mp4Location(f));
    }

    [Fact]
    public void Mp4_without_location_returns_null()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "VID.mp4");
        File.WriteAllBytes(f, TestFiles.Mp4());
        Assert.Null(Library.Mp4Location(f));
    }

    /// <param name="capture">com.android.capture.fps as phones write it (32-bit float), null = none</param>
    static byte[] Recorded(float? capture, uint frames, uint seconds, bool isoMeta = false, bool wideTimes = false)
    {
        static byte[] U(params uint[] v) => v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x }).ToArray();
        static byte[] Key(string name) => TestFiles.Box("mdta", System.Text.Encoding.ASCII.GetBytes(name));
        static byte[] Hdlr(string type) => TestFiles.Box("hdlr", [.. U(0, 0), .. System.Text.Encoding.ASCII.GetBytes(type), .. new byte[13]]);
        static byte[] Trak(string type, byte[] mdhd, uint samples) => TestFiles.Box("trak", TestFiles.Box("mdia",
            [.. TestFiles.Box("mdhd", mdhd), .. Hdlr(type), .. TestFiles.Box("minf", TestFiles.Box("stbl", TestFiles.Box("stsz", U(0, 0, samples))))]));
        var time = wideTimes ? U(1u << 24, 0, 0, 0, 0, 90000, 0, seconds * 90000, 0) : U(0, 0, 0, 90000, seconds * 90000, 0);
        var meta = Array.Empty<byte>();
        if (capture is { } c)
        {
            var keys = TestFiles.Box("keys", [.. U(0, 2), .. Key("com.android.version"), .. Key("com.android.capture.fps")]);
            var ilst = TestFiles.Box("ilst", [
                .. TestFiles.Box("\0\0\0\u0001", TestFiles.Box("data", [.. U(1, 0), .. "15"u8.ToArray()])),
                .. TestFiles.Box("\0\0\0\u0002", TestFiles.Box("data", U(23, 0, BitConverter.SingleToUInt32Bits(c))))]);
            meta = TestFiles.Box("meta", [.. isoMeta ? U(0) : [], .. Hdlr("mdta"), .. keys, .. ilst]);
        }
        return [.. TestFiles.Box("ftyp", "mp42\0\0\0\0mp42isom"u8.ToArray()), .. TestFiles.Box("mdat", new byte[256]),
            .. TestFiles.Box("moov", [.. TestFiles.Box("mvhd", new byte[100]), .. meta, .. Trak("soun", U(0, 0, 0, 48000, seconds * 48000, 0), 99999), .. Trak("vide", time, frames)])];
    }

    [Theory]
    [InlineData(240f, 2092u, 71u, true)]   // Galaxy Z Fold5: 9 s recorded, 71 s played
    [InlineData(120f, 300u, 10u, true)]
    [InlineData(60f, 300u, 10u, true)]     // half the speed
    [InlineData(60f, 600u, 10u, false)]    // an ordinary 60 fps video
    [InlineData(30f, 299u, 10u, false)]
    [InlineData(240f, 2400u, 10u, false)]  // many frames, played at the full speed: normal sound
    [InlineData(1f, 300u, 10u, false)]     // a time-lapse
    [InlineData(null, 300u, 10u, false)]
    public void Slow_motion_is_known_by_its_recording_speed(float? capture, uint frames, uint seconds, bool slow)
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "VID.mp4");
        foreach (var iso in new[] { false, true })
            foreach (var wide in new[] { false, true })
            {
                File.WriteAllBytes(f, Recorded(capture, frames, seconds, iso, wide));
                Assert.Equal(slow, SlowMotion.HasStretchedSound(f));
            }
    }

    [Fact]
    public void Slow_motion_is_known_by_the_Samsung_mark_and_broken_files_are_not_slow_motion()
    {
        using var dir = new TempDir();
        var f = Path.Combine(dir.Path, "VID.mp4");
        var plain = Recorded(30, 300, 10);
        File.WriteAllBytes(f, [.. plain, .. TestFiles.Box("sefd", "SlowMotion_Data528:4536*SEFH....SEFT"u8.ToArray())]);
        Assert.True(SlowMotion.HasStretchedSound(f));
        File.WriteAllBytes(f, [.. plain, .. TestFiles.Box("sefd", "Other_Data....SEFH....SEFT"u8.ToArray())]);
        Assert.False(SlowMotion.HasStretchedSound(f));
        var slow = Recorded(240, 2092, 71);
        foreach (var cut in new[] { 0, 7, 40, slow.Length / 2, slow.Length - 20 })
        {
            File.WriteAllBytes(f, slow[..cut]);
            Assert.False(SlowMotion.HasStretchedSound(f));
        }
        Assert.False(SlowMotion.HasStretchedSound(Path.Combine(dir.Path, "none.mp4")));
    }

    [Fact]
    public void Mpeg_ts_is_told_apart_from_typescript()
    {
        using var dir = new TempDir();
        var ts = new byte[188 * 3];
        ts[0] = ts[188] = ts[376] = 0x47;
        File.WriteAllBytes(Path.Combine(dir.Path, "clip.ts"), ts);
        File.WriteAllText(Path.Combine(dir.Path, "code.ts"), "export const x = 1;\n".PadRight(600, ' '));
        Assert.True(Library.IsMpegTs(Path.Combine(dir.Path, "clip.ts")));
        Assert.False(Library.IsMpegTs(Path.Combine(dir.Path, "code.ts")));
    }
}

public class FileOpsTests
{
    [Fact]
    public void UniqueName_appends_counter()
    {
        using var dir = new TempDir();
        var a = Path.Combine(dir.Path, "IMG.jpg");
        Assert.Equal(a, FileOps.UniqueName(a));
        File.WriteAllText(a, "x");
        Assert.Equal(Path.Combine(dir.Path, "IMG (2).jpg"), FileOps.UniqueName(a));
        File.WriteAllText(Path.Combine(dir.Path, "IMG (2).jpg"), "x");
        Assert.Equal(Path.Combine(dir.Path, "IMG (3).jpg"), FileOps.UniqueName(a));
    }

    [Fact]
    public void MoveToDuplicates_keeps_relative_folder_and_never_overwrites()
    {
        using var dir = new TempDir();
        var f1 = Path.Combine(dir.Sub("backup", "2020"), "IMG.jpg");
        File.WriteAllText(f1, "1");
        var d1 = FileOps.MoveToDuplicates(f1, dir.Path);
        Assert.Equal(Path.Combine(dir.Path, "duplicates", "backup", "2020", "IMG.jpg"), d1);

        var f2 = Path.Combine(dir.Path, "backup", "2020", "IMG.jpg");
        File.WriteAllText(f2, "2");
        var d2 = FileOps.MoveToDuplicates(f2, dir.Path);
        Assert.EndsWith("IMG (2).jpg", d2);
        Assert.Equal("1", File.ReadAllText(d1));
    }

    [Fact]
    public void MoveBack_undoes_a_move_to_duplicates_never_overwrites_and_drops_empty_folders()
    {
        using var dir = new TempDir();
        var a = Path.Combine(dir.Sub("backup", "2020"), "A.jpg");
        var b = Path.Combine(dir.Sub("backup", "2021"), "B.jpg");
        var c = Path.Combine(dir.Path, "backup", "2021", "C.jpg");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        File.WriteAllText(c, "c");
        var moves = new[] { a, b, c }.Select(f => (From: f, To: FileOps.MoveToDuplicates(f, dir.Path))).ToList();

        File.WriteAllText(b, "new b");      // B's old place is taken again: B stays in "duplicates"
        File.Delete(moves[2].To);           // C was deleted from "duplicates" in the meantime
        var (back, failed) = FileOps.MoveBack(moves);

        Assert.Equal([a], back.Select(m => m.From));
        Assert.Equal("a", File.ReadAllText(a));
        Assert.Equal("new b", File.ReadAllText(b));
        Assert.Equal("b", File.ReadAllText(moves[1].To));
        Assert.Equal(2, failed.Count);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "duplicates", "backup", "2020"))); // emptied → removed
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "duplicates", "backup", "2021")));  // B still there
    }

    [Theory]
    [InlineData(".jpg", "image/jpeg")]
    [InlineData(".JS", "text/javascript; charset=utf-8")]
    [InlineData(".xyz", "application/octet-stream")]
    public void File_mime(string ext, string mime) => Assert.Equal(mime, Mime.ForFile(ext));

    [Theory]
    [InlineData(".mp4", "video/mp4")]
    [InlineData(".MOV", "video/mp4")]
    [InlineData(".3gp", "video/3gpp")]
    [InlineData(".3g2", "video/3gpp2")]
    [InlineData(".ts", "video/mp2t")]
    public void Video_mime(string ext, string mime) => Assert.Equal(mime, Mime.ForVideo(ext));
}
