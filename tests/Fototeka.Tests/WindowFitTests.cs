namespace Fototeka.Tests;

/// <summary>The window never stays larger than the screen it is on (a TV with a large Windows scale).</summary>
public class WindowFitTests
{
    static readonly ScreenRect Tv = new(0, 0, 1280, 672); // 4K at 300 %, without the taskbar

    [Fact]
    public void Larger_than_the_screen_is_cut_to_the_work_area() =>
        Assert.Equal(Tv, WindowFit.Fit(new(-60, -114, 1340, 786), Tv));

    [Fact]
    public void Only_the_side_that_is_too_long_is_cut() =>
        // 1080p at 125 %: 1536 wide is enough for 1400, 816 is not enough for 900
        Assert.Equal(new ScreenRect(68, 0, 1468, 816), WindowFit.Fit(new(68, -42, 1468, 858), new(0, 0, 1536, 816)));

    [Fact]
    public void A_second_screen_does_not_start_at_zero() =>
        Assert.Equal(new ScreenRect(1920, 0, 3200, 672), WindowFit.Fit(new(1800, 100, 3200, 1000), new(1920, 0, 3200, 672)));

    [Fact]
    public void A_window_that_fits_stays_where_it_is()
    {
        var work = new ScreenRect(0, 0, 1920, 1032);
        Assert.Null(WindowFit.Fit(new(260, 66, 1660, 966), work));
        Assert.Null(WindowFit.Fit(new(-300, 400, 1100, 1300), work)); // pushed partly off the screen by the user
        Assert.Null(WindowFit.Fit(work, work));
    }

    /// <summary>Started again on another screen or scale (user's question, 22.12.2026): always wholly inside the work area.</summary>
    [Theory]
    // the same screen and scale: unchanged
    [InlineData(100, 50, 1220, 750, 1.0, 1920, 1032, 1.0, 100, 50, 1220, 750)]
    // partly off the screen, or on a monitor that is gone
    [InlineData(-300, 700, 700, 1400, 1.0, 1920, 1032, 1.0, 0, 332, 1000, 1032)]
    [InlineData(2500, 50, 3500, 750, 1.0, 1920, 1032, 1.0, 920, 50, 1920, 750)]
    // 1080p, 125 % → 150 % and back: the same size in units, as long as it fits
    [InlineData(200, 100, 1450, 900, 1.25, 1920, 1020, 1.5, 200, 60, 1700, 1020)]
    [InlineData(0, 0, 1920, 1020, 1.5, 1920, 1030, 1.25, 0, 0, 1600, 850)]
    // 1080p at 125 % → a 4K TV at 300 %: the smallest allowed size counts, or the window would grow past the edge
    [InlineData(700, 300, 1900, 1000, 1.25, 3840, 2016, 3.0, 700, 300, 3580, 1980)]
    // a 4K screen → 1080p, and → 720p, smaller than the smallest allowed size
    [InlineData(1000, 500, 3800, 2100, 2.0, 1920, 1032, 1.0, 520, 232, 1920, 1032)]
    [InlineData(1000, 500, 3800, 2100, 2.0, 1280, 672, 1.5, 0, 0, 1280, 672)]
    public void The_kept_place_opens_wholly_inside_todays_screen(int l, int t, int r, int b, double was, int workW, int workH, double now, int el, int et, int er, int eb)
    {
        var got = WindowFit.Inside(new(false, new(l, t, r, b), was), new(0, 0, workW, workH), now, 900, 520);
        Assert.Equal(new ScreenRect(el, et, er, eb), got);
        Assert.Null(WindowFit.Fit(got, new(0, 0, workW, workH))); // nothing left to correct
    }

    [Fact]
    public void The_place_is_kept_between_starts_and_a_damaged_file_is_ignored()
    {
        using var dir = new TempDir();
        Assert.Null(WindowPlace.Load(dir.Path));
        var p = new WindowPlace(true, new(-1500, 20, -300, 900), 1.25); // a monitor on the left
        p.Save(dir.Path);
        Assert.Equal(p, WindowPlace.Load(dir.Path));
        foreach (var bad in new[] { "", "null", "{", """{"Maximized":true}""", """{"Maximized":true,"Rect":{"Left":5,"Top":5,"Right":905,"Bottom":605}}""", """{"Maximized":true,"Rect":{"Left":5,"Top":5,"Right":5,"Bottom":5},"Scale":1}""" })
        {
            File.WriteAllText(Path.Combine(dir.Path, "window.json"), bad);
            Assert.Null(WindowPlace.Load(dir.Path));
        }
    }

    [Fact]
    public void A_window_left_outside_comes_back() =>
        Assert.Equal(new ScreenRect(520, 100, 1920, 1000), WindowFit.Fit(new(2000, 100, 3400, 1000), new(0, 0, 1920, 1032)));
}
