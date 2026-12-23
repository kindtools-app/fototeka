using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Fototeka;

/// <summary>
/// One Fototeka per data folder and Windows session. Another data folder (a test profile, FOTOTEKA_DATA) has its own
/// lock and its own pipe: through the pipe a second start hands its folders to the running one, or only brings it to the
/// front. The lock is owned by the thread that acquired it (Main): dispose it there.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    readonly Mutex _mutex;
    bool _disposed;

    SingleInstance(Mutex mutex) => _mutex = mutex;

    public static string MutexName(string dataDir) => @"Local\Kindtools.Fototeka-" + DataHash(dataDir);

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

    // ---------------------------------------------------------------- a second start talks to the running Fototeka

    /// <summary>Per Windows session and data folder (a test profile has its own Fototeka).</summary>
    static string PipeName(string dataDir) => $"Fototeka-{System.Diagnostics.Process.GetCurrentProcess().SessionId}-{DataHash(dataDir)}";

    /// <summary>Short hash of the data folder: names the pipe and the single-instance lock of that data folder.</summary>
    public static string DataHash(string dataDir) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToLowerInvariant())))[..12];

    /// <summary>Sent instead of folders by a second start: the running Fototeka only comes to the front.</summary>
    public const string ShowRequest = "\u0001show";

    /// <summary>Second start without folders: brings the running Fototeka to the front. False when none answers.</summary>
    public static bool ShowRunning(string dataDir) => SendToRunning(dataDir, [ShowRequest]);

    /// <summary>Second start: gives the folders to the Fototeka that runs with this data folder. False when none runs.</summary>
    public static bool SendToRunning(string dataDir, IReadOnlyList<string> folders)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(dataDir), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            AllowSetForegroundWindow(-1); // so the running window may come to the front
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", folders));
            pipe.Write(bytes);
            pipe.Flush();
            return true;
        }
        catch { return false; }
    }

    /// <summary>The running Fototeka: listens for second starts until <paramref name="ct"/> ends.</summary>
    public static void Listen(string dataDir, Action<List<string>> received, CancellationToken ct)
    {
        var name = PipeName(dataDir);
        Task.Run(async () =>
        {
            bool first = true;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var pipe = Server(name, first);
                    first = false;
                    await pipe.WaitForConnectionAsync(ct);
                    using var ms = new MemoryStream();
                    var readAll = pipe.CopyToAsync(ms, ct);
                    if (await Task.WhenAny(readAll, Task.Delay(5000, ct)) != readAll) continue; // a client that sends nothing
                    var lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    bool show = lines.Contains(ShowRequest);
                    var folders = lines.Where(l => l != ShowRequest).Take(50).ToList();
                    if (folders.Count > 0 || show) received(folders); // no folders: just come to the front
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) when (first) { return; } // another Fototeka with this data folder already listens
                catch (Exception ex)
                {
                    FileOps.Log($"druga kopia: {ex.Message}");
                    try { await Task.Delay(1000, ct); } catch { return; }
                }
            }
        }, ct);
    }

    /// <summary>Only this user, never over the network, and the name claimed by the first instance.</summary>
    static NamedPipeServerStream Server(string name, bool first)
    {
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User!;
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}
