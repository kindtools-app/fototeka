namespace Fototeka;

/// <summary>
/// One operation at a time that moves or deletes the user's files: Recycle Bin, duplicates (and their "Cofnij"), moving /
/// copying a selection. Two at once could each see "another copy stays" before the other one acts and together remove
/// every copy of a photo. A second operation is refused at once with a message, never queued: a long copy would otherwise
/// hold its request open for minutes.
/// Copying to an album and turning a photo only need the files to stay where they are: they may run side by side
/// (<see cref="TryShare"/>), but not together with an operation that moves or deletes (fototeka#88).
/// </summary>
static class FileJobs
{
    /// <summary>How long a move or a delete waits for photos being turned right now (a big WebP takes a few seconds).</summary>
    static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(8);

    static readonly object Lock = new();
    static bool _alone;
    static int _short, _long;

    /// <summary>For moving and deleting: nothing else runs. Null while another operation runs. Dispose it to let the next one in.</summary>
    public static IDisposable? TryEnter()
    {
        lock (Lock)
        {
            var until = DateTime.UtcNow + ShortWait;
            while (!_alone && _long == 0 && _short > 0)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(Lock, left)) break;
            }
            if (_alone || _long > 0 || _short > 0) return null;
            _alone = true;
            return new Releaser(() => _alone = false);
        }
    }

    /// <summary>For work that needs the files to stay where they are. Null while files are being moved or deleted.</summary>
    /// <param name="brief">done in a moment (turning a photo): a move waits for it instead of being refused</param>
    public static IDisposable? TryShare(bool brief)
    {
        lock (Lock)
        {
            if (_alone) return null;
            if (brief) _short++; else _long++;
            return new Releaser(() => { if (brief) _short--; else _long--; });
        }
    }

    public static string BusyText => T("Trwa inna operacja na plikach (przenoszenie, kopiowanie albo usuwanie). Poczekaj, aż się skończy.");

    sealed class Releaser(Action release) : IDisposable
    {
        bool _released;
        public void Dispose()
        {
            lock (Lock)
            {
                if (_released) return;
                _released = true;
                release();
                Monitor.PulseAll(Lock);
            }
        }
    }
}
