using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fototeka.WindowTest;

/// <summary>The page in the program's window, driven over the DevTools protocol (WebView2 with a debugging port).</summary>
sealed class Page : IDisposable
{
    readonly ClientWebSocket _ws = new();
    int _id;

    public static async Task<Page> Connect(int port, TimeSpan wait)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            try
            {
                var list = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json"))!.AsArray();
                var target = list.FirstOrDefault(t => (string?)t!["type"] == "page" && ((string?)t["url"] ?? "").StartsWith("http://127.0.0.1"));
                if (target != null)
                {
                    var page = new Page();
                    await page._ws.ConnectAsync(new Uri((string)target["webSocketDebuggerUrl"]!), CancellationToken.None);
                    return page;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
            await Task.Delay(200);
        }
        throw new InvalidOperationException("strona Fototeki nie wystartowała");
    }

    async Task<JsonNode> Call(string method, object args)
    {
        var id = ++_id;
        await _ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = args }), WebSocketMessageType.Text, true, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var buf = new byte[65536];
        while (true)
        {
            var text = new MemoryStream();
            WebSocketReceiveResult r;
            do { r = await _ws.ReceiveAsync(buf, timeout.Token); text.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
            var msg = JsonNode.Parse(Encoding.UTF8.GetString(text.ToArray()))!;
            if ((int?)msg["id"] != id) continue; // an event, not our answer
            if (msg["error"] is { } e) throw new InvalidOperationException($"{method}: {e.ToJsonString()}");
            return msg["result"]!;
        }
    }

    /// <summary>Runs an expression (or an async function's body with return) and gives its value.</summary>
    public async Task<JsonNode?> Eval(string js)
    {
        if (js.Contains("return ") && !js.StartsWith('(')) js = "(async () => {" + js + "})()";
        var r = await Call("Runtime.evaluate", new { expression = js, awaitPromise = true, returnByValue = true });
        if (r["exceptionDetails"] is { } ex) throw new InvalidOperationException("strona: " + ((string?)ex["exception"]?["description"] ?? ex.ToJsonString()));
        return r["result"]?["value"];
    }

    public async Task<bool> Until(string js, int ms)
    {
        for (var end = Environment.TickCount64 + ms; ;)
        {
            if ((bool?)await Eval("!!(" + js + ")") == true) return true;
            if (Environment.TickCount64 > end) return false;
            await Task.Delay(20);
        }
    }

    public async Task Key(string key, int code, string? text = null)
    {
        await Call("Input.dispatchKeyEvent", new { type = text == null ? "rawKeyDown" : "keyDown", key, code = key, windowsVirtualKeyCode = code, text = text ?? "" });
        await Call("Input.dispatchKeyEvent", new { type = "keyUp", key, code = key, windowsVirtualKeyCode = code });
    }
    public Task Right() => Key("ArrowRight", 39);
    public Task Left() => Key("ArrowLeft", 37);
    public Task Esc() => Key("Escape", 27);
    public Task Space() => Key(" ", 32, " ");
    public Task P() => Key("p", 80, "p");

    public Task Wheel(double x, double y, int deltaY) => Call("Input.dispatchMouseEvent", new { type = "mouseWheel", x, y, deltaX = 0, deltaY });
    /// <summary>Two fingers on a touchpad, as Chromium makes it from the real gesture (mouse = touchpad).</summary>
    public Task Pinch(double x, double y, double scaleFactor) =>
        Call("Input.synthesizePinchGesture", new { x, y, scaleFactor, relativeSpeed = 1200, gestureSourceType = "mouse" });
    /// <summary>The browser drops what the page no longer uses, as it does by itself sooner or later.</summary>
    public async Task FreeMemory()
    {
        await Call("HeapProfiler.collectGarbage", new { });
        await Call("Memory.simulatePressureNotification", new { level = "critical" });
    }
    public Task Reload() => Call("Page.reload", new { });

    public void Dispose() => _ws.Dispose();
}
