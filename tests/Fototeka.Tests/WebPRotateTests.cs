using ImageMagick;

namespace Fototeka.Tests;

/// <summary>Rotating WebP (Rotate.WebP.cs, #21).</summary>
public class WebPRotateTests
{
    // left half red, right half blue, a green corner at the top left
    static MagickImage Picture(bool alpha = false)
    {
        var img = new MagickImage(MagickColors.Red, 60, 40);
        using var blue = new MagickImage(MagickColors.Blue, 30, 40);
        using var green = new MagickImage(MagickColors.Lime, 10, 10);
        img.Composite(blue, 30, 0, CompositeOperator.Over);
        img.Composite(green, 0, 0, CompositeOperator.Over);
        if (alpha)
        {
            img.HasAlpha = true;
            using var hole = new MagickImage(MagickColors.Transparent, 10, 10);
            img.Composite(hole, 50, 30, CompositeOperator.Copy);
        }
        return img;
    }

    static byte[] WebP(MagickImage img, bool lossless, int orientation = 0)
    {
        img.Settings.SetDefine(MagickFormat.WebP, "lossless", lossless);
        if (orientation > 0)
        {
            img.Orientation = (Orientation)orientation; // ImageMagick writes this one into the EXIF
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)orientation);
            exif.SetValue(ExifTag.Model, "Cam 1");
            exif.SetValue(ExifTag.DateTimeOriginal, "2025:06:01 12:30:00");
            img.SetProfile(exif);
        }
        img.Quality = 80;
        return img.ToByteArray(MagickFormat.WebP);
    }

    static byte[] Pixels(byte[] file)
    {
        using var img = new MagickImage(file);
        return img.GetPixels().ToByteArray(PixelMapping.RGBA)!;
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_turn_changes_no_pixel_and_four_turns_give_the_same_picture(bool lossless)
    {
        using var img = Picture();
        var orig = WebP(img, lossless);
        var once = Rotate.TurnWebP(orig, 1, clockwise: true)!;
        using (var o = new MagickImage(orig))
        {
            o.Rotate(90);
            Assert.Equal(o.GetPixels().ToByteArray(PixelMapping.RGBA), Pixels(once));
        }
        using (var t = new MagickImage(once)) Assert.Equal((40u, 60u), (t.Width, t.Height));
        var b = once;
        for (int i = 0; i < 3; i++) b = Rotate.TurnWebP(b, 1, clockwise: true)!;
        Assert.Equal(Pixels(orig), Pixels(b));
        Assert.Equal(Pixels(orig), Pixels(Rotate.TurnWebP(once, 1, clockwise: false)!));
    }

    [Fact]
    public void Transparent_parts_stay_transparent()
    {
        using var img = Picture(alpha: true);
        var turned = Rotate.TurnWebP(WebP(img, true), 1, clockwise: true)!;
        using var t = new MagickImage(turned);
        Assert.True(t.HasAlpha);
        Assert.Equal(0, t.GetPixels().GetPixel(5, 55).ToColor()!.A); // the hole at the bottom right went to the bottom left
        Assert.Equal(255, t.GetPixels().GetPixel(35, 5).ToColor()!.A);
    }

    [Fact]
    public void The_old_orientation_becomes_part_of_the_picture_and_the_date_and_camera_stay()
    {
        using var img = Picture();
        var turned = Rotate.TurnWebP(WebP(img, true, orientation: 6), 6, clockwise: true)!; // shown turned right, turned right again
        using var t = new MagickImage(turned);
        Assert.Equal((60u, 40u), (t.Width, t.Height));
        var c = t.GetPixels().GetPixel(55, 35).ToColor()!; // the green corner: top left → bottom right
        Assert.Equal((0, 255, 0), ((int)c.R, (int)c.G, (int)c.B));
        var exif = t.GetExifProfile()!;
        Assert.Equal((ushort)1, exif.GetValue(ExifTag.Orientation)!.Value);
        Assert.Equal("Cam 1", exif.GetValue(ExifTag.Model)!.Value);
        Assert.Equal("2025:06:01 12:30:00", exif.GetValue(ExifTag.DateTimeOriginal)!.Value);
    }

    [Fact]
    public void The_colour_profile_and_xmp_stay()
    {
        using var img = Picture();
        img.SetProfile(ColorProfiles.SRGB);
        img.SetProfile(new XmpProfile(System.Text.Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x='adobe:ns:meta/'><r tiff:Orientation=\"6\"/></x:xmpmeta>")));
        var orig = WebP(img, true);
        var turned = Rotate.TurnWebP(orig, 1, clockwise: true)!;
        byte[]? Chunk(byte[] f, string id) => Rotate.WebPChunks(f)!.FirstOrDefault(c => c.Id == id).Data;
        Assert.NotNull(Chunk(orig, "ICCP"));
        Assert.Equal(Chunk(orig, "ICCP"), Chunk(turned, "ICCP"));
        Assert.Contains("tiff:Orientation=\"1\"", System.Text.Encoding.UTF8.GetString(Chunk(turned, "XMP ")!));
    }

    [Fact]
    public void An_animation_or_a_damaged_file_is_left_alone()
    {
        using var dir = new TempDir();
        using var frames = new MagickImageCollection { Picture(), new MagickImage(MagickColors.White, 60, 40) };
        foreach (var f in frames) f.AnimationDelay = 20;
        using var ms = new MemoryStream();
        frames.Write(ms, MagickFormat.WebP);
        var anim = ms.ToArray();
        Assert.Contains(Rotate.WebPChunks(anim)!, c => c.Id == "ANMF");
        using var img = Picture();
        var cut = WebP(img, true)[..^20];
        foreach (var data in new[] { anim, cut, "to nie jest zdjęcie, tylko tekst"u8.ToArray() })
        {
            var path = Path.Combine(dir.Path, "a.webp");
            File.WriteAllBytes(path, data);
            Assert.Equal(Rotate.Result.Unsupported, Rotate.Apply(path, 1, true, false));
            Assert.Equal(data, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void The_library_reads_the_turned_file_with_its_date()
    {
        using var dir = new TempDir();
        using var img = Picture();
        var path = Path.Combine(dir.Path, "a.webp");
        File.WriteAllBytes(path, WebP(img, false, orientation: 6));
        var before = Library.ReadMeta(path, 1, 1);
        Assert.Equal((6, 40, 60), (before.Or, before.W, before.H));
        Assert.Equal(Rotate.Result.Done, Rotate.Apply(path, before.Or, true, false));
        var after = Library.ReadMeta(path, 1, 1);
        Assert.Equal((1, 60, 40), (after.Or, after.W, after.H));
        Assert.Equal(before.Taken, after.Taken);
        Assert.NotNull(after.Taken);
    }
}
