namespace Fototeka.Tests;

public class SingleInstanceTests
{
    // The lock is a mutex: the same thread may take it again, so "another Fototeka" is another thread here.
    static bool AcquireOnAnotherThread(string dataDir)
    {
        bool got = false;
        var t = new Thread(() =>
        {
            using var other = SingleInstance.TryAcquire(dataDir, TimeSpan.Zero);
            got = other != null;
        });
        t.Start();
        t.Join();
        return got;
    }

    [Fact]
    public void A_second_Fototeka_on_the_same_data_folder_does_not_get_the_lock()
    {
        using var data = new TempDir();
        using (var first = SingleInstance.TryAcquire(data.Path, TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.False(AcquireOnAnotherThread(data.Path));
            using var other = new TempDir(); // a test profile has its own Fototeka
            Assert.True(AcquireOnAnotherThread(other.Path));
        }
        Assert.True(AcquireOnAnotherThread(data.Path)); // released when the first one ends
    }

    [Fact]
    public void A_show_request_reaches_the_running_Fototeka_without_folders()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") return; // see ExplorerMenuTests
        using var data = new TempDir();
        using var cts = new CancellationTokenSource();
        var got = new TaskCompletionSource<List<string>>();
        ExplorerMenu.Listen(data.Path, f => got.TrySetResult(f), cts.Token);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!ExplorerMenu.ShowRunning(data.Path) && DateTime.UtcNow < until) Thread.Sleep(50);
        Assert.True(got.Task.Wait(5000));
        Assert.Empty(got.Task.Result);
        cts.Cancel();
    }
}
