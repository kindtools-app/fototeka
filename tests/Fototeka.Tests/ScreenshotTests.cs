namespace Fototeka.Tests;

/// <summary>Screenshots / internet pictures vs camera photos (Screenshots.cs).</summary>
public class ScreenshotTests
{
    static Photo P(string path, string? cam = null, string? taken = null, bool video = false) =>
        new(0, path, Path.GetFileName(path), Path.GetDirectoryName(path)!, video, new Meta(1, 1, taken, null, null, cam, 1, 0, 0));

    [Theory]
    [InlineData(@"D:\DCIM\Screenshots\Screenshot_20260127_085246_Chrome.jpg", "samsung Galaxy Z Fold6", "2026-01-27T08:52:46", true)] // name says so
    [InlineData(@"C:\Pulpit\Zrzut ekranu 2026-03-01 101010.png", null, null, true)]
    [InlineData(@"D:\DCIM\Camera\FB_IMG_1781281645088.jpg", null, null, true)]                 // saved from Facebook: no camera, no date
    [InlineData(@"C:\Pobrane\mem.png", null, "2025-01-01T10:00:00", true)]                     // PNG without camera
    [InlineData(@"D:\DCIM\Camera\20250920_143403.jpg", "samsung Galaxy Z Fold6", "2025-09-20T14:34:03", false)]
    [InlineData(@"D:\DCIM\Camera\20251022_123513.heic", "samsung Galaxy Z Fold6", "2025-10-22T12:35:13", false)]
    [InlineData(@"C:\Stare\1.JPG", "OLYMPUS CORPORATION C-5000Z", null, false)]               // old camera without EXIF date
    [InlineData(@"C:\Zdjęcia\portret.jpg", null, "2024-05-05T12:00:00", false)]                // no camera but a real EXIF date
    [InlineData(@"C:\Snipers\zdjecie.jpg", "Canon", "2024-05-05T12:00:00", false)]             // "snip" inside a word of a folder, but a camera photo
    [InlineData(@"D:\screenshots-backup\Aparat\20250920_143403.jpg", "samsung", "2025-09-20T14:34:03", false)] // only the file's own folder counts
    [InlineData(@"D:\Telefon\DCIM\Screenshots\IMG_0001.jpg", "samsung", "2025-09-20T14:34:03", true)]          // ... and that one does
    public void Automatic_rule(string path, string? cam, string? taken, bool expected) =>
        Assert.Equal(expected, Screenshots.Auto(P(path, cam, taken)));

    [Fact]
    public void Videos_count_only_when_they_are_screen_recordings()
    {
        Assert.True(Screenshots.Auto(P(@"D:\DCIM\Screen recordings\Screen_Recording_20260806_174833_Facebook.mp4", video: true)));
        Assert.False(Screenshots.Auto(P(@"D:\DCIM\Camera\20250920_144626.mp4", video: true)));
    }

    [Fact]
    public void Manual_choice_wins_is_saved_and_can_be_reset()
    {
        using var data = new TempDir();
        var shot = P(@"C:\x\Screenshot_1.png");
        var photo = P(@"C:\x\IMG_1.jpg", "Canon", "2024-01-01T00:00:00");
        var lib = new Library(data.Path);
        Assert.True(lib.IsScreenshot(shot));
        lib.SetScreenshot([shot], false);
        lib.SetScreenshot([photo], true);
        Assert.False(lib.IsScreenshot(shot));
        Assert.True(lib.IsScreenshot(photo));

        var again = new Library(data.Path); // kept across restarts
        Assert.False(again.IsScreenshot(shot));
        Assert.True(again.IsScreenshot(photo));
        again.SetScreenshot([shot, photo], null); // back to automatic
        Assert.True(again.IsScreenshot(shot));
        Assert.False(again.IsScreenshot(photo));
    }
}
