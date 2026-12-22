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
/// Мост «чат → LLM (llama.cpp) → действие бота». v2: WorldSnapshot + MenuBuilder + BotMemory.
/// Игровой поток не блокируется: воркер собирает снапшот, зовёт LLM, парсит через MenuBuilder,
/// результат применяется в OnGameUpdate (главный поток).
/// 6 старых функций работают ровно как раньше (smoke-тесты не трогаются).
/// 7 новых: GATHER/FIGHT/EXPLORE/CRAFT (заглушки), CHECK/REST/REMEMBER (реальные handlers).
/// </summary>
internal static class BotBridge
{
    private sealed record BotRequest(TSPlayer Speaker, string Text);
    private sealed record BotAction(TSPlayer Speaker, string Fn, string Arg, string Text, string Source);

    private static BlockingCollection<BotRequest>? _requests;
    private static readonly ConcurrentQueue<BotAction> Actions = new();
    private static readonly ConcurrentDictionary<string, long> LastAcceptedAt = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _cts;
    private static Task? _worker;
    private static HttpClient? _http;

    // последние сообщения чата (до 50) для контекста в промпте
    private static readonly List<ChatMsg> ChatHistory = new();
    private const int MaxChatHistory = 50;
    private static readonly object ChatGate = new();

    // decision log
    private static readonly object LogGate = new();
    private static string? _decisionLogPath;

    #region Запуск / остановка

    internal static void Init()
    {
        Shutdown();
        BotMemory.Init();
        EnsureDecisionLogPath();

        PlayerHooks.PlayerChat += OnPlayerChat;
        _requests = new BlockingCollection<BotRequest>(32);
        _cts = new CancellationTokenSource();
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var token = _cts.Token;
        _worker = Task.Run(() => WorkerLoopAsync(token));
        Plugin.Log($"LLM bridge v2 started (llm={Config.LlmEnabled}, url={Config.LlmUrl})");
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
        BotMemory.SaveAll();
    }

    private static void EnsureDecisionLogPath()
    {
        try
        {
            var dir = Path.Combine(TShock.SavePath, PluginName, "logs");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            _decisionLogPath = Path.Combine(dir, "decisions.jsonl");
        }
        catch (Exception ex) { Plugin.LogError("EnsureDecisionLogPath", ex); }
    }

    #endregion

    #region Входящий чат

    private static void OnPlayerChat(PlayerChatEventArgs e)
    {
        try
        {
            var speaker = e.Player;
            if (speaker == null || !speaker.Active || speaker.TPlayer == null) return;

            var raw = e.RawText?.Trim() ?? "";
            if (raw.Length == 0) return;

            AppendHistory(speaker.Name, raw);

            if (!Config.LlmEnabled) return;
            if (IsFake(speaker)) return;

            var bot = FindBot();
            if (bot == null) return;
            var botName = bot.TSPlayer?.Name ?? "";
            var state = BotMemory.Get(botName);
            var nowTick = Plugin.Tick;

            var request = ExtractRequest(raw);
            bool isCommand = !string.IsNullOrWhiteSpace(request);

            // 1) если у бота висит вопрос — это может быть ответ (п.7 ТЗ: сброс кулдауна)
            if (state.PendingQuestion != null && !isCommand)
            {
                bool accepted = BotMemory.TryAcceptAnswer(botName, speaker.Name, raw, nowTick);
                if (accepted)
                {
                    var pq = state.PendingQuestion;  // уже null после TryAcceptAnswer, но вопрос нам нужен
                    // сохраняем как learned Q/A (weight=1, потом можно усиливать по "спасибо")
                    state.Learned.Add(new LearnedQa
                    {
                        Question = state.LastAnswerText ?? raw,
                        Answer = raw,
                        Weight = 1,
                        Source = $"player:{speaker.Name}",
                    });
                    if (state.Learned.Count > 200) state.Learned.RemoveRange(0, state.Learned.Count - 200);
                    BotMemory.AddDiary(botName, "answer", $"Ответ на вопрос: {raw}");
                    BotMemory.Save(botName);
                    Plugin.Log($"answer accepted [{speaker.Name}] -> '{raw}'");
                    return;   // не идём в LLM — мы только что получили ответ
                }
            }

            // 2) обычный путь через LLM
            if (!isCommand) return;
            if (!CheckWhitelist(speaker)) return;
            if (!CheckCooldown(speaker)) return;

            var queue = _requests;
            if (queue == null) return;

            if (!queue.TryAdd(new BotRequest(speaker, request!)))
                Plugin.Log($"bridge queue is full, dropping message from {speaker.Name}");
            else
            {
                LastAcceptedAt[speaker.Name] = Environment.TickCount64;
                Plugin.Log($"chat [{speaker.Name}] -> '{request}'");
            }
        }
        catch (Exception ex) { Plugin.LogError("OnPlayerChat failed", ex); }
    }

