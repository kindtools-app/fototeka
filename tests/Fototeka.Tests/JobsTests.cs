namespace Fototeka.Tests;

/// <summary>Background jobs the page follows (Jobs.cs): progress, "Przerwij", the result kept for a while, then dropped.</summary>
public class JobsTests
{
    sealed class TestProgress : JobProgress
    {
        public int Mine;
        protected override void AddTo(Dictionary<string, object?> json) => json["mine"] = Mine;
    }

    static JobProgress WaitFinished(string id)
    {
        for (int i = 0; i < 500; i++)
        {
            var p = Jobs.Get(id);
            Assert.NotNull(p);
            if (p!.Finished) return p;
            Thread.Sleep(10);
        }
        throw new TimeoutException("job did not finish");
    }

    [Fact]
    public void A_job_reports_its_progress_and_its_own_fields_and_ends()
    {
        var prog = new TestProgress { Total = 2, TotalBytes = 30 };
        bool doneRan = false;
        var id = Jobs.Start(prog, "test", _ =>
        {
            prog.Processed = 2; prog.Bytes = 30; prog.Mine = 7;
            prog.Fail("b.jpg", "zajęty");
        }, done: () => doneRan = !prog.Finished); // "done" runs before the job counts as finished

        var p = WaitFinished(id);
        Assert.True(doneRan);
        var json = p.Snapshot();
        Assert.Equal(2, json["processed"]);
        Assert.Equal(30L, json["bytes"]);
        Assert.Equal(7, json["mine"]);
        Assert.Equal(false, json["cancelled"]);
        Assert.Null(json["error"]);
        Assert.Single((List<FileOps.Failure>)json["failed"]!);
        Assert.Null(json["current"]);
    }

    [Fact]
    public void Przerwij_stops_a_running_job_and_does_nothing_once_it_ended()
    {
        var prog = new TestProgress();
        using var started = new ManualResetEventSlim();
        var id = Jobs.Start(prog, "test", ct =>
        {
            started.Set();
            while (true) { ct.ThrowIfCancellationRequested(); Thread.Sleep(5); }
        });
        Assert.True(started.Wait(5000));
        Assert.True(Jobs.Cancel(id));

        var p = WaitFinished(id);
        Assert.True(p.Cancelled);
        Assert.Null(p.Error);
        Assert.False(Jobs.Cancel(id));      // ended: its token source is disposed, nothing to stop and no exception
        Assert.False(Jobs.Cancel("nie-ma"));
    }

    [Fact]
    public void A_failing_job_ends_with_its_message()
    {
        var prog = new TestProgress();
        var id = Jobs.Start(prog, "test", _ => throw new IOException("Dysk jest pełny."));
        var p = WaitFinished(id);
        Assert.Equal("Dysk jest pełny.", p.Error);
        Assert.False(p.Cancelled);
    }

    [Fact]
    public void A_finished_job_is_kept_for_a_while_then_dropped_without_a_new_job_starting()
    {
        var prog = new TestProgress();
        var id = Jobs.Start(prog, "test", _ => { });
        WaitFinished(id);
        Assert.NotNull(Jobs.Get(id));                           // the page can still read the result

        prog.FinishedAt = DateTime.UtcNow - Jobs.KeepFinished - TimeSpan.FromMinutes(1);
        Assert.Null(Jobs.Get(id));                              // reading is enough to drop it: no new job needed
    }
}
