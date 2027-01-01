namespace Fototeka.Tests;

/// <summary>The mute for a slow-motion video is taken back also when the program ended before it could do it.</summary>
public class SlowMotionMuteTests
{
    /// <summary>The mute as Windows keeps it: it outlives the program.</summary>
    sealed class Windows
    {
        public bool Muted, NoDevice;
        public SlowMotionMute Start(TempDir data) => new(Path.Combine(data.Path, "wyciszono"), () => !NoDevice && Muted, m => { if (NoDevice) return false; Muted = m; return true; });
    }

    [Fact]
    public void After_a_crash_the_next_video_has_its_sound_back()
    {
        using var data = new TempDir();
        var w = new Windows();
        w.Start(data).Before(slow: true);
        Assert.True(w.Muted);
        // the program is killed here
        w.Start(data).Before(slow: false);
        Assert.False(w.Muted);
        Assert.Empty(Directory.GetFiles(data.Path));
    }

    [Fact]
    public void After_a_crash_and_another_slow_video_the_sound_comes_back_too()
    {
        using var data = new TempDir();
        var w = new Windows();
        w.Start(data).Before(slow: true);
        var again = w.Start(data);
        again.Before(slow: true);
        Assert.True(w.Muted);
        again.After();
        Assert.False(w.Muted);
    }

    [Fact]
    public void The_users_own_mute_stays()
    {
        using var data = new TempDir();
        var w = new Windows { Muted = true };
        w.Start(data).Before(slow: true);
        var again = w.Start(data);
        again.Before(slow: false);
        Assert.True(w.Muted);
        w.Muted = false;            // switched on by hand later: nothing remembers the old mute
        again.Before(slow: false);
        again.After();
        Assert.False(w.Muted);
    }

    [Fact]
    public void Slow_videos_one_after_another_end_with_the_sound_as_it_was()
    {
        using var data = new TempDir();
        var w = new Windows();
        var m = w.Start(data);
        m.Before(slow: true);
        m.Before(slow: true);
        m.After();
        Assert.False(w.Muted);
        Assert.Empty(Directory.GetFiles(data.Path));
    }

    [Fact]
    public void Headphones_pulled_out_meanwhile_it_is_tried_again()
    {
        using var data = new TempDir();
        var w = new Windows();
        var m = w.Start(data);
        m.Before(slow: true);
        w.NoDevice = true;
        m.After();
        w.NoDevice = false;
        m.Before(slow: false);
        Assert.False(w.Muted);
    }
}
