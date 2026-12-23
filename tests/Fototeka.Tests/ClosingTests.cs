namespace Fototeka.Tests;

[CollectionDefinition(nameof(ClosingTests), DisableParallelization = true)]
public class ClosingCollection;

/// <summary>Alone: Jobs.StopAll stops every job of the process, also those of other tests.</summary>
[Collection(nameof(ClosingTests))]
public class ClosingTests
{
    [Fact]
    public void Closing_the_program_stops_a_copy_and_leaves_no_temporary_file()
    {
        using var dir = new TempDir();
        using var dest = new TempDir();
        var big = Path.Combine(dir.Path, "film.mp4");
        using (var fs = File.Create(big)) fs.SetLength(64 << 20);
        var target = Path.Combine(dest.Path, "film.mp4");
        using var started = new ManualResetEventSlim();
        var id = Jobs.Start(new Transfer.Progress { Total = 1 }, "test", ct =>
            FileOps.CopyComplete(big, target, _ => { started.Set(); Thread.Sleep(20); }, ct));
        Assert.True(started.Wait(10_000));
        Assert.True(Jobs.AnyRunning); // an update is not installed now
        Jobs.StopAll(TimeSpan.FromSeconds(5));
        Assert.True(Jobs.Get(id)!.Cancelled);
        Assert.Empty(Directory.GetFiles(dest.Path));
    }
}
