// TerrariaBot: HTTP мост мозг->тело: приказы, телеметрия и чат (P1.3/P4).
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
namespace FakePlayer;

internal static class BrainHttp
{
    private static HttpListener? _l; private static Thread? _t;
    private static long _seq;
    private static readonly object OrderGate = new();
    private static readonly ConcurrentDictionary<string, (long seq, string kind, int x, int y, string arg, int ttlTicks)> _orders = new();
    private static readonly ConcurrentDictionary<string, string> _tel = new();
    private static readonly ConcurrentDictionary<string, string> _say = new();

    internal static void Start(int port)
    {
        _l = new HttpListener(); _l.Prefixes.Add($"http://127.0.0.1:{port}/"); _l.Start();
        _t = new Thread(Loop) { IsBackground = true, Name = "BrainHttp" }; _t.Start();
        Plugin.Log($"[brain] HTTP слушает 127.0.0.1:{port}");
    }
    internal static void Stop() { try { _l?.Stop(); _l?.Close(); } catch { } _l = null; }
    internal static bool SetOrder(string name, string kind, int x, int y)
        => SetOrder(name, kind, x, y, "", 0);
    internal static bool SetOrder(string name, string kind, int x, int y, string arg, int ttlTicks)
    {
        arg ??= "";
        lock (OrderGate)
        {
            if (_orders.TryGetValue(name, out var current) &&
                SameLogicalOrder(current, kind, x, y, arg))
            {
                if (!IsDone(name, current.seq))
                {
                    _orders[name] = (current.seq, kind, x, y, arg, Math.Max(0, ttlTicks));
                    return false;
                }
            }
            _orders[name] = (Interlocked.Increment(ref _seq), kind, x, y, arg, Math.Max(0, ttlTicks));
            return true;
        }
    }
    internal static bool IsDone(string name)
    {
        if (!_orders.TryGetValue(name, out var order)) return false;
        return IsDone(name, order.seq);
    }

    private static bool IsDone(string name, long seq)
    {
        if (!_tel.TryGetValue(name, out var json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("seq", out var s) && s.GetInt64() == seq &&
                   doc.RootElement.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static bool SameLogicalOrder(
        (long seq, string kind, int x, int y, string arg, int ttlTicks) current,
        string kind, int x, int y, string arg)
    {
        if (!string.Equals(current.kind, kind, StringComparison.Ordinal) ||
            !string.Equals(OrderIdentityArg(current.kind, current.arg), OrderIdentityArg(kind, arg), StringComparison.Ordinal))
            return false;
        return kind is "fight" or "attack" || (current.x == x && current.y == y);
    }

    private static string OrderIdentityArg(string kind, string arg)
        => kind is "mine" or "gather" ? arg.Split('|', 2)[0] : arg;

    internal static string? Tel(string name) => _tel.TryGetValue(name, out var s) ? s : null;
    internal static void Say(string name, string text) => _say[name] = text;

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
            var o = _orders.TryGetValue(name, out var v) ? v : (0, "idle", 0, 0, "", 0);
            using var ms = new MemoryStream();
            using (var jw = new Utf8JsonWriter(ms))
            {
                jw.WriteStartObject();
                jw.WriteNumber("seq", o.seq);
                jw.WriteString("kind", o.kind);
                jw.WriteNumber("x", o.x);
                jw.WriteNumber("y", o.y);
                jw.WriteString("arg", o.arg);
                jw.WriteNumber("ttlTicks", o.ttlTicks);
                jw.WriteEndObject();
            }
            body = Encoding.UTF8.GetString(ms.ToArray());
        }
        else if (path == "/telemetry" && c.Request.HttpMethod == "POST")
        {
            using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8);
            string json = r.ReadToEnd();
            try
            {
                using var doc = JsonDocument.Parse(json);
                string botName = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? name : name;
                _tel[botName] = json;
            }
            catch { }
            body = "{\"ok\":true}";
        }
        else if (path == "/say" && c.Request.HttpMethod == "GET")
        {
            _say.TryRemove(name, out string? text);
            body = JsonSerializer.Serialize(new { text = text ?? "" });
        }
        else if (path == "/say" && c.Request.HttpMethod == "POST")
        {
            using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8);
            string json = r.ReadToEnd();
            try
            {
                using var doc = JsonDocument.Parse(json);
                string botName = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? name : name;
                string text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                if (text.Length > 0 && botName.Length > 0) _say[botName] = text;
            }
            catch { }
            body = "{\"ok\":true}";
        }
        else { code = 404; body = "{\"err\":\"not-found\"}"; }
        var buf = Encoding.UTF8.GetBytes(body);
        c.Response.StatusCode = code; c.Response.ContentType = "application/json";
        c.Response.ContentLength64 = buf.Length; c.Response.OutputStream.Write(buf, 0, buf.Length); c.Response.Close();
    }
}