using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Terraria;
using TShockAPI;
using TShockAPI.Hooks;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// <summary>
/// Мост «чат → локальная LLM (llama.cpp) → действие бота».
/// Игровой поток никогда не блокируется: запросы к LLM обрабатывает фоновый воркер,
/// а готовые действия применяются в OnGameUpdate (главный поток).
/// Если LLM недоступна/вернула мусор, используется простой детерминированный разбор фраз.
/// </summary>
internal static class BotBridge
{
    private sealed record BotRequest(TSPlayer Speaker, string Text);
    private sealed record BotAction(TSPlayer Speaker, string Fn, string Arg, string Text, string Source);

    private static readonly string[] ValidFns = ["FOLLOW", "STOP", "JUMP", "SAY", "STATUS", "DIG", "NONE"];

    private static BlockingCollection<BotRequest>? _requests;
    private static readonly ConcurrentQueue<BotAction> Actions = new();
    private static readonly ConcurrentDictionary<string, long> LastAcceptedAt = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _cts;
    private static Task? _worker;
    private static HttpClient? _http;

    internal const string SystemPrompt = """
        Ты диспетчер действий игрового бота в Terraria. Преврати сообщение игрока в одно действие.
        Отвечай ТОЛЬКО JSON вида {"fn":"ID","arg":"..."}.
        Действия:
        FOLLOW — идти за игроком: «иди за мной», «следуй за мной», «подойди ко мне», «иди сюда». arg: имя игрока или пустая строка.
        STOP — остановиться: «стой», «стоп», «остановись», «хватит».
        JUMP — прыгнуть: «прыгни», «прыгай», «прыжок».
        STATUS — сообщить свои координаты и состояние: «где ты?», «статус», «что с тобой», «координаты». arg: пустая строка.
        DIG — копать/сломать один блок: «копай», «копай вниз», «копать», «dig». arg: "down" (вниз под собой), "front" (перед ботом) или "x,y" (координаты тайла).
        SAY — написать сообщение в чат: «скажи ...», «напиши ...», «ответь ...». arg: текст сообщения без слов «скажи/напиши».
        NONE — всё остальное: вопросы, болтовня, непонятные просьбы.
        Примеры:
        «иди за мной» -> {"fn":"FOLLOW","arg":""}
        «прыгни» -> {"fn":"JUMP","arg":""}
        «где ты?» -> {"fn":"STATUS","arg":""}
        «копай вниз» -> {"fn":"DIG","arg":"down"}
        «скажи привет» -> {"fn":"SAY","arg":"привет"}
        «как дела?» -> {"fn":"NONE","arg":""}
        """;

    #region Запуск и остановка

    internal static void Init()
    {
        Shutdown();
        PlayerHooks.PlayerChat += OnPlayerChat;
        _requests = new BlockingCollection<BotRequest>(16);
        _cts = new CancellationTokenSource();
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var token = _cts.Token;
        _worker = Task.Run(() => WorkerLoopAsync(token));
        Plugin.Log($"LLM bridge started (llm={Config.LlmEnabled}, url={Config.LlmUrl})");
    }

    internal static void Shutdown()
    {
        PlayerHooks.PlayerChat -= OnPlayerChat;
        try { _cts?.Cancel(); } catch { }
        try { _requests?.CompleteAdding(); } catch { }
        try { _worker?.Wait(1000); } catch { }
        _worker = null;
        _requests = null;
        _http?.Dispose();
        _http = null;
        _cts?.Dispose();
        _cts = null;
        while (Actions.TryDequeue(out _)) { }
    }

    #endregion

    #region Входящий чат

    private static void OnPlayerChat(PlayerChatEventArgs e)
    {
        try
        {
            if (!Config.LlmEnabled) return;
            var speaker = e.Player;
            if (speaker == null || !speaker.Active || speaker.TPlayer == null) return;
            if (IsFake(speaker)) return;

            var raw = e.RawText?.Trim() ?? "";
            if (raw.Length == 0) return;

            var request = ExtractRequest(raw);
            if (string.IsNullOrWhiteSpace(request)) return;

            var whitelist = Config.CommandWhitelist;
            if (whitelist != null && whitelist.Count > 0)
            {
                bool allowed = false;
                foreach (var name in whitelist)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (string.Equals(name.Trim(), speaker.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        allowed = true;
                        break;
                    }
                }
                if (!allowed)
                {
                    Plugin.Log($"chat rejected: not in whitelist ({speaker.Name})");
                    return;
                }
            }

            int cooldownMs = Math.Max(0, Config.CommandCooldownMs);
            if (cooldownMs > 0 && LastAcceptedAt.TryGetValue(speaker.Name, out long lastAt) &&
                Environment.TickCount64 - lastAt < cooldownMs)
            {
                Plugin.Log($"chat rejected: cooldown ({speaker.Name})");
                return;
            }

            var queue = _requests;
            if (queue == null) return;

            if (!queue.TryAdd(new BotRequest(speaker, request)))
                Plugin.Log($"bridge queue is full, dropping message from {speaker.Name}");
            else
            {
                LastAcceptedAt[speaker.Name] = Environment.TickCount64;
                Plugin.Log($"chat [{speaker.Name}] -> '{request}'");
            }
        }
        catch (Exception ex)
        {
            // Никогда не роняем обработку чата TShock.
            Plugin.LogError("OnPlayerChat failed", ex);
        }
    }

