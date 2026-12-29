using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using TerrariaBot.Contracts;

namespace FakePlayer;

/// <summary>Внутренний контракт между серверным мозгом и менеджером настоящего Terraria-клиента.</summary>
internal static class BrainHttp
{
    private sealed record BrainOrder(
        long Seq, string Kind, int X, int Y, string Arg, long ExpiresAtTick);

    private sealed class RequestBodyTooLargeException : Exception { }
    private const int MaxRequestBodyBytes = 64 * 1024;
    private const int MaxBotNameLength = 64;
    private const int MaxChatTextLength = 512;

    private static HttpListener? _listener;
    private static Thread? _thread;
    private static long _seq;
    private static readonly object OrderGate = new();
    private static readonly ConcurrentDictionary<string, BrainOrder> Orders =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> Telemetry =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> PendingSay =
        new(StringComparer.OrdinalIgnoreCase);
    // Immutable JSON snapshot is refreshed on the server game thread, then read by HTTP workers.
    private static string _npcMetadataJson = JsonSerializer.Serialize(
        new BrainNpcMetadataEnvelope(BrainContract.CurrentVersion, Array.Empty<BrainNpcMetadata>()));

    internal static void Start(int port)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _listener = listener;
        _thread = new Thread(() => Loop(listener))
        {
            IsBackground = true,
            Name = "BrainHttp",
        };
        _thread.Start();
        Plugin.Log($"[brain] HTTP слушает 127.0.0.1:{port}");
    }

    internal static void Stop()
    {
        var listener = _listener;
        _listener = null;
        try { listener?.Stop(); } catch { }
        try { listener?.Close(); } catch { }
        try
        {
            if (_thread != null && _thread != Thread.CurrentThread)
                _thread.Join(1000);
        }
        catch { }
        _thread = null;
        lock (OrderGate) Orders.Clear();
        Telemetry.Clear();
        PendingSay.Clear();
        Volatile.Write(ref _npcMetadataJson, JsonSerializer.Serialize(
            new BrainNpcMetadataEnvelope(BrainContract.CurrentVersion, Array.Empty<BrainNpcMetadata>())));
    }

    /// <summary>Called on the game thread; the HTTP listener only reads the immutable JSON snapshot.</summary>
    internal static void RefreshNpcMetadata()
    {
        var source = Main.npc;
        if (source == null) return;

        var active = new List<BrainNpcMetadata>(Math.Min(source.Length, 64));
        for (int i = 0; i < source.Length; i++)
        {
            var npc = source[i];
            if (npc == null || !npc.active || npc.life <= 0 || npc.damage <= 0 ||
                npc.friendly || npc.townNPC || npc.catchItem > 0)
                continue;

            float x = npc.position.X;
            float y = npc.position.Y;
            int width = npc.width;
            int height = npc.height;
            if (!float.IsFinite(x) || !float.IsFinite(y) ||
                width <= 0 || height <= 0 || width > 2048 || height > 2048)
                continue;

            active.Add(new BrainNpcMetadata(
                i, npc.type, x, y, width, height,
                Math.Clamp(npc.damage, 1, short.MaxValue),
                Math.Max(1, npc.life)));
        }

        string json = JsonSerializer.Serialize(
            new BrainNpcMetadataEnvelope(BrainContract.CurrentVersion, active.ToArray()));
        Volatile.Write(ref _npcMetadataJson, json);
    }

    internal static bool SetOrder(string name, string kind, int x, int y)
        => SetOrder(name, kind, x, y, "", 0);

    internal static bool SetOrder(string name, string kind, int x, int y, string arg, int ttlTicks)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Bot name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(kind))
            throw new ArgumentException("Order kind is required.", nameof(kind));

        arg ??= "";
        ttlTicks = Math.Max(0, ttlTicks);
        long expiresAt = ttlTicks > 0 ? Plugin.Tick + ttlTicks : 0;

        lock (OrderGate)
        {
            if (Orders.TryGetValue(name, out var current) &&
                SameLogicalOrder(current, kind, x, y, arg) &&
                !IsDone(name, current))
            {
                // Повторная выдача той же цели продлевает её TTL, не меняя seq.
                Orders[name] = current with
                {
                    X = x,
                    Y = y,
                    Arg = arg,
                    ExpiresAtTick = expiresAt,
                };
                return false;
            }

            Orders[name] = new BrainOrder(
                Interlocked.Increment(ref _seq), kind, x, y, arg, expiresAt);
            return true;
        }
    }

    internal static BrainOrderEnvelope CurrentOrder(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new BrainOrderEnvelope(BrainContract.CurrentVersion, 0, "idle", 0, 0, "", false, 0);
        Orders.TryGetValue(name, out var order);
        order ??= new BrainOrder(0, "idle", 0, 0, "", 0);
        bool hasTtl = order.ExpiresAtTick > 0;
        int remaining = hasTtl ? (int)Math.Clamp(order.ExpiresAtTick - Plugin.Tick, 0, int.MaxValue) : 0;
        return new BrainOrderEnvelope(BrainContract.CurrentVersion, order.Seq, order.Kind,
            order.X, order.Y, order.Arg, hasTtl, remaining);
    }

    internal static bool ReportExternalTelemetry(BrainTelemetryEnvelope telemetry)
    {
        if (telemetry == null ||
            telemetry.ContractVersion != BrainContract.CurrentVersion ||
            string.IsNullOrWhiteSpace(telemetry.Name) ||
            telemetry.Name.Length > MaxBotNameLength ||
            telemetry.Seq <= 0 ||
            string.IsNullOrWhiteSpace(telemetry.State) ||
            telemetry.State.Length > 32 ||
            string.IsNullOrWhiteSpace(telemetry.Action) ||
            telemetry.Action.Length > 32 ||
            telemetry.PosTile is not { Length: 2 })
            return false;
        if (!Orders.TryGetValue(telemetry.Name, out var current) || current.Seq != telemetry.Seq)
            return false;
        Telemetry[telemetry.Name] = JsonSerializer.Serialize(telemetry);
        return true;
    }

    internal static bool IsDone(string name)
    {
        return Orders.TryGetValue(name, out var order) && IsDone(name, order);
    }

    private static bool IsDone(string name, BrainOrder order)
    {
        if (order.ExpiresAtTick > 0 && Plugin.Tick >= order.ExpiresAtTick)
            return true;

        if (!Telemetry.TryGetValue(name, out string? json))
            return false;

        try
        {
            var telemetry = JsonSerializer.Deserialize<BrainTelemetryEnvelope>(json);
            return telemetry != null &&
                   telemetry.ContractVersion == BrainContract.CurrentVersion &&
                   telemetry.Seq == order.Seq &&
                   telemetry.Done;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool SameLogicalOrder(BrainOrder current, string kind, int x, int y, string arg)
    {
        if (!string.Equals(current.Kind, kind, StringComparison.Ordinal) ||
            !string.Equals(OrderIdentityArg(current.Kind, current.Arg),
                OrderIdentityArg(kind, arg), StringComparison.Ordinal))
            return false;

        return kind is "fight" or "attack" || (current.X == x && current.Y == y);
    }

    private static string OrderIdentityArg(string kind, string arg)
        => kind is "mine" or "gather" ? arg.Split('|', 2)[0] : arg;

    internal static string? Tel(string name)
        => Telemetry.TryGetValue(name, out var value) ? value : null;

    internal static void RemoveBot(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (OrderGate)
            Orders.TryRemove(name, out _);
        Telemetry.TryRemove(name, out _);
        PendingSay.TryRemove(name, out _);
    }

    internal static void Say(string name, string text)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        PendingSay[name] = text ?? "";
    }

    private static void Loop(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = listener.GetContext(); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            try { Route(context); }
            catch (RequestBodyTooLargeException)
            {
                try { Write(context.Response, 413, "{\"err\":\"body-too-large\"}"); }
                catch { }
            }
            catch (Exception ex)
            {
                Plugin.LogError("[brain] request failed", ex);
                try { Write(context.Response, 500, "{\"err\":\"internal-error\"}"); }
                catch { }
            }
        }
    }

    private static void Route(HttpListenerContext context)
    {
        string path = context.Request.Url?.AbsolutePath ?? "";
        string name = context.Request.QueryString["name"] ?? "";

        if (name.Length > MaxBotNameLength)
        {
            Write(context.Response, 400, "{\"err\":\"name-too-long\"}");
            return;
        }

        if (path == "/order" && context.Request.HttpMethod == "GET")
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                Write(context.Response, 400, "{\"err\":\"name-required\"}");
                return;
            }

            Orders.TryGetValue(name, out var order);
            order ??= new BrainOrder(0, "idle", 0, 0, "", 0);
            bool hasTtl = order.ExpiresAtTick > 0;
            int remaining = hasTtl
                ? (int)Math.Clamp(order.ExpiresAtTick - Plugin.Tick, 0, int.MaxValue)
                : 0;
            string body = JsonSerializer.Serialize(new BrainOrderEnvelope(
                BrainContract.CurrentVersion,
                order.Seq,
                order.Kind,
                order.X,
                order.Y,
                order.Arg,
                hasTtl,
                remaining));
            Write(context.Response, 200, body);
            return;
        }

        if (path == "/tilemeta" && context.Request.HttpMethod == "GET")
        {
            Write(context.Response, 200, CreateTileMetadataJson());
            return;
        }

        if (path == "/npcmeta" && context.Request.HttpMethod == "GET")
        {
            Write(context.Response, 200, Volatile.Read(ref _npcMetadataJson));
            return;
        }

        if (path == "/telemetry" && context.Request.HttpMethod == "POST")
        {
            string json = ReadBody(context.Request);
            try
            {
                var telemetry = JsonSerializer.Deserialize<BrainTelemetryEnvelope>(json);
                if (telemetry == null ||
                    telemetry.ContractVersion != BrainContract.CurrentVersion ||
                    string.IsNullOrWhiteSpace(telemetry.Name) ||
                    telemetry.Name.Length > MaxBotNameLength ||
                    telemetry.Seq <= 0 ||
                    string.IsNullOrWhiteSpace(telemetry.State) ||
                    telemetry.State.Length > 32 ||
                    string.IsNullOrWhiteSpace(telemetry.Action) ||
                    telemetry.Action.Length > 32 ||
                    telemetry.PosTile is not { Length: 2 })
                {
                    Write(context.Response, 400, "{\"err\":\"invalid-telemetry\"}");
                    return;
                }

                bool accepted = false;
                if (Orders.TryGetValue(telemetry.Name, out var current) &&
                    current.Seq == telemetry.Seq)
                {
                    Telemetry[telemetry.Name] = json;
                    accepted = true;
                }
                Write(context.Response, 200, JsonSerializer.Serialize(new { ok = true, accepted }));
            }
            catch (JsonException)
            {
                Write(context.Response, 400, "{\"err\":\"invalid-json\"}");
            }
            return;
        }

        if (path == "/say" && context.Request.HttpMethod == "GET")
        {
            PendingSay.TryRemove(name, out string? text);
            Write(context.Response, 200, JsonSerializer.Serialize(new { text = text ?? "" }));
            return;
        }

        if (path == "/say" && context.Request.HttpMethod == "POST")
        {
            string json = ReadBody(context.Request);
            try
            {
                using var doc = JsonDocument.Parse(json);
                string botName = doc.RootElement.TryGetProperty("name", out var n)
                    ? n.GetString() ?? name : name;
                string text = doc.RootElement.TryGetProperty("text", out var t)
                    ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(botName) || botName.Length > MaxBotNameLength ||
                    text.Length > MaxChatTextLength)
                {
                    Write(context.Response, 400, "{\"err\":\"invalid-say\"}");
                    return;
                }
                if (text.Length > 0)
                    PendingSay[botName] = text;
            }
            catch (JsonException)
            {
                Write(context.Response, 400, "{\"err\":\"invalid-json\"}");
                return;
            }
            Write(context.Response, 200, "{\"ok\":true}");
            return;
        }

        Write(context.Response, path is "/order" or "/telemetry" or "/say" ? 405 : 404,
            "{\"err\":\"not-found\"}");
    }

    private static string CreateTileMetadataJson()
    {
        bool[] solidSource = Main.tileSolid;
        bool[] solidTopSource = Main.tileSolidTop;
        bool[] ropeSource = Main.tileRope;
        bool[] closedDoorSource = TileID.Sets.ForAdvancedCollision.ClosedDoors;

        int count = Math.Clamp(new[]
        {
            solidSource.Length,
            solidTopSource.Length,
            ropeSource.Length,
            closedDoorSource.Length,
        }.Max(), 1, ushort.MaxValue + 1);

        var solid = new bool[count];
        var solidTop = new bool[count];
        var rope = new bool[count];
        var closedDoors = new bool[count];

        for (int i = 0; i < count; i++)
        {
            // Отсутствие значения в solid-таблице не должно создавать проход
            // сквозь неизвестный тип тайла в кастомной сборке.
            solid[i] = i >= solidSource.Length || solidSource[i];
            solidTop[i] = i < solidTopSource.Length && solidTopSource[i];
            rope[i] = i < ropeSource.Length && ropeSource[i];
            closedDoors[i] = i < closedDoorSource.Length && closedDoorSource[i];
        }

        return JsonSerializer.Serialize(new BrainTileMetadataEnvelope(
            BrainContract.CurrentVersion,
            count,
            solid,
            solidTop,
            rope,
            closedDoors));
    }

    private static string ReadBody(HttpListenerRequest request)
    {
        if (request.ContentLength64 > MaxRequestBodyBytes)
            throw new RequestBodyTooLargeException();

        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];
        int total = 0;
        while (true)
        {
            int read = request.InputStream.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            total += read;
            if (total > MaxRequestBodyBytes)
                throw new RequestBodyTooLargeException();
            output.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static void Write(HttpListenerResponse response, int statusCode, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes, 0, bytes.Length);
        response.Close();
    }
}
