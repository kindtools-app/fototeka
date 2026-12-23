using ImageMagick;

namespace Fototeka.Tests;

/// <summary>The best shot of a series is the sharpest one (Sharpness.cs, Similar.cs PickBest, #22).</summary>
public class SharpnessTests
{
    // a "scene" with edges of all directions; blur in pixels
    static MagickImage Scene(double blur, int w = 1600, int h = 1200, bool softBackground = false)
    {
        var img = new MagickImage(new MagickColor("#808890"), (uint)w, (uint)h);
        var rnd = new Random(7);
        var d = new ImageMagick.Drawing.Drawables();
        for (int i = 0; i < 250; i++)
        {
            double x = rnd.Next(w), y = rnd.Next(h), r = rnd.Next(8, 60);
            if (softBackground && (x < w * 0.3 || x > w * 0.7 || y < h * 0.3 || y > h * 0.7)) continue;
            d.FillColor(new MagickColor((byte)rnd.Next(30, 220), (byte)rnd.Next(30, 220), (byte)rnd.Next(30, 220))).Rectangle(x, y, x + r, y + r);
        }
        d.Draw(img);
        if (blur > 0) img.GaussianBlur(0, blur);
        return img;
    }

    static double Score(MagickImage img)
    {
        var rgb = img.GetPixels().ToByteArray(PixelMapping.RGB)!;
        var g = new byte[rgb.Length / 3];
        for (int i = 0; i < g.Length; i++) g[i] = (byte)((rgb[i * 3] + rgb[i * 3 + 1] + rgb[i * 3 + 2]) / 3);
        return Sharpness.Score(g, (int)img.Width, (int)img.Height);
    }

    [Fact]
    public void The_more_blur_the_lower_the_score()
    {
        double last = double.MaxValue;
        foreach (var blur in new[] { 0, 1.0, 2.5, 6 })
        {
            using var img = Scene(blur);
            var s = Score(img);
            Assert.True(s < last * 0.9, $"rozmycie {blur}: {s} po {last}");
            last = s;
        }
    }

    [Fact]
    public void A_sharp_subject_on_a_plain_background_beats_the_same_subject_blurred()
    {
        using var sharp = Scene(0, softBackground: true);
        using var blurred = Scene(2, softBackground: true);
        Assert.True(Score(sharp) > Score(blurred) * 1.2);
    }

    [Fact]
    public void A_burnt_out_shot_scores_lower()
    {
        using var ok = Scene(1);
        using var burnt = Scene(1);
        burnt.Evaluate(Channels.RGB, EvaluateOperator.Multiply, 2.2);
        var g = new byte[100 * 100];
        Array.Fill(g, (byte)255);
        Assert.Equal(0, Sharpness.Score(g, 100, 100));
        Assert.True(Score(burnt) < Score(ok) * 4); // more contrast, but the burnt part counts against it
    }

    static Photo P(int id, long size, int w = 4000, int h = 3000) =>
        new(id, $@"C:\x\{id}.jpg", $"{id}.jpg", @"C:\x", false, new Meta(size, 1, $"2025-09-20T14:34:0{id}", null, null, "Canon", 1, w, h));

    [Fact]
    public void The_sharpest_wins_over_the_biggest_file()
    {
        Assert.Equal(2, SimilarIndex.PickBest([(P(1, 5000), 100, 750), (P(2, 3000), 300, 750), (P(3, 4000), 200, 750)]));
        // about as sharp: the bigger file
        Assert.Equal(3, SimilarIndex.PickBest([(P(1, 5000), 100, 750), (P(2, 3000), 300, 750), (P(3, 4000), 285, 750)]));
    }

    [Fact]
    public void A_small_copy_never_wins_and_without_a_measure_the_old_rule_decides()
    {
        Assert.Equal(1, SimilarIndex.PickBest([(P(1, 5000), 100, 750), (P(2, 300, 1600, 1200), 900, 750)]));
        Assert.Equal(1, SimilarIndex.PickBest([(P(1, 5000), 100, 750), (P(2, 3000), null, 0)]));
        Assert.Equal(1, SimilarIndex.PickBest([(P(1, 5000), 100, 384), (P(2, 3000), 900, 750)]));
    }

    [Fact]
    public void In_a_real_library_the_star_goes_to_the_sharp_shot_with_the_smaller_file()
    {
        using var dir = new TempDir();
        var photos = dir.Sub("p");
        void Save(string name, double blur, int quality, int second)
        {
            using var img = Scene(blur);
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "Test");
            exif.SetValue(ExifTag.Model, "Cam 1");
            exif.SetValue(ExifTag.DateTimeOriginal, $"2025:06:01 12:30:0{second}");
            img.SetProfile(exif);
            img.Quality = (uint)quality;
            img.Write(Path.Combine(photos, name), MagickFormat.Jpeg);
        }
        Save("poruszone.jpg", 5, 100, 1);
        Save("ostre.jpg", 0, 70, 2);
        Assert.True(new FileInfo(Path.Combine(photos, "poruszone.jpg")).Length > new FileInfo(Path.Combine(photos, "ostre.jpg")).Length);
        var blurred = SimilarIndex.MeasureSharpness(Path.Combine(photos, "poruszone.jpg"))!.Value;
        var sharp = SimilarIndex.MeasureSharpness(Path.Combine(photos, "ostre.jpg"))!.Value;
        Assert.Equal(blurred.Side, sharp.Side);
        Assert.True(sharp.Score > blurred.Score * 1.5, $"{sharp} {blurred}");

        var lib = new Library(dir.Sub("dane"));
        lib.SetRoots([photos]);
        Assert.True(SpinWait.SpinUntil(() => !lib.Scanning && lib.All.Count() == 2, 20_000));
        lib.Similar.Start();
        Assert.True(SpinWait.SpinUntil(() => lib.Similar.GroupOf(0) != null, 20_000));
        var json = System.Text.Json.JsonSerializer.SerializeToElement(lib.Similar.State());
        Assert.Equal("ostre.jpg", lib.Get(json.GetProperty("groups")[0].GetProperty("best").GetInt32())!.Name);
    }
}
