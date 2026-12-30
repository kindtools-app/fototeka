namespace Fototeka;

/// <summary>
/// A lock file in the data folder. <see cref="SingleInstance"/> only sees the Windows session it runs in: two accounts
/// signed in at the same time (or two computers with the data on a network drive) would still open the same "Dane" folder
/// and overwrite each other's settings, albums and backup lists. Windows closes the file when the process ends, whatever
/// the reason, so a crash never leaves the folder locked. fototeka#84.
/// </summary>
public sealed class DataLock : IDisposable
{
    public const string FileName = ".w-uzyciu";
    readonly FileStream? _file;

    DataLock(FileStream? file) => _file = file;

    /// <summary>
    /// The lock of <paramref name="dataDir"/>, or null when another Fototeka holds it (after <paramref name="wait"/>).
    /// A folder where the file can't be made (rights, a drive without locking) is used without a lock, as before.
    /// </summary>
    public static DataLock? TryAcquire(string dataDir, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                return new DataLock(new FileStream(Path.Combine(dataDir, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 32: sharing violation, 33: lock violation; "access denied" also while Windows is still deleting the old file
                bool used = (ex.HResult & 0xFFFF) is 32 or 33;
                if (DateTime.UtcNow < until) { Thread.Sleep(100); continue; }
                if (used) return null;
                FileOps.Log($"folder danych bez blokady: {ex.Message}");
                return new DataLock(null);
            }
        }
    }

    public void Dispose() => _file?.Dispose();
}
