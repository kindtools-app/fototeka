namespace Fototeka;

/// <summary>
/// A background job whose result belongs to one state of the library (content hashes, similar photos, AI index).
/// One run at a time, never while a scan runs. The run remembers the generation it started from and its result counts
/// as ready only while that generation is still current; when it changed meanwhile (a scan finished, a photo was
/// rotated…), the job runs again — at once if possible, else on the next <see cref="Start"/> / <see cref="Resume"/>.
/// Progress (<see cref="Done"/>, <see cref="Total"/>) is set by the work (Interlocked for Done).
/// </summary>
public sealed class LibraryJob
{
    readonly Library _library;
    readonly string _name;
    readonly Func<long, Task<bool>> _work;
    readonly Func<long> _generation;
    readonly object _lock = new();
    long _readyFor = -1;
    bool _wanted;

    public int Done, Total;
    public bool Running { get; private set; }
    public string? Error { get; private set; }

    /// <param name="work">gets the generation it runs for; returns true when the result is complete</param>
    /// <param name="generation">what the result depends on (default: the library's scan generation)</param>
    public LibraryJob(Library library, string name, Func<long, Task<bool>> work, Func<long>? generation = null)
    {
        _library = library;
        _name = name;
        _work = work;
        _generation = generation ?? (() => library.ScanGen);
    }

    public LibraryJob(Library library, string name, Func<long, bool> work, Func<long>? generation = null)
        : this(library, name, gen => Task.FromResult(work(gen)), generation) { }

    /// <summary>The last result belongs to the current state of the library.</summary>
    public bool Ready { get { lock (_lock) return !Running && _readyFor == _generation(); } }

    /// <summary>Starts a run unless one runs, a scan runs, or the result is up to date. Returns true when it started.</summary>
    public bool Start()
    {
        lock (_lock)
        {
            _wanted = true;
            if (Running || _library.Scanning || _readyFor == _generation()) return false;
            Running = true;
            Done = Total = 0;
            Error = null;
        }
        Task.Run(Run);
        return true;
    }

    /// <summary>Once asked for, a result made stale meanwhile is made again (called when the page polls the state).</summary>
    public void Resume()
    {
        bool wanted;
        lock (_lock) wanted = _wanted && !Running;
        if (wanted) Start();
    }

    async Task Run()
    {
        var gen = _generation();
        bool complete = false;
        try { complete = await _work(gen); }
        catch (Exception ex)
        {
            Error = ex.Message;
            FileOps.Log($"{_name}: przerwane błędem: {ex}");
        }
        finally
        {
            lock (_lock)
            {
                // only a result for the items as they are now counts (a scan / edit during the run changed them)
                if (complete && _generation() == gen) _readyFor = gen;
                Running = false;
            }
        }
        if (complete && _generation() != gen) Start(); // changed meanwhile: do the new / changed items too
    }
}