    /// <summary>Выделяет запрос к боту: «бот ...», «bot ...» или «!...».</summary>
    private static string? ExtractRequest(string raw)
    {
        foreach (var trig in Config.ChatTriggers ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(trig)) continue;
            if (!raw.StartsWith(trig, StringComparison.OrdinalIgnoreCase)) continue;
            if (raw.Length == trig.Length) return null;
            char next = raw[trig.Length];
            if (char.IsLetterOrDigit(next)) continue;
            var rest = raw[trig.Length..].TrimStart(' ', ',', ':', '!', '-', '—', '.');
            return string.IsNullOrWhiteSpace(rest) ? null : rest;
        }
        if (raw[0] == '!')
        {
            var rest = raw[1..].Trim();
            return rest.Length == 0 ? null : rest;
        }
        return null;
    }

    private static bool IsFake(TSPlayer p)
    {
        // Игнорируем только сам управляемый бот-объект, чтобы он не реагировал на собственные
        // сообщения в чате. Другие фейк-игроки могут выступать как обычные собеседники.
        var bot = FindBot();
        return bot != null && ReferenceEquals(bot.TSPlayer, p);
    }

    #endregion

    #region Фоновый воркер LLM

    private static async Task WorkerLoopAsync(CancellationToken token)
    {
        try
        {
            foreach (var req in _requests!.GetConsumingEnumerable(token))
            {
                BotAction act;
                try
                {
                    act = await AskLlmAsync(req, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Plugin.Log($"LLM unavailable ({ex.GetType().Name}: {Truncate(ex.Message, 160)}); using fallback");
                    act = Fallback(req);
                }
                Actions.Enqueue(act);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Plugin.LogError("LLM worker failed", ex);
        }
    }

    private static JObject BuildSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JObject
        {
            ["fn"] = new JObject
            {
                ["type"] = "string",
                ["enum"] = new JArray("FOLLOW", "STOP", "JUMP", "SAY", "STATUS", "DIG", "NONE"),
            },
            ["arg"] = new JObject { ["type"] = "string" },
        },
        ["required"] = new JArray("fn", "arg"),
        ["additionalProperties"] = false,
    };

    private static async Task<BotAction> AskLlmAsync(BotRequest req, CancellationToken token)
    {
        var http = _http ?? throw new InvalidOperationException("bridge is stopped");

        var body = new JObject
        {
            ["model"] = Config.LlmModel,
            ["temperature"] = Config.LlmTemperature,
            ["max_tokens"] = Math.Max(8, Config.LlmMaxTokens),
            ["messages"] = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = SystemPrompt },
                new JObject { ["role"] = "user", ["content"] = req.Text },
            },
            ["response_format"] = new JObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JObject
                {
                    ["name"] = "bot_action",
                    ["strict"] = true,
                    ["schema"] = BuildSchema(),
                },
            },
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Math.Max(1000, Config.LlmTimeoutMs));
        using var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(Config.LlmUrl, content, timeout.Token).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(json, 200)}");

        var answer = JObject.Parse(json)["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
        var fn = "NONE";
        var arg = "";
        int a = answer.IndexOf('{'), b = answer.LastIndexOf('}');
        if (a >= 0 && b > a)
        {
            var obj = JObject.Parse(answer[a..(b + 1)]);
            fn = (obj["fn"]?.ToString() ?? "NONE").Trim().ToUpperInvariant();
            arg = (obj["arg"]?.ToString() ?? "").Trim();
        }
        if (!ValidFns.Contains(fn)) fn = "NONE";
        if (fn == "NONE") arg = "";
        return new BotAction(req.Speaker, fn, arg, req.Text, "llm");
    }

    /// <summary>Детерминированный резерв, если LLM выключена или недоступна.</summary>
    private static BotAction Fallback(BotRequest req)
    {
        var text = req.Text.Trim();
        var low = text.ToLowerInvariant();
        string fn = "NONE", arg = "";

        if (ContainsAny(low, "где ты", "статус", "координаты", "что с тобой"))
            fn = "STATUS";
        else if (ContainsAny(low, "прыг", "прыж", "jump"))
            fn = "JUMP";
        else if (ContainsAny(low, "стой", "стоп", "останов", "хватит", "замри", "stop", "wait"))
            fn = "STOP";
        else if (ContainsAny(low, "иди за", "следуй", "за мной", "ко мне", "подойди", "иди сюда", "иди ко", "follow"))
            fn = "FOLLOW";
        else if (ContainsAny(low, "копай", "копать", "копни", "dig"))
        {
            fn = "DIG";
            var cm = Regex.Match(text, @"(-?\d+)\s*,\s*(-?\d+)");
            if (cm.Success)
                arg = $"{cm.Groups[1].Value},{cm.Groups[2].Value}";
            else if (ContainsAny(low, "вниз", "down", "в пол", "под себя"))
                arg = "down";
            else
                arg = "front";
        }
        else
        {
            foreach (var kw in new[] { "скажи", "напиши", "передай", "ответь", "say" })
            {
                int idx = low.IndexOf(kw, StringComparison.Ordinal);
                if (idx < 0) continue;
                var rest = text[(idx + kw.Length)..].Trim();
                int colon = rest.IndexOf(':');
                if (colon >= 0) rest = rest[(colon + 1)..].Trim();
                arg = rest.Trim(' ', '"', '«', '»', '\'');
                if (arg.Length > 0) fn = "SAY";
                break;
            }
        }

        return new BotAction(req.Speaker, fn, arg, req.Text, "fallback");
    }

    private static bool ContainsAny(string text, params string[] keys)
    {
        foreach (var k in keys)
            if (text.Contains(k, StringComparison.Ordinal))
                return true;
        return false;
    }

    #endregion

    #region Применение действий (главный поток)

    /// <summary>Вызывается из OnGameUpdate на каждом тике мира.</summary>
    internal static void Update()
    {
        while (Actions.TryDequeue(out var act))
        {
            try { Apply(act); }
            catch (Exception ex) { Plugin.LogError($"apply {act.Fn} failed", ex); }
        }
    }

    private static void Apply(BotAction act)
    {
        var dummy = FindBot();
        if (dummy == null)
        {
            Plugin.Log($"no active bot to apply {act.Fn} (from {act.Speaker?.Name ?? "?"})");
            return;
        }

        Plugin.Log($"action [{act.Source}] '{act.Text}' from {act.Speaker?.Name ?? "?"} -> {act.Fn} '{act.Arg}'");

        switch (act.Fn)
        {
            case "FOLLOW":
            {
                var target = ResolveFollowTarget(act);
                if (target == null)
                {
                    Reply(dummy, "Не вижу, за кем идти.");
                    break;
                }
                dummy.Follow = target;
                dummy.HoldPosition = false;
                dummy.JumpFrames = 0;
                Reply(dummy, $"Иду за {target.Name}");
                break;
            }
            case "STOP":
                dummy.Follow = null;
                dummy.HoldPosition = true;
                dummy.JumpFrames = 0;
                Reply(dummy, "Стою.");
                break;
            case "JUMP":
                dummy.JumpFrames = 12;
                Reply(dummy, "Прыгаю!");
                break;
            case "STATUS":
            {
                var pl = dummy.TSPlayer.TPlayer;
                Reply(dummy, $"Я на ({(int)(pl.position.X / 16f)}, {(int)(pl.position.Y / 16f)}), HP {pl.statLife}/{pl.statLifeMax}.");
                break;
            }
            case "SAY":
            {
                var text = SanitizeChat(act.Arg);
                if (text.Length > 0) dummy.ChatText(text);
                break;
            }
            case "DIG":
                Dig(dummy, act.Arg);
                break;
        }
    }

    private static long _lastDigTick = -10000;
    private const int DigCooldownTicks = 30; // ~0.5 s at 60 ticks/s

    /// <summary>DIG: удалить один тайл на сервере и разослать обновление клиентам.</summary>
    private static void Dig(DummyPlayer dummy, string arg)
    {
        var pl = dummy.TSPlayer?.TPlayer;
        if (pl == null) return;

        long now = Plugin.Tick;
        if (now - _lastDigTick < DigCooldownTicks)
        {
            Plugin.Log($"[dig] skip cooldown ({now - _lastDigTick} < {DigCooldownTicks} ticks)");
            Reply(dummy, "Кулдаун копания, подожди.");
            return;
        }

        string mode = (arg ?? "").Trim().ToLowerInvariant();
        int tx = 0, ty = 0;
        bool resolved = false;

        if (mode == "down")
        {
            int cx = (int)(pl.Center.X / 16f);
            int startY = (int)((pl.position.Y + pl.height) / 16f);
            for (int dy = 0; dy <= 3; dy++)
            {
                int y = startY + dy;
                if (!WorldGen.InWorld(cx, y, 1)) break;
                var t = Main.tile[cx, y];
                if (t != null && t.active()) { tx = cx; ty = y; resolved = true; break; }
            }
            if (!resolved) { tx = cx; ty = startY; }
            resolved = true;
        }
        else if (mode == "front" || mode.Length == 0)
        {
            int cx = (int)(pl.Center.X / 16f);
            int cy = (int)(pl.Center.Y / 16f);
            int dir = pl.direction >= 0 ? 1 : -1;
            resolved = true;
            tx = cx + dir; ty = cy;
            for (int dx = 1; dx <= 3; dx++)
            {
                int x = cx + dir * dx;
                if (!WorldGen.InWorld(x, cy, 1)) break;
                var t = Main.tile[x, cy];
                if (t != null && t.active()) { tx = x; ty = cy; break; }
            }
        }
        else
        {
            var m = Regex.Match(mode, @"^(-?\d+)\s*,\s*(-?\d+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, out tx) && int.TryParse(m.Groups[2].Value, out ty))
            {
                resolved = true;
            }
            else
            {
                Plugin.Log($"[dig] invalid arg '{arg}' (expected down|front|x,y)");
                Reply(dummy, "Формат: down, front или x,y.");
                return;
            }
        }

        if (!resolved)
        {
            Plugin.Log($"[dig] target not resolved for arg '{arg}'");
            return;
        }

        if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY || !WorldGen.InWorld(tx, ty, 1))
        {
            Plugin.Log($"[dig] out of bounds ({tx},{ty})");
            Reply(dummy, $"Вне границ мира: ({tx},{ty}).");
            return;
        }

        var tile = Main.tile[tx, ty];
        if (tile == null || !tile.active())
        {
            Plugin.Log($"[dig] {dummy.TSPlayer?.Name} arg='{arg}' tile=({tx},{ty}) already empty");
            Reply(dummy, $"Тут уже пусто: ({tx},{ty}).");
            return;
        }

        int oldType = tile.type;
        bool wasWall = tile.wall > 0;

        // Прямое удаление тайла на сервере: без дропа предметов и без клиентского лута.
        tile.active(false);
        tile.type = 0;
        tile.halfBrick(false);
        tile.slope(0);
        WorldGen.SquareTileFrame(tx, ty, true);
        bool stillActive = Main.tile[tx, ty] != null && Main.tile[tx, ty].active();
        TSPlayer.All.SendTileSquareCentered(tx, ty, 3);

        _lastDigTick = now;
        Plugin.Log($"[dig] {dummy.TSPlayer?.Name} arg='{arg}' removed tile=({tx},{ty}) oldType={oldType} oldWall={wasWall} stillActive={stillActive}");
    }

    private static DummyPlayer? FindBot()
    {
        var fakes = Plugin.Fakes;
        if (fakes == null) return null;
        for (int i = 0; i < fakes.Length; i++)
        {
            var f = fakes[i];
            if (f != null && f.Active && f.IsPlaying && f.TSPlayer != null && f.TSPlayer.Active)
                return f;
        }
        return null;
    }

    private static TSPlayer? ResolveFollowTarget(BotAction act)
    {
        var speaker = act.Speaker;
        var arg = (act.Arg ?? "").Trim();
        var pronoun = arg.Length == 0 || ContainsAny(arg.ToLowerInvariant(), "мной", "меня", "мне", "собой", "me", "я");
        if (pronoun && IsValidTarget(speaker)) return speaker;
        if (arg.Length == 0) return null;

        foreach (var p in TShock.Players)
            if (IsValidTarget(p) && string.Equals(p!.Name, arg, StringComparison.OrdinalIgnoreCase))
                return p;

        foreach (var p in TShock.Players)
            if (IsValidTarget(p) && p!.Name.Contains(arg, StringComparison.OrdinalIgnoreCase))
                return p;

        return IsValidTarget(speaker) ? speaker : null;
    }

    private static bool IsValidTarget(TSPlayer? p) =>
        p != null && p.Active && p.TPlayer != null && !IsFake(p);

    private static void Reply(DummyPlayer dummy, string text)
    {
        if (!Config.BridgeReplies) return;
        dummy.ChatText(text);
    }

    private static string SanitizeChat(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        t = t.TrimStart('/').Trim();
        if (t.Length > 180) t = t[..180];
        return t;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    #endregion
}
