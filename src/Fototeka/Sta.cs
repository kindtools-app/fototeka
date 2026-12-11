namespace Fototeka;

/// <summary>
/// Runs code on a new STA thread. The Windows Shell's COM objects (thumbnails, Recycle Bin, phones over MTP) need one,
/// while ASP.NET request handlers and the thread pool are MTA.
/// </summary>
public static class Sta
{
    /// <summary>Runs <paramref name="f"/> and waits for the result (rethrows its exception). After a timeout the thread
    /// keeps running (it can't be stopped): callers that repeat the call must not start another one meanwhile
    /// (see WindowsDeviceProvider.Phones).</summary>
    public static T Run<T>(Func<T> f, TimeSpan? timeout = null)
    {
        T result = default!;
        Exception? error = null;
        var t = Start(() => { try { result = f(); } catch (Exception ex) { error = ex; } });
        if (timeout is { } limit) { if (!t.Join(limit)) throw new TimeoutException(I18n.T("Urządzenie nie odpowiada.")); }
        else t.Join();
        if (error != null) throw error;
        return result;
    }

    public static void Run(Action a) => Run(() => { a(); return 0; });

    public static Task<T> RunAsync<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    /// <summary>Starts a background STA thread (does not wait).</summary>
    public static Thread Start(Action a, string? name = null)
    {
        var t = new Thread(() => a()) { IsBackground = true, Name = name };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t;
    }
}
