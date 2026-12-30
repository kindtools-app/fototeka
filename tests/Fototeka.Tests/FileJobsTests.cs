namespace Fototeka.Tests;

/// <summary>What may run together with moving and deleting files (#88). In one class with one test: the gate is shared by the whole program.</summary>
[Collection("FileJobs")]
public class FileJobsTests
{
    [Fact]
    public async Task Moving_waits_for_a_turned_photo_and_is_refused_during_an_album_copy()
    {
        IDisposable? alone;
        while ((alone = FileJobs.TryEnter()) == null) await Task.Delay(50); // another test may hold it
        Assert.Null(FileJobs.TryEnter());
        Assert.Null(FileJobs.TryShare(brief: true)); // no turning and no album copy while files are moved
        Assert.Null(FileJobs.TryShare(brief: false));
        var album = Share(alone, brief: false);

        var turn = FileJobs.TryShare(brief: true); // both only read where the files are: together
        Assert.NotNull(turn);
        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(FileJobs.TryEnter()); // refused at once: an album can take minutes
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(2));

        album.Dispose();
        album.Dispose(); // twice counts once
        var move = Task.Run(FileJobs.TryEnter);
        await Task.Delay(200);
        Assert.False(move.IsCompleted); // a turned photo is ready in a moment: worth waiting for
        turn.Dispose();
        using var got = await move.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(got);
    }

    static IDisposable Share(IDisposable alone, bool brief)
    {
        alone.Dispose();
        var s = FileJobs.TryShare(brief);
        Assert.NotNull(s);
        return s;
    }
}
