using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace Fototeka;

/// <summary>
/// The port of the page. A fixed one keeps the WebView's localStorage (view settings) between runs; when it is taken, any
/// free one. The server gets the very socket that was bound here: a port that was only checked and let go could be taken
/// by another Fototeka (another data folder) starting at the same moment, and this one then did not start.
/// </summary>
public static class ListenPort
{
    public const int Preferred = 47815;

    public static Socket Bind(EndPoint wanted)
    {
        try { return Listening(wanted); }
        catch (SocketException) when (wanted is IPEndPoint { Port: not 0 } ip) { return Listening(new IPEndPoint(ip.Address, 0)); }
    }

    /// <summary>Listens at once: where two sockets may bind the same port, only one of them can listen on it. The server
    /// calls Listen again, which changes nothing.</summary>
    static Socket Listening(EndPoint at)
    {
        var s = SocketTransportOptions.CreateDefaultBoundListenSocket(at);
        try { s.Listen(512); return s; }
        catch { s.Dispose(); throw; }
    }
}
