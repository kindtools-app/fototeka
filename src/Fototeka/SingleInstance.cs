namespace Fototeka;

/// <summary>
/// One Fototeka per data folder and Windows session. Another data folder (a test profile, FOTOTEKA_DATA) has its own
/// lock, like its own pipe. Owned by the thread that acquired it (Main): dispose it there.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    readonly Mutex _mutex;
    bool _disposed;

    SingleInstance(Mutex mutex) => _mutex = mutex;

    public static string MutexName(string dataDir) => @"Local\Kindtools.Fototeka-" + ExplorerMenu.DataHash(dataDir);

    /// <summary>The lock of <paramref name="dataDir"/>, or null when another Fototeka holds it (after <paramref name="wait"/>).</summary>
    public static SingleInstance? TryAcquire(string dataDir, TimeSpan wait)
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName(dataDir));
        bool owned;
        try { owned = mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { owned = true; } // the previous Fototeka ended without releasing it: ours now
        if (owned) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mutex.ReleaseMutex(); }
        catch (ApplicationException) { } // not the owning thread: Windows releases it when the process ends
        _mutex.Dispose();
    }
}
