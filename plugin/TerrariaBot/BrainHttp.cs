// TerrariaBot: минимальный HTTP мозг->тело (P1): GET /order, POST /telemetry.
using System.Collections.Concurrent;
using System.Net;
using System.Text;
namespace FakePlayer;

internal static class BrainHttp
{
    private static HttpListener? _l; private static Thread? _t;
    private static long _seq;
    private static readonly ConcurrentDictionary<string, (long seq, string kind, int x, int y)> _orders = new();
    private static readonly ConcurrentDictionary<string, string> _tel = new();

    internal static void Start(int port)
    {
        _l = new HttpListener(); _l.Prefixes.Add($"http://127.0.0.1:{port}/"); _l.Start();
        _t = new Thread(Loop) { IsBackground = true, Name = "BrainHttp" }; _t.Start();
        Plugin.Log($"[brain] HTTP слушает 127.0.0.1:{port}");
    }
    internal static void Stop() { try { _l?.Stop(); _l?.Close(); } catch { } _l = null; }
    internal static void SetOrder(string name, string kind, int x, int y)
        => _orders[name] = (Interlocked.Increment(ref _seq), kind, x, y);
    internal static string? Tel(string name) => _tel.TryGetValue(name, out var s) ? s : null;

    private static void Loop()
    {
        while (_l != null && _l.IsListening)
        {
            HttpListenerContext c; try { c = _l.GetContext(); } catch { break; }
            try { Route(c); } catch { try { c.Response.StatusCode = 500; c.Response.Close(); } catch { } }
        }
    }
    private static void Route(HttpListenerContext c)
    {
        string path = c.Request.Url?.AbsolutePath ?? ""; string name = c.Request.QueryString["name"] ?? "";
        string body = ""; int code = 200;
        if (path == "/order" && c.Request.HttpMethod == "GET")
        {
            var o = _orders.TryGetValue(name, out var v) ? v : (0, "idle", 0, 0);
            body = $"{{\"seq\":{o.seq},\"kind\":\"{o.kind}\",\"x\":{o.x},\"y\":{o.y}}}";
        }
        else if (path == "/telemetry" && c.Request.HttpMethod == "POST")
        {
            using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8);
            _tel[name] = r.ReadToEnd(); body = "{\"ok\":true}";
        }
        else { code = 404; body = "{\"err\":\"not-found\"}"; }
        var buf = Encoding.UTF8.GetBytes(body);
        c.Response.StatusCode = code; c.Response.ContentType = "application/json";
        c.Response.ContentLength64 = buf.Length; c.Response.OutputStream.Write(buf, 0, buf.Length); c.Response.Close();
    }
}