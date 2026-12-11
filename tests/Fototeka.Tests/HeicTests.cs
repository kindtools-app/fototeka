using ImageMagick;

namespace Fototeka.Tests;

/// <summary>HEIC/HEIF from phones: decoded by the built-in decoder (WIC returns blank images without the HEVC codec).</summary>
public class HeicTests
{
    [Fact]
    public void Heic_thumbnail_and_preview_come_from_builtin_decoder()
    {
        var info = MagickFormatInfo.Create(MagickFormat.Heic);
        Assert.NotNull(info);
        Assert.True(info!.SupportsReading, "the built-in decoder must read HEIC");
        if (!info.SupportsWriting) return; // no HEVC encoder bundled: reading is covered by the manual test on phone photos

        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "IMG.heic");
        using (var img = new MagickImage(MagickColors.Red, 800, 600)) img.Write(path, MagickFormat.Heic);

        var thumb = Imaging.Thumbnail(path, 320, 1);
        using var t = new MagickImage(thumb);
        Assert.Equal(MagickFormat.Jpeg, t.Format);
        Assert.Equal(320u, t.Height);
        Assert.Equal(427u, t.Width);
        var px = t.GetPixels().GetPixel(100, 100).ToColor()!;
        Assert.True(px.R > 200 && px.G < 60, "decoded image must not be blank");
    }

    [Fact]
    public void Heic_cache_key_differs_from_old_versions()
    {
        var m = new Meta(1, 2, null, null, null, null, 1, 0, 0);
        var heic = new Photo(0, @"C:\a\IMG.heic", "IMG.heic", @"C:\a", false, m);
        var jpg = heic with { Path = @"C:\a\IMG.jpg" };
        var oldHeicKey = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(@"C:\a\IMG.heic|1|2")));
        var oldJpgKey = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(@"C:\a\IMG.jpg|1|2")));
        Assert.NotEqual(oldHeicKey, Library.CacheKey(heic)); // blank HEIC thumbnails cached by older versions are not reused
        Assert.Equal(oldJpgKey, Library.CacheKey(jpg));       // other formats keep their cached thumbnails
    }

    [Fact]
    public void Embedded_heic_thumbnail_reader_never_throws_on_bad_files()
    {
        // garbage, a JPEG renamed to .heic, and a HEIF header cut short: no thumbnail, no exception (full decode is used)
        using var dir = new TempDir();
        var cases = new Dictionary<string, byte[]>
        {
            ["garbage.heic"] = Enumerable.Range(0, 5000).Select(i => (byte)(i * 37)).ToArray(),
            ["empty.heic"] = [],
            ["cut.heic"] = [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0, 0, 0, 1, 0, (byte)'m', (byte)'e', (byte)'t', (byte)'a'],
        };
        using (var img = new MagickImage(MagickColors.Green, 64, 64)) cases["jpeg.heic"] = img.ToByteArray(MagickFormat.Jpeg);
        foreach (var (name, data) in cases)
        {
            var path = Path.Combine(dir.Path, name);
            File.WriteAllBytes(path, data);
            Assert.Null(HeifThumb.Extract(path, 320));
        }
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg, "pic.jpg")]
    [InlineData(MagickFormat.Png, "pic.png")]
    [InlineData(MagickFormat.Gif, "pic.gif")]
    [InlineData(MagickFormat.Bmp, "pic.bmp")]
    [InlineData(MagickFormat.WebP, "pic.webp")]
    [InlineData(MagickFormat.Tiff, "pic.tif")]
    [InlineData(MagickFormat.Png, "really-a-png.jpg")] // a wrong extension is fine: the content decides
    public void Builtin_decoder_reads_every_photo_format(MagickFormat format, string name)
    {
        // what Windows can't decode (missing codec, odd variant) still gets a thumbnail from the built-in decoder
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, name);
        using (var img = new MagickImage(MagickColors.Blue, 400, 200)) img.Write(path, format);
        var bytes = MagickDecoder.Render(path, 100, shortSideTarget: true, quality: 80);
        using var t = new MagickImage(bytes);
        Assert.Equal((200u, 100u), (t.Width, t.Height));
    }

    [Theory]
    [InlineData("vector.jpg")]
    [InlineData("vector.tif")]
    [InlineData("vector.heic")]
    public void A_drawing_or_document_named_like_a_photo_is_not_decoded(string name)
    {
        // ImageMagick picks its reader from the content: an SVG renamed to .jpg would be drawn, following links to other
        // files and web addresses (a "photo" from the internet could call home when its thumbnail is made)
        using var dir = new TempDir();
        var other = Path.Combine(dir.Path, "other.png").Replace('\\', '/');
        var path = Path.Combine(dir.Path, name);
        File.WriteAllText(path, $"""<?xml version="1.0"?><svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="32" height="32"><image xlink:href="{other}" width="32" height="32"/><image xlink:href="http://127.0.0.1:9/x.png" width="32" height="32"/></svg>""");
        Assert.Throws<NotSupportedException>(() => MagickDecoder.Render(path, 100, shortSideTarget: true, quality: 80));
        Assert.ThrowsAny<Exception>(() => Imaging.Thumbnail(path, 100, 1));
        // the same for text and PostScript
        File.WriteAllText(path, "%!PS-Adobe-3.0\nshowpage\n");
        Assert.Throws<NotSupportedException>(() => MagickDecoder.Render(path, 100, shortSideTarget: true, quality: 80));
    }
}