    private static bool CheckWhitelist(TSPlayer speaker)
    {
        var wl = Config.CommandWhitelist;
        if (wl == null || wl.Count == 0) return true;
        foreach (var n in wl)
        {
            if (string.IsNullOrWhiteSpace(n)) continue;
            if (string.Equals(n.Trim(), speaker.Name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        Plugin.Log($"chat rejected: not in whitelist ({speaker.Name})");
        return false;
    }

    private static bool CheckCooldown(TSPlayer speaker)
    {
        int ms = Math.Max(0, Config.CommandCooldownMs);
        if (ms > 0 && LastAcceptedAt.TryGetValue(speaker.Name, out var last) &&
            Environment.TickCount64 - last < ms)
        {
            Plugin.Log($"chat rejected: cooldown ({speaker.Name})");
            return false;
        }
        return true;
    }

    private static void AppendHistory(string from, string text)
    {
        lock (ChatGate)
        {
            ChatHistory.Add(new ChatMsg { From = from, Text = text, Tick = Plugin.Tick });
            if (ChatHistory.Count > MaxChatHistory)
                ChatHistory.RemoveRange(0, ChatHistory.Count - MaxChatHistory);
        }
    }

    private static List<ChatMsg> SnapshotHistory()
    {
        lock (ChatGate) return ChatHistory.TakeLast(6).ToList();
    }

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
        if (raw[0] == '!') { var rest = raw[1..].Trim(); return rest.Length == 0 ? null : rest; }
        return null;
    }

    private static bool IsFake(TSPlayer p)
    {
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
                try { act = await AskLlmAsync(req, token).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Plugin.Log($"LLM unavailable ({ex.GetType().Name}: {Truncate(ex.Message, 160)}); using fallback");
                    act = Fallback(req);
                }
                Actions.Enqueue(act);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Plugin.LogError("LLM worker failed", ex); }
    }

    private static async Task<BotAction> AskLlmAsync(BotRequest req, CancellationToken token)
    {
        var http = _http ?? throw new InvalidOperationException("bridge stopped");
        var bot = FindBot();
        if (bot == null)
        {
            Plugin.Log("AskLlmAsync: no active bot");
            return new BotAction(req.Speaker, "NONE", "", req.Text, "llm-bad");
        }
        var botName = bot.TSPlayer?.Name ?? "";
        var state = BotMemory.Get(botName);
        var hist = SnapshotHistory();
        var snapshot = WorldSnapshot.Collect(bot, state, hist);

        var userMsg = PromptTemplate.BuildUserMessage(snapshot, req.Speaker?.Name ?? "?", req.Text, hist);

        var body = new JObject
        {
            ["model"] = Config.LlmModel,
            ["temperature"] = Config.LlmTemperature,
            ["max_tokens"] = Math.Max(16, Config.LlmMaxTokens),
            ["messages"] = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = PromptTemplate.SystemPrompt },
                new JObject { ["role"] = "user", ["content"] = userMsg },
            },
            ["response_format"] = new JObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JObject
                {
                    ["name"] = "bot_action",
                    ["strict"] = true,
                    ["schema"] = MenuBuilder.BuildSchema(),
                },
            },
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Math.Max(2000, Config.LlmTimeoutMs));
        using var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(Config.LlmUrl, content, timeout.Token).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(json, 200)}");

        var answer = JObject.Parse(json)["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
        Plugin.Log($"LLM raw: '{Truncate(answer, 200)}'");
        var parsed = MenuBuilder.Parse(answer);

        if (!string.IsNullOrEmpty(parsed.Error))
        {
            Plugin.Log($"LLM parse error: {parsed.Error}; answer='{Truncate(answer, 200)}'");
            return new BotAction(req.Speaker, "NONE", "", req.Text, "llm-bad");
        }

        if (!MenuBuilder.Validate(parsed, snapshot, out var err))
        {
            // lenient: для простых функций обнуляем arg (LLM часто лепит лишний)
            if (parsed.Fn is "STOP" or "JUMP" or "STATUS" or "NONE")
            {
                parsed.Arg = "";
                Plugin.Log($"LLM validate lenient: {err}; fn={parsed.Fn} arg=''");
            }
            else
            {
                Plugin.Log($"LLM validate failed: {err}; fn={parsed.Fn} arg='{parsed.Arg}'");

                // Восстановление: если LLM выдала невалидный SAY (например, phrase:chat:0),
                // пробуем вытащить текст из исходного сообщения через Fallback.
                var fb = Fallback(req);
                if (fb.Fn != "NONE")
                {
                    Plugin.Log($"validate failed -> fallback {fb.Fn} '{fb.Arg}'");
                    return fb;
                }
                return new BotAction(req.Speaker, "NONE", "", req.Text, "llm-invalid");
            }
        }

        // Mini-fallback: LLM вернула NONE на явную команду (страховка от 3B).
        if (parsed.Fn == "NONE")
        {
            var fb = Fallback(req);
            if (fb.Fn != "NONE")
            {
                Plugin.Log($"LLM NONE -> fallback {fb.Fn} '{fb.Arg}'");
                return fb;
            }
        }

        return new BotAction(req.Speaker, parsed.Fn, parsed.Arg, req.Text, "llm");
    }

    #endregion

    #region Fallback

    private static BotAction Fallback(BotRequest req)
    {
        var text = req.Text.Trim();
        var low = text.ToLowerInvariant();
        string fn = "NONE", arg = "";

        if (ContainsAny(low, "где ты", "статус", "координаты", "что с тобой")) fn = "STATUS";
        else if (ContainsAny(low, "прыг", "прыж", "jump")) fn = "JUMP";
        else if (ContainsAny(low, "стой", "стоп", "останов", "хватит", "замри", "stop", "wait")) fn = "STOP";
        else if (ContainsAny(low, "иди за", "следуй", "за мной", "ко мне", "подойди", "иди сюда", "иди ко", "follow")) fn = "FOLLOW";
        else if (ContainsAny(low, "копай", "копать", "копни", "dig"))
        {
            fn = "DIG";
            var cm = Regex.Match(text, @"(-?\d+)\s*,\s*(-?\d+)");
            if (cm.Success) arg = $"{cm.Groups[1].Value},{cm.Groups[2].Value}";
            else if (ContainsAny(low, "вниз", "down", "в пол", "под себя")) arg = "down";
            else arg = "front";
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
        foreach (var k in keys) if (text.Contains(k, StringComparison.Ordinal)) return true;
        return false;
    }

    #endregion

    #region Применение действий (главный поток)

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
        if (dummy == null) { Plugin.Log($"no active bot to apply {act.Fn}"); return; }

        var botName = dummy.TSPlayer?.Name ?? "";
        var state = BotMemory.Get(botName);

        Plugin.Log($"action [{act.Source}] '{act.Text}' from {act.Speaker?.Name ?? "?"} -> {act.Fn} '{act.Arg}'");

        string result = "ok";
        switch (act.Fn)
        {
            // ---- legacy 6: не менять поведение ----
            case "FOLLOW":
            {
                var target = ResolveFollowTarget(act);
                if (target == null) { Reply(dummy, "Не вижу, за кем идти."); result = "no-target"; break; }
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
                result = HandleSay(dummy, state, act.Arg);
                break;
            case "DIG":
                Dig(dummy, act.Arg);
                break;

            // ---- новые: настоящие handlers ----
            case "ITEM":
                result = ItemHandler.Run(dummy, act.Speaker, act.Arg);
                break;
            case "CHECK":
                result = HandleCheck(dummy, state, act.Arg);
                break;
            case "REST":
                result = HandleRest(dummy, state, act.Arg);
                break;
            case "REMEMBER":
                result = HandleRemember(dummy, state, act.Arg);
                break;

            // ---- новые: заглушки (шаг 4) ----
            case "GATHER":
                result = HandleGather(dummy, state, act.Arg);
                break;
            case "FIGHT":
                result = HandleFight(dummy, state, act.Arg);
                break;
            case "EXPLORE":
                result = HandleExplore(dummy, state, act.Arg);
                break;
            case "CRAFT":
                result = HandleCraft(dummy, state, act.Arg);
                break;

            case "NONE":
                break;

            default:
                Plugin.Log($"unknown fn: {act.Fn}");
                result = "unknown";
                break;
        }

        // decision log (только для llm/fallback путей)
        var snap = WorldSnapshot.Collect(dummy, state, null);
        WriteDecision(act, state, snap, result);
    }

    private static void WriteDecision(BotAction act, BotState state, WorldSnapshot snap, string result)
    {
        if (_decisionLogPath == null) return;
        try
        {
            var line = JsonConvert.SerializeObject(new
            {
                ts = DateTime.UtcNow.ToString("o"),
                speaker = act.Speaker?.Name ?? "",
                text = act.Text,
                fn = act.Fn,
                arg = act.Arg,
                source = act.Source,
                result,
                hp = $"{snap.Hp}/{snap.MaxHp}",
                pos = $"{snap.PosTileX},{snap.PosTileY}",
                stage = state.CurrentStage,
                goal = state.CurrentGoal,
            });
            lock (LogGate) File.AppendAllText(_decisionLogPath, line + "\n");
        }
        catch { }
    }

    private static string GetBotName(DummyPlayer d) => d.TSPlayer?.Name ?? "bot";

    #endregion

    #region Handlers: SAY, CHECK, REST, REMEMBER

    private static string HandleSay(DummyPlayer dummy, BotState state, string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return "empty";

        string text;
        if (arg.StartsWith("phrase:", StringComparison.OrdinalIgnoreCase))
        {
            var key = arg["phrase:".Length..].Trim();
            var (cat, _, lines) = Phrases.Lookup(key);
            if (lines.Length == 0) { Plugin.Log($"unknown phrase: {key}"); return $"unknown-phrase:{cat}"; }
            text = Phrases.Fill(lines[0], WorldSnapshot.Collect(dummy, state, null));
        }
        else if (arg.StartsWith("free:", StringComparison.OrdinalIgnoreCase))
        {
            text = arg["free:".Length..].Trim();
        }
        else
        {
            text = arg.Trim();
        }

        text = SanitizeChat(text);
        if (text.Length == 0) return "empty-after-sanitize";

        bool isQuestion = text.EndsWith("?") || text.EndsWith("？");
        dummy.ChatText(text);

        var name = GetBotName(dummy);
        if (isQuestion) BotMemory.MarkAsked(name, text, Plugin.Tick, state.CurrentGoal);
        BotMemory.AddDiary(name, isQuestion ? "asked" : "said", text);
        BotMemory.Save(name);
        return isQuestion ? "ok-question" : "ok";
    }

    private static string HandleCheck(DummyPlayer dummy, BotState state, string arg)
    {
        var snap = WorldSnapshot.Collect(dummy, state, null);
        switch (arg.ToLowerInvariant())
        {
            case "inventory":
                Reply(dummy, snap.Inventory.Count == 0
                    ? "Пусто."
                    : "В сумке: " + string.Join(", ", snap.Inventory.Take(10).Select(i => $"{i.Name} x{i.Stack}")) + ".");
                return "check-inv";
            case "chests":
                Reply(dummy, snap.NearbyChests.Count == 0
                    ? "Сундуков рядом не вижу."
                    : "Вижу сундуки: " + string.Join("; ", snap.NearbyChests.Take(3).Select(c => $"#{c.Index}@{c.TileX},{c.TileY}")) + ".");
                return "check-chests";
            case "ground":
                Reply(dummy, snap.NearbyItems.Count == 0
                    ? "На земле пусто."
                    : "На земле: " + string.Join(", ", snap.NearbyItems.Take(8).Select(i => $"{i.Name} x{i.Stack}")) + ".");
                return "check-ground";
            case "nearby":
                Reply(dummy, snap.NearbyEnemies.Count == 0
                    ? "Никого рядом."
                    : "Враги: " + string.Join(", ", snap.NearbyEnemies.Take(5).Select(e => $"{e.Name} ({e.Hp}/{e.MaxHp})")) + ".");
                return "check-nearby";
            default:
                return "check-unknown";
        }
    }

    private static string HandleRest(DummyPlayer dummy, BotState state, string arg)
    {
        switch (arg.ToLowerInvariant())
        {
            case "retreat":
            case "afk":
                dummy.Follow = null;
                dummy.HoldPosition = true;
                dummy.JumpFrames = 0;
                Reply(dummy, arg == "retreat" ? "Отступаю." : "Жду.");
                return $"rest-{arg}";
            case "heal":
                Reply(dummy, "Лечусь.");
                Plugin.Log("[todo] REST heal — potion use in step 4");
                return "todo-heal";
            default:
                return "rest-unknown";
        }
    }

    private static string HandleRemember(DummyPlayer dummy, BotState state, string arg)
    {
        var pl = dummy.TSPlayer?.TPlayer;
        if (pl == null) return "no-player";
        var name = GetBotName(dummy);
        int tx = (int)(pl.Center.X / 16f);
        int ty = (int)(pl.Center.Y / 16f);
        BotMemory.SetPlace(name, arg, tx, ty, $"bot:{name}");
        BotMemory.AddDiary(name, "remember", $"{arg} at ({tx},{ty})");
        BotMemory.Save(name);
        Reply(dummy, $"Запомнил: {arg} ({tx}, {ty}).");
        return "remember-ok";
    }

    #endregion

    #region Handlers: заглушки для шага 4

    private static string HandleGather(DummyPlayer dummy, BotState state, string arg)
    {
        var name = GetBotName(dummy);
        state.CurrentGoal = $"gather:{arg}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"gather:{arg}");
        BotMemory.Save(name);
        Plugin.Log($"[todo] GATHER '{arg}' — goal set, real handler in step 4");
        Reply(dummy, $"Добываю {arg}.");
        return "todo-gather";
    }

    private static string HandleFight(DummyPlayer dummy, BotState state, string arg)
    {
        var name = GetBotName(dummy);
        state.CurrentGoal = $"fight:{arg}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"fight:{arg}");
        BotMemory.Save(name);
        Plugin.Log($"[todo] FIGHT '{arg}' — goal set, real handler in step 4");
        Reply(dummy, arg == "boss" ? "Иду на босса." : "Атакую.");
        return "todo-fight";
    }

    private static string HandleExplore(DummyPlayer dummy, BotState state, string arg)
    {
        var name = GetBotName(dummy);
        state.CurrentGoal = $"explore:{arg}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"explore:{arg}");
        BotMemory.Save(name);
        Plugin.Log($"[todo] EXPLORE '{arg}' — goal set, real handler in step 4");
        Reply(dummy, $"Иду исследовать: {arg}.");
        return "todo-explore";
    }

    private static string HandleCraft(DummyPlayer dummy, BotState state, string arg)
    {
        var itemName = arg.Trim();
        bool anyRecipe = false;
        try
        {
            foreach (var r in Main.recipe)
            {
                if (r == null) continue;
                var n = Lang.GetItemNameValue(r.createItem.type);
                if (!string.IsNullOrEmpty(n) && n.Equals(itemName, StringComparison.OrdinalIgnoreCase))
                { anyRecipe = true; break; }
            }
        }
        catch { }

        if (!anyRecipe)
        {
            Reply(dummy, $"Не знаю рецепта «{itemName}».");
            Plugin.Log($"[todo] CRAFT '{arg}' — no recipe found");
            return "no-recipe";
        }

        var name = GetBotName(dummy);
        state.CurrentGoal = $"craft:{itemName}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"craft:{itemName}");
        BotMemory.Save(name);
        Plugin.Log($"[todo] CRAFT '{arg}' — recipe found, real handler in step 4");
        Reply(dummy, $"Крафчу {itemName}.");
        return "todo-craft";
    }

    #endregion

    #region DIG + helpers

    private static long _lastDigTick = -10000;
    private const int DigCooldownTicks = 30;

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

        if (!resolved) { Plugin.Log($"[dig] target not resolved for arg '{arg}'"); return; }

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