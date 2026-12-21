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

    [Fact]
    public void A_window_left_outside_comes_back() =>
        Assert.Equal(new ScreenRect(520, 100, 1920, 1000), WindowFit.Fit(new(2000, 100, 3400, 1000), new(0, 0, 1920, 1032)));
}
