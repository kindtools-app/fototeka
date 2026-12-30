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

    /// <summary>The mutex is seen in one Windows session only; the file in the data folder also by other accounts and computers (#84).</summary>
    [Fact]
    public void The_data_folder_is_locked_for_other_accounts_too()
    {
        using var data = new TempDir();
        using (var first = DataLock.TryAcquire(data.Path, TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.Null(DataLock.TryAcquire(data.Path, TimeSpan.FromMilliseconds(250)));
        }
        Assert.False(File.Exists(Path.Combine(data.Path, DataLock.FileName))); // nothing is left behind
        File.WriteAllText(Path.Combine(data.Path, DataLock.FileName), ""); // left after a power cut: does not block the next start
        using var again = DataLock.TryAcquire(data.Path, TimeSpan.Zero);
        Assert.NotNull(again);
    }

    [Fact]
    public void A_folder_that_cannot_hold_the_lock_file_does_not_stop_the_start()
    {
        using var data = new TempDir();
        using var l = DataLock.TryAcquire(Path.Combine(data.Path, "nie-ma"), TimeSpan.Zero);
        Assert.NotNull(l);
    }

    [Fact]
    public async Task A_show_request_reaches_the_running_Fototeka_without_folders()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") return; // see below
        using var data = new TempDir();
        using var cts = new CancellationTokenSource();
        var got = new TaskCompletionSource<List<string>>();
        SingleInstance.Listen(data.Path, f => got.TrySetResult(f), cts.Token);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!SingleInstance.ShowRunning(data.Path) && DateTime.UtcNow < until) Thread.Sleep(50);
        Assert.Empty(await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        cts.Cancel();
    }

    [Fact]
    public async Task A_running_Fototeka_gets_the_folders_and_none_running_means_false()
    {
        // GitHub's runner is elevated: its pipe owner check differs
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") return;
        using var data = new TempDir();
        Assert.False(SingleInstance.SendToRunning(data.Path, [@"C:\x"]));
        using var cts = new CancellationTokenSource();
        var got = new TaskCompletionSource<List<string>>();
        SingleInstance.Listen(data.Path, f => got.TrySetResult(f), cts.Token);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!SingleInstance.SendToRunning(data.Path, [@"D:\A", @"D:\B ć"]) && DateTime.UtcNow < until) Thread.Sleep(50);
        Assert.Equal([@"D:\A", @"D:\B ć"], await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        using var other = new TempDir(); // another data folder (test profile) has its own Fototeka
        Assert.False(SingleInstance.SendToRunning(other.Path, [@"D:\A"]));
        cts.Cancel();
    }
}
