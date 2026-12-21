namespace Fototeka;

/// <summary>
/// One operation at a time that moves or deletes the user's files: Recycle Bin, duplicates (and their "Cofnij"), moving /
/// copying a selection. Two at once could each see "another copy stays" before the other one acts and together remove
/// every copy of a photo. A second operation is refused at once with a message, never queued: a long copy would otherwise
/// hold its request open for minutes.
/// </summary>
static class FileJobs
{
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>The gate, or null while another operation runs. Dispose it to let the next one in.</summary>
    public static IDisposable? TryEnter() => Gate.Wait(0) ? new Releaser() : null;

    public static string BusyText => T("Trwa inna operacja na plikach (przenoszenie, kopiowanie albo usuwanie). Poczekaj, aż się skończy.");

    sealed class Releaser : IDisposable
    {
        int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) Gate.Release(); }
    }
}
