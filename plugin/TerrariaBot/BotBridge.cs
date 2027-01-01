extern alias TrAlias;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Terraria;
using TShockAPI;
using TShockAPI.Hooks;
using PlayerHealth = TrAlias.TrProtocol.NetPackets.PlayerHealth;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Мост «чат → LLM (llama.cpp) → действие бота». v2: WorldSnapshot + MenuBuilder + BotMemory.
/// Игровой поток не блокируется: воркер собирает снапшот, зовёт LLM, парсит через MenuBuilder,
/// результат применяется в OnGameUpdate (главный поток).
/// 6 старых функций работают ровно как раньше (smoke-тесты не трогаются).
/// 7 новых: GATHER/FIGHT/EXPLORE/CRAFT (заглушки), CHECK/REST/REMEMBER (реальные handlers).
/// Примечание.
internal static class BotBridge
{
    private sealed record BotRequest(TSPlayer? Speaker, string Text, bool Proactive = false);
    internal sealed record BotAction(TSPlayer? Speaker, string Fn, string Arg, string Text, string Source, BotPlan? Plan = null);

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

    // Примечание.
    private static readonly object LogGate = new();
    private static string? _decisionLogPath;

    // Задача 5: проактивные цели (LLM сама выбирает следующую цель после завершения/простоя).
    private static readonly ConcurrentQueue<(string Kind, string Arg, string Result)> GoalEvents = new();
    private const int ProactiveCooldownTicks = 45 * 60;   // 45 с между проактивными вызовами
    private const int IdleTriggerTicks = 90 * 60;         // простой 90 с — триггер idle
    private const int StartupGraceTicks = 30 * 60;        // не спамим сразу после старта
    private static long _proactiveInitTick;
    private static long _nextProactiveTick;
    private static long _lastGoalEventTick;
    private static long _proactiveSentTick;
    private static int _proactiveInFlight;
    private static volatile string? _stageEvent;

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
        PlanExecutor.Reset();
        while (GoalEvents.TryDequeue(out _)) { }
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

            // Реплики ботов (в т.ч. SAY) не должны запускать LLM-цикл.
            if (IsFake(speaker)) return;

            var raw = e.RawText?.Trim() ?? "";
            if (raw.Length == 0) return;
            ProcessChatMessage(speaker, raw);
        }
        catch (Exception ex) { Plugin.LogError("OnPlayerChat failed", ex); }
    }

    /// <summary>Синтетическое сообщение от имени (фейк-)игрока: только для /f chat (smoke/отладка).</summary>
    internal static void SubmitSyntheticChat(TSPlayer? speaker, string raw)
    {
        if (speaker == null || speaker.TPlayer == null) return;
        raw = (raw ?? "").Trim();
        if (raw.Length == 0) return;
        try { ProcessChatMessage(speaker, raw); }
        catch (Exception ex) { Plugin.LogError("SubmitSyntheticChat failed", ex); }
    }

    private static void ProcessChatMessage(TSPlayer speaker, string raw)
    {
        try
        {
            AppendHistory(speaker.Name, raw);

            if (!Config.LlmEnabled) return;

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
                string questionText = state.PendingQuestion.Text;   // ДО TryAcceptAnswer
                bool accepted = BotMemory.TryAcceptAnswer(botName, speaker.Name, raw, nowTick);
                if (accepted)
                {
                    state.Learned.Add(new LearnedQa
                    {
                        Question = questionText,   // было: state.LastAnswerText ?? raw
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
        catch (Exception ex) { Plugin.LogError("ProcessChatMessage failed", ex); }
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

    internal static bool IsFake(TSPlayer p)
    {
        if (p == null) return false;
        var fakes = Plugin.Fakes;
        if (fakes == null) return false;
        for (int i = 0; i < fakes.Length; i++)
        {
            var f = fakes[i];
            if (f != null && ReferenceEquals(f.TSPlayer, p)) return true;
        }
        return false;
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
                    Plugin.Log($"LLM unavailable ({ex.GetType().Name}: {Truncate(ex.Message, 160)}); using {(req.Proactive ? "NONE (proactive)" : "fallback")}");
                    if (req.Proactive)
                    {
                        act = new BotAction(req.Speaker, "NONE", "", req.Text, "llm-bad");
                    }
                    else
                    {
                        act = Fallback(req);
                        if (act.Fn == "NONE")
                        {
                            string low = req.Text.ToLowerInvariant();
                            string phrase = req.Text.Contains('?') || req.Text.Contains('？') ||
                                ContainsAny(low, "что", "кто", "где", "как", "когда", "почему", "зачем")
                                ? "phrase:dont_know"
                                : "phrase:ok";
                            Plugin.Log("[llm] fallback phrase");
                            act = new BotAction(req.Speaker, "SAY", phrase, req.Text, "fallback phrase");
                        }
                    }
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

        string userMsg;
        if (req.Proactive)
        {
            userMsg = PromptTemplate.BuildProactiveMessage(snapshot, req.Text);
        }
        else
        {
            // 6d: RAG-контекст только для вопросов/длинных фраз (команды не засоряем).
            string rag = "";
            try
            {
                var qt = req.Text.Trim();
                if (qt.Length >= 12 || qt.EndsWith("?"))
                    rag = WikiRag.Search(qt, 5);
            }
            catch (Exception ex) { Plugin.LogError("[wiki] search failed", ex); }
            userMsg = PromptTemplate.BuildUserMessage(snapshot, req.Speaker?.Name ?? "?", req.Text, hist, rag.Length > 0 ? rag : null);
        }

        string systemMsg = PromptTemplate.SystemPrompt;
        // debug: длина промпта в символах перед отправкой в LLM
        Plugin.Log($"[llm] prompt chars={systemMsg.Length + userMsg.Length} (system={systemMsg.Length}, user={userMsg.Length})");
        var body = new JObject
        {
            ["model"] = Config.LlmModel,
            ["temperature"] = Config.LlmTemperature,
            ["max_tokens"] = Math.Max(16, Config.LlmMaxTokens),
            ["messages"] = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = systemMsg },
                new JObject { ["role"] = "user", ["content"] = userMsg },
            },
            ["response_format"] = new JObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JObject
                {
                    ["name"] = "bot_plan",
                    ["strict"] = true,
                    ["schema"] = MenuBuilder.BuildPlanSchema(),
                },
            },
        };

        // 6a: один retry при таймауте/HTTP-ошибке (пауза 2 с).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string answer = "";
        string? lastErr = null;
        int promptTok = 0, completionTok = 0;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(Math.Max(2000, Config.LlmTimeoutMs));
                using var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync(Config.LlmUrl, content, timeout.Token).ConfigureAwait(false);
                var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(json, 200)}");
                var jo = JObject.Parse(json);
                answer = jo["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
                var usage = jo["usage"];
                if (usage != null)
                {
                    int.TryParse(usage["prompt_tokens"]?.ToString() ?? "0", out promptTok);
                    int.TryParse(usage["completion_tokens"]?.ToString() ?? "0", out completionTok);
                }
                lastErr = null;
                break;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && attempt == 0)
            {
                lastErr = $"{ex.GetType().Name}: {Truncate(ex.Message, 120)}";
                Plugin.Log($"LLM attempt 1 failed ({lastErr}); retry in 2s");
                try { await Task.Delay(2000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
            }
        }
        sw.Stop();
        if (lastErr != null)
        {
            LogLlmMetric(sw.ElapsedMilliseconds, "error", answer, promptTok, completionTok, lastErr);
            throw new InvalidOperationException(lastErr);
        }

        Plugin.Log($"LLM raw: '{Truncate(answer, 200)}'");
        BotAction act;
        string credit = "llm";

        if (PlanExecutor.LooksLikePlan(answer))
        {
            var plan = PlanExecutor.Parse(answer, out string perr);
            if (plan != null)
            {
                plan.Speaker = req.Speaker;
                plan.Text = req.Text;
                plan.Source = "llm";
                act = new BotAction(req.Speaker, "PLAN", "", req.Text, "llm", plan);
                credit = "plan";
            }
            else
            {
                Plugin.Log($"[plan] invalid: {perr}; answer='{Truncate(answer, 200)}'");
                credit = "invalid";
                act = req.Proactive ? new BotAction(req.Speaker, "NONE", "", req.Text, "llm-invalid") : ResolveInvalid(req);
            }
        }
        else
        {
            act = ParseLegacy(req, answer, snapshot, ref credit);
        }

        LogLlmMetric(sw.ElapsedMilliseconds, credit, answer, promptTok, completionTok, null);
        return act;
    }

    private static string? _llmLogPath;

    private static void LogLlmMetric(long latencyMs, string source, string answer, int promptTok, int completionTok, string? error)
    {
        try
        {
            if (_llmLogPath == null)
            {
                var dir = Path.Combine(TShock.SavePath, PluginName, "logs");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                _llmLogPath = Path.Combine(dir, "llm.jsonl");
            }
            var line = JsonConvert.SerializeObject(new
            {
                ts = DateTime.UtcNow.ToString("o"),
                latency_ms = latencyMs,
                prompt_tokens = promptTok,
                completion_tokens = completionTok,
                source,
                error = error ?? "",
                answer = Truncate(answer, 300),
            });
            lock (LogGate) File.AppendAllText(_llmLogPath, line + "\n");
        }
        catch { }
    }

    /// <summary>Невалидный план: пробуем детерминированный Fallback; иначе NONE (source=llm-invalid).</summary>
    private static BotAction ResolveInvalid(BotRequest req)
    {
        var fb = Fallback(req);
        if (fb.Fn != "NONE")
        {
            Plugin.Log($"invalid plan -> fallback {fb.Fn} '{fb.Arg}'");
            return fb;
        }
        return new BotAction(req.Speaker, "NONE", "", req.Text, "llm-invalid");
    }

    /// <summary>Старый формат {"fn","arg"} — поддержка совместимости.</summary>
    private static BotAction ParseLegacy(BotRequest req, string answer, WorldSnapshot snapshot, ref string credit)
    {
        var parsed = MenuBuilder.Parse(answer);
        credit = "llm";

        if (!string.IsNullOrEmpty(parsed.Error))
        {
            Plugin.Log($"LLM parse error: {parsed.Error}; answer='{Truncate(answer, 200)}'");
            credit = "bad";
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
                credit = "invalid";
                return ResolveInvalid(req);
            }
        }

        // Mini-fallback: LLM вернула NONE на явную команду (страховка от 3B).
        if (parsed.Fn == "NONE")
        {
            var fb = Fallback(req);
            if (fb.Fn != "NONE")
            {
                Plugin.Log($"LLM NONE -> fallback {fb.Fn} '{fb.Arg}'");
                credit = "fallback";
                return fb;
            }
        }

        // Hard override: 3B путает "ты где" и не понимает отрицание.
        // FOLLOW удалён (задача 1): «не иди за мной»/«не следуй» — это NONE, а не STOP.
        var lowText = req.Text.ToLowerInvariant();
        if (HasNegation(lowText) && ContainsAny(lowText, "иди за", "следуй", "за мной", "ко мне", "подойди", "иди сюда", "иди ко", "follow"))
        {
            if (parsed.Fn != "NONE")
                Plugin.Log($"negation override -> NONE (was {parsed.Fn})");
            credit = "fallback";
            return new BotAction(req.Speaker, "NONE", "", req.Text, "fallback");
        }
        if (ContainsAny(lowText, "где ты", "ты где", "где находишься"))
        {
            if (parsed.Fn != "STATUS")
                Plugin.Log($"status override -> STATUS (was {parsed.Fn})");
            credit = "fallback";
            return new BotAction(req.Speaker, "STATUS", "", req.Text, "fallback");
        }

        return new BotAction(req.Speaker, parsed.Fn, parsed.Arg, req.Text, "llm");
    }

    #endregion

    #region Примечание

    private static BotAction Fallback(BotRequest req)
    {
        var text = req.Text.Trim();
        var low = text.ToLowerInvariant();
        string fn = "NONE", arg = "";

        if (ContainsAny(low, "где ты", "ты где", "статус", "координаты", "что с тобой", "где находишься"))
            fn = "STATUS";
        else if (ContainsAny(low, "прыг", "прыж", "jump"))
            fn = "JUMP";
        else if (ContainsAny(low, "стой", "стоп", "останов", "хватит", "замри", "stop", "wait"))
            fn = "STOP";
        else if (HasNegation(low) && ContainsAny(low, "иди за", "следуй", "за мной", "ко мне", "подойди", "иди сюда", "иди ко", "follow"))
            fn = "NONE"; // FOLLOW удалён: отказ "не иди за мной" — это NONE (задача 1)
        else if (ContainsAny(low, "иди за", "следуй", "за мной", "ко мне", "подойди", "иди сюда", "иди ко", "follow"))
            fn = "NONE"; // FOLLOW удалён (задача 1): просьбы "иди за мной" не выполняются
        else if (ContainsAny(low, "копай", "копать", "копни", "dig"))
        {
            fn = "DIG";
            var cm = Regex.Match(text, @"(-?\d+)\s*,\s*(-?\d+)");
            if (cm.Success) arg = $"{cm.Groups[1].Value},{cm.Groups[2].Value}";
            else if (ContainsAny(low, "вниз", "down", "в пол", "под себя")) arg = "down";
            else arg = "front";
        }
        else if (ContainsAny(low, "добудь", "добывай", "накопай", "собери", "майни", "gather"))
        {
            fn = "GATHER";
            if (ContainsAny(low, "дерев", "wood")) arg = "wood";
            else if (ContainsAny(low, "камен", "stone")) arg = "stone";
            else if (ContainsAny(low, "мед", "copper")) arg = "copper";
            else if (ContainsAny(low, "желез", "iron")) arg = "iron";
            else if (ContainsAny(low, "серебр", "silver")) arg = "silver";
            else if (ContainsAny(low, "золот", "gold")) arg = "gold";
            else arg = "wood";
        }
        else if (ContainsAny(low, "исследуй", "разведай", "explore"))
        {
            fn = "EXPLORE";
            if (ContainsAny(low, "пещер", "cave")) arg = "cave";
            else if (ContainsAny(low, "восток", "east")) arg = "east";
            else if (ContainsAny(low, "запад", "west")) arg = "west";
            else if (ContainsAny(low, "север", "north")) arg = "north";
            else if (ContainsAny(low, "юг", "south")) arg = "south";
            else if (ContainsAny(low, "джунгл", "jungle")) arg = "jungle";
            else if (ContainsAny(low, "пустын", "desert")) arg = "desert";
            else if (ContainsAny(low, "снег", "snow")) arg = "snow";
            else if (ContainsAny(low, "океан", "ocean")) arg = "ocean";
            else if (ContainsAny(low, "подземел", "данж", "dungeon")) arg = "dungeon";
            else if (ContainsAny(low, "порч", "corruption")) arg = "corruption";
            else if (ContainsAny(low, "багр", "crimson")) arg = "crimson";
            else if (ContainsAny(low, "ад", "underworld")) arg = "underworld";
            else if (ContainsAny(low, "неб", "sky")) arg = "sky";
            else arg = "cave";
        }
        else if (ContainsAny(low, "построй", "построить", "строй", "мост", "стену", "стена", "факел", "заберись", "выберись", "вылез", "build"))
        {
            fn = "BUILD";
            if (ContainsAny(low, "мост", "bridge")) arg = "bridge";
            else if (ContainsAny(low, "стен", "wall", "загород")) arg = "wall";
            else if (ContainsAny(low, "факел", "torch", "свет")) arg = "torch";
            else if (ContainsAny(low, "забер", "выбер", "вылез", "pillar", "столб", "наверх")) arg = "pillar";
            else arg = "pillar";
        }
        else if (ContainsAny(low, "иди к", "иди на", "иди в точку", "goto", "go to"))
        {
            var cm = Regex.Match(text, @"(-?\d+)\s*[,; ]\s*(-?\d+)");
            if (cm.Success) { fn = "GOTO"; arg = $"{cm.Groups[1].Value},{cm.Groups[2].Value}"; }
        }
        else if (ContainsAny(low, "атакуй", "убей", "напади", "fight", "босс"))
        {
            fn = "FIGHT";
            arg = ContainsAny(low, "босс", "boss") ? "boss" : "nearest";
        }
        else if (ContainsAny(low, "лечись", "полечись", "выпей", "heal"))
        {
            fn = "REST"; arg = "heal";
        }
        else if (ContainsAny(low, "отступ", "retreat"))
        {
            fn = "REST"; arg = "retreat";
        }
        else if (ContainsAny(low, "запомни", "remember"))
        {
            arg = ExtractAfterAny(text, low, "запомни", "remember").Trim(' ', '"', '«', '»', '\'', '.');
            if (arg.Length > 0) fn = "REMEMBER";
        }
        else if (ContainsAny(low, "инвентар", "в сумке", "что у тебя есть"))
        {
            fn = "CHECK"; arg = "inventory";
        }
        else if (ContainsAny(low, "что на земле", "на земле", "ground"))
        {
            fn = "CHECK"; arg = "ground";
        }
        else if (ContainsAny(low, "кто рядом", "враги рядом", "nearby"))
        {
            fn = "CHECK"; arg = "nearby";
        }
        else if (ContainsAny(low, "сундук", "chest"))
        {
            fn = "CHEST";
            arg = ContainsAny(low, "поиск", "найди", "search") ? "search"
                : ContainsAny(low, "возьми", "забери", "take") ? "take"
                : ContainsAny(low, "положи", "store") ? "store" : "list";
        }
        else if (ContainsAny(low, "подбери", "подними", "pickup"))
        {
            fn = "ITEM";
            var what = ExtractAfterAny(text, low, "подбери", "подними", "pickup").Trim(' ', '"', '.');
            arg = "pickup " + (what.Length > 0 ? what : "all");
        }
        else if (ContainsAny(low, "скрафт", "смастер", "craft"))
        {
            var what = ExtractAfterAny(text, low, "скрафти", "скрафт", "смастер", "craft").Trim(' ', '"', '.');
            if (what.Length > 0) { fn = "CRAFT"; arg = what; }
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

    private static bool HasNegation(string text)
    {
        foreach (var w in text.Split(new[] { ' ', ',', '.', '!', '?', ':', ';', '-', '—' }, StringSplitOptions.RemoveEmptyEntries))
            if (w == "не" || w == "нет" || w == "no" || w == "not")
                return true;
        return false;
    }

    private static string ExtractAfterAny(string text, string low, params string[] keys)
    {
        int best = -1, len = 0;
        foreach (var k in keys)
        {
            int idx = low.IndexOf(k, StringComparison.Ordinal);
            if (idx >= 0 && (best < 0 || idx < best)) { best = idx; len = k.Length; }
        }
        if (best < 0) return "";
        return text[(best + len)..].Trim();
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
        ProactiveTick();
        PlanExecutor.Tick();
        while (Actions.TryDequeue(out var act))
        {
            try
            {
                if (act.Plan != null)
                {
                    if (act.Source == "llm" || act.Source == "llm-proactive")
                        Interlocked.Exchange(ref _proactiveInFlight, 0);
                    Plugin.Log($"[plan] queued source={act.Source} blocks={act.Plan.Blocks.Count} goal={act.Plan.GoalFn} '{act.Plan.GoalArg}'");
                    PlanExecutor.Enqueue(act.Plan);
                    continue;
                }
                if (act.Source == "llm" || act.Source == "llm-bad" || act.Source == "llm-invalid" || act.Source == "fallback" || act.Source == "llm-proactive")
                    Interlocked.Exchange(ref _proactiveInFlight, 0);
                Apply(act);
            }
            catch (Exception ex) { Plugin.LogError($"apply {act.Fn} failed", ex); }
        }
    }

    // ===== Задача 5: проактивные цели =====

    /// <summary>Вызывается, когда менеджер настоящего клиента сообщает о завершении/провале приказа.</summary>
    internal static void OnGoalFinished(string kind, string arg, string result)
    {
        _lastGoalEventTick = Plugin.Tick;
        if (!Config.LlmEnabled) return;
        GoalEvents.Enqueue((kind ?? "", arg ?? "", result ?? ""));
    }

    /// <summary>Детерминированный слой уже выбрал следующую цель — LLM-событие не требуется.</summary>
    internal static void OnDeterministicGoalStarted()
    {
        _lastGoalEventTick = Plugin.Tick;
    }

    internal static void OnStageChanged(string stage)
    {
        _lastGoalEventTick = Plugin.Tick;
        _stageEvent = stage;
    }

    internal static string FindActiveBotName() => FindBot()?.TSPlayer?.Name ?? "";

    /// <summary>Тестовый хук (/bt proactive): проактивный вызов в обход гейта «реальный игрок онлайн».</summary>
    internal static string ForceProactiveForTest()
    {
        if (Config.HybridMode) return "hybrid-needs-driver";
        if (!Config.LlmEnabled) return "llm-disabled";
        var queue = _requests;
        if (queue == null) return "no-queue";
        if (FindBot() == null) return "no-bot";
        if (Interlocked.CompareExchange(ref _proactiveInFlight, 1, 0) != 0) return "busy";
        string text = "Бот простаивает: активной цели нет. Выбери следующее действие или NONE.";
        if (queue.TryAdd(new BotRequest(null, text, true)))
        {
            _proactiveSentTick = Plugin.Tick;
            _nextProactiveTick = Plugin.Tick + ProactiveCooldownTicks;
            _lastGoalEventTick = Plugin.Tick;
            Plugin.Log($"[plan] proactive trigger: {text}");
            return "queued";
        }
        Interlocked.Exchange(ref _proactiveInFlight, 0);
        return "queue-failed";
    }

    internal static string ApplyPlanAction(string fn, string arg, TSPlayer? speaker, string text, string source)
    {
        return Apply(new BotAction(speaker, fn, arg, text, source));
    }

    /// <summary>Выполнить серверное REST-действие для конкретного гибридного тела.</summary>
    internal static string ApplyHybridRest(DummyPlayer dummy, string arg)
    {
        if (dummy == null) return "no-bot";
        return HandleRest(dummy, BotMemory.Get(dummy.TSPlayer?.Name ?? ""), arg ?? "");
    }

    private static bool HasRealPlayerOnline()
    {
        var players = TShock.Players;
        if (players == null) return false;
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            if (p == null || !p.Active || p.TPlayer == null) continue;
            if (IsFake(p)) continue;
            int who = p.TPlayer.whoAmI;
            if (who >= 0 && who < 255) return true;
        }
        return false;
    }

    private static void ProactiveTick()
    {
        try
        {
            if (Config.HybridMode) return;
            if (_proactiveInitTick == 0)
            {
                _proactiveInitTick = Math.Max(1, Plugin.Tick);
                _nextProactiveTick = _proactiveInitTick + StartupGraceTicks;
                _lastGoalEventTick = _proactiveInitTick;
            }
            if (!Config.LlmEnabled) return;
            // страховка от зависшего флага (воркер не ответил за 40 с)
            if (_proactiveInFlight != 0 && Plugin.Tick - _proactiveSentTick > 40 * 60)
                Interlocked.Exchange(ref _proactiveInFlight, 0);
            if (Plugin.Tick < _nextProactiveTick) return;
            if (PlanExecutor.Busy) return;
            if (Interlocked.CompareExchange(ref _proactiveInFlight, 1, 0) != 0) return;

            bool sent = false;
            (string Kind, string Arg, string Result) ev = default;
            bool haveEv = false;
            try
            {
                var queue = _requests;
                if (queue == null) return;
                var bot = FindBot();
                if (bot == null) return;
                var plr = bot.TSPlayer?.TPlayer;
                if (plr == null || plr.dead) return;
                string botName = bot.TSPlayer?.Name ?? "";
                if (BrainHttp.CurrentOrder(botName).Seq > 0 && !BrainHttp.IsDone(botName)) return;
                if (!HasRealPlayerOnline()) return;
                var state = BotMemory.Get(bot.TSPlayer?.Name ?? "");
                if (state.PendingQuestion != null) return;

                string? text = null;
                if (_stageEvent != null)
                {
                    var stg = _stageEvent;
                    _stageEvent = null;
                    text = $"Стадия развития сменилась на {stg} ({StageManager.StageTitle(stg)}). Выбери следующее действие или NONE.";
                }
                else if (GoalEvents.TryDequeue(out ev))
                {
                    haveEv = true;
                    string verb = ev.Result.StartsWith("done") || ev.Result == "reached" || ev.Result == "built" ? "завершена" : "провалилась";
                    text = $"Цель {ev.Kind} '{ev.Arg}' {verb} (result={ev.Result}). Выбери следующее действие или NONE.";
                }
                else if (Plugin.Tick - _lastGoalEventTick >= IdleTriggerTicks)
                {
                    text = "Бот простаивает: активной цели нет. Выбери следующее действие или NONE.";
                }
                if (text == null) return;

                if (queue.TryAdd(new BotRequest(null, text, true)))
                {
                    sent = true;
                    _nextProactiveTick = Plugin.Tick + ProactiveCooldownTicks;
                    _lastGoalEventTick = Plugin.Tick;
                    _proactiveSentTick = Plugin.Tick;
                    Plugin.Log($"[plan] proactive trigger: {text}");
                }
            }
            finally
            {
                if (!sent)
                {
                    if (haveEv) GoalEvents.Enqueue(ev);
                    Interlocked.Exchange(ref _proactiveInFlight, 0);
                }
            }
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _proactiveInFlight, 0);
            Plugin.LogError("ProactiveTick failed", ex);
        }
    }

    private static string Apply(BotAction act)
    {
        var dummy = FindBot();
        if (dummy == null) { Plugin.Log($"no active bot to apply {act.Fn}"); return "no-bot"; }

        var botName = dummy.TSPlayer?.Name ?? "";
        var state = BotMemory.Get(botName);

        Plugin.Log($"action [{act.Source}] '{act.Text}' from {act.Speaker?.Name ?? "?"} -> {act.Fn} '{act.Arg}'");

        string result = "ok";
        switch (act.Fn)
        {
            // Примечание.
            // FOLLOW удалён (задача 1); состояние DummyPlayer.Follow оставлено reserved для будущих целей.
            case "STOP":
                PlanExecutor.Reset();
                state.CurrentGoal = "";
                state.GoalProgress = 0f;
                dummy.Follow = null;
                dummy.HoldPosition = true;
                dummy.NeedsAutoHold = false;
                dummy.NeedsHoldUntil = 0;
                BrainHttp.SetOrder(botName, "rest", 0, 0, "manual-stop", 600);
                Reply(dummy, "Стою.");
                break;
            case "JUMP":
                dummy.HoldPosition = false;
                BrainHttp.SetOrder(botName, "jump", 0, 0, "manual-jump", 8);
                Reply(dummy, "Прыгаю!");
                break;
            case "STATUS":
            {
                var pl = dummy.TSPlayer?.TPlayer;
                if (pl == null) { Reply(dummy, "Игрок ещё не создан."); break; }
                Reply(dummy, $"Я на ({(int)(pl.position.X / 16f)}, {(int)(pl.position.Y / 16f)}), HP {pl.statLife}/{pl.statLifeMax}.");
                break;
            }
            case "SAY":
                result = HandleSay(dummy, state, act.Arg);
                break;
            case "DIG":
                result = Dig(dummy, act.Arg);
                break;

            // ---- новые: настоящие handlers ----
            case "ITEM":
                result = ItemHandler.Run(dummy, act.Speaker, act.Arg);
                break;
            case "CHEST":
                result = ChestHandler.Run(dummy, act.Arg);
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
                result = CraftHandler.Run(dummy, act.Arg);
                break;
            case "BUILD":
                result = "build-not-supported-by-genuine-client-navigation";
                Reply(dummy, "Старый серверный строитель отключён: движение и действия выполняет настоящий клиент Terraria.");
                break;
            case "GOTO":
                result = HandleGoto(dummy, state, act.Arg);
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
        BotMemory.Save(botName);
        WriteDecision(act, state, snap, result);
        return result;
    }

    /// <summary>Прямое выполнение действия в обход LLM (для /bt act и детерминированных smoke-тестов).</summary>
    internal static string ExecuteForTest(string fn, string arg, string source = "bt-act")
    {
        var dummy = FindBot();
        if (dummy == null) return "no-bot";
        var normFn = (fn ?? "").Trim().ToUpperInvariant();
        if (!MenuBuilder.Functions.Contains(normFn)) return $"unknown-fn:{normFn}";
        return Apply(new BotAction(null!, normFn, (arg ?? "").Trim(), "", source));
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

    #region Примечание

    private static string HandleSay(DummyPlayer dummy, BotState state, string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return "empty";

        string text;
        if (arg.StartsWith("phrase:", StringComparison.OrdinalIgnoreCase))
        {
            var key = arg["phrase:".Length..].Trim();
            var (cat, idx, lines) = Phrases.Lookup(key);
            if (lines.Length == 0) { Plugin.Log($"unknown phrase: {key}"); return $"unknown-phrase:{cat}"; }
            text = Phrases.Fill(lines[Math.Clamp(idx, 0, lines.Length - 1)], WorldSnapshot.Collect(dummy, state, null));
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

        var name = GetBotName(dummy);
        if (!BotSpeechGuard.TryAccept(name, text))
        {
            Plugin.Log($"[chat] suppressed repeated outbound message bot='{name}'");
            return "duplicate-suppressed";
        }

        bool isQuestion = text.EndsWith("?") || text.EndsWith("？");
        if (Plugin.Config.HybridMode)
            BrainHttp.Say(name, text);
        else
            dummy.ChatText(text);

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
                state.CurrentGoal = "";
                dummy.Follow = null;
                dummy.HoldPosition = true;
                dummy.NeedsAutoHold = false;
                dummy.NeedsHoldUntil = 0;
                BrainHttp.SetOrder(GetBotName(dummy), "rest", 0, 0, arg, 600);
                Reply(dummy, arg == "retreat" ? "Отступаю." : "Жду.");
                return $"rest-{arg}";
            case "heal":
            {
                var plr = dummy.TSPlayer?.TPlayer;
                if (plr == null) return "no-player";
                if (plr.statLife >= plr.statLifeMax)
                {
                    Reply(dummy, "Я здоров.");
                    return "rest-heal-full";
                }
                int slot = -1, heal = 0;
                for (int i = 0; i < 58 && plr.inventory != null && i < plr.inventory.Length; i++)
                {
                    var it = plr.inventory[i];
                    if (it == null || it.IsAir || it.stack <= 0 || it.healLife <= 0) continue;
                    slot = i; heal = it.healLife; break;
                }
                if (slot < 0)
                {
                    Reply(dummy, "Нет лечебных зелий в сумке.");
                    return "rest-heal-no-potion";
                }
                if (!InventoryUtil.ConsumeOne(dummy, plr, slot))
                {
                    Reply(dummy, "Не смог выпить зелье.");
                    return "rest-heal-fail";
                }
                int before = plr.statLife;
                plr.statLife = Math.Min(plr.statLifeMax, plr.statLife + heal);
                dummy.SendPacket(new PlayerHealth { StatLife = (short)plr.statLife, StatLifeMax = (short)plr.statLifeMax });
                BotMemory.AddDiary(GetBotName(dummy), "rest", $"heal potion +{heal} hp {before}->{plr.statLife}/{plr.statLifeMax}");
                Reply(dummy, $"Выпил зелье: HP {before}->{plr.statLife}/{plr.statLifeMax}.");
                return "rest-heal";
            }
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

    #region Handlers: команды движения настоящего Terraria-клиента

    private static string HandleGather(DummyPlayer dummy, BotState state, string arg)
    {
        var name = GetBotName(dummy);
        string? trade = NeedsDriver.NormalizeGatherTrade(arg);
        if (trade == null)
        {
            Reply(dummy, $"Не понял ресурс '{arg}'. Доступно: дерево, камень, медь, олово, железо, свинец, серебро, вольфрам, золото, платина.");
            return $"gather-unknown:{arg}";
        }
        if (!NeedsDriver.TryQueueManualGather(dummy, trade))
        {
            Reply(dummy, $"Не могу начать добычу '{trade}': не нашёл подходящий блок или инструмент.");
            return $"gather-unavailable:{trade}";
        }

        dummy.HoldPosition = false;
        state.CurrentGoal = $"gather:{trade}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"gather:{trade} (asked: {arg})");
        BotMemory.Save(name);
        Reply(dummy, $"Добываю: {trade}.");
        return "goal-gather";
    }

    private static string HandleFight(DummyPlayer dummy, BotState state, string arg)
    {
        string target = string.IsNullOrWhiteSpace(arg) ? "nearest" : arg.Trim();
        if (!NeedsDriver.TryQueueManualFight(dummy, target))
        {
            Reply(dummy, target == "boss"
                ? "Рядом не найден доступный босс или нет подходящего оружия."
                : "Не нашёл подходящего противника или оружия.");
            return $"fight-unavailable:{target}";
        }

        var name = GetBotName(dummy);
        dummy.HoldPosition = false;
        state.CurrentGoal = $"fight:{target}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"fight:{target}");
        BotMemory.Save(name);
        Reply(dummy, target == "boss" ? "Иду на босса." : "Атакую.");
        return "goal-fight";
    }

    private static string HandleGoto(DummyPlayer dummy, BotState state, string arg)
    {
        var match = Regex.Match(arg ?? "", @"(-?\d+)\s*,\s*(-?\d+)");
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out int gx) ||
            !int.TryParse(match.Groups[2].Value, out int gy))
        {
            Reply(dummy, "Формат: GOTO x,y (координаты тайла).");
            return $"goto-bad-arg:{arg}";
        }
        if (!WorldGen.InWorld(gx, gy, 2))
        {
            Reply(dummy, $"Вне мира: ({gx},{gy}).");
            return "goto-out-of-world";
        }

        string name = GetBotName(dummy);
        dummy.HoldPosition = false;
        BrainHttp.SetOrder(name, "goto", gx, gy, "chat-goto", 0);
        state.CurrentGoal = $"goto:{gx},{gy}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"goto ({gx},{gy})");
        BotMemory.Save(name);
        Reply(dummy, $"Иду к ({gx},{gy}).");
        return "goal-goto";
    }

    private static string HandleExplore(DummyPlayer dummy, BotState state, string arg)
    {
        var player = dummy.TSPlayer?.TPlayer;
        if (player == null) return "no-player";
        string direction = string.IsNullOrWhiteSpace(arg) ? "cave" : arg.Trim().ToLowerInvariant();
        int x = (int)(player.Center.X / 16f);
        int y = (int)(player.Center.Y / 16f);
        switch (direction)
        {
            case "east": x += 28; break;
            case "west": x -= 28; break;
            case "north":
            case "sky": y -= 18; break;
            case "south":
            case "cave": y += 20; break;
            case "underworld": y = Math.Max(y + 20, Main.UnderworldLayer - 12); break;
            case "ocean": x = x < Main.maxTilesX / 2 ? 30 : Main.maxTilesX - 30; break;
            case "dungeon": x = Main.dungeonX; y = Math.Max(y, (int)Main.worldSurface + 20); break;
            default:
                Reply(dummy, $"Направление '{direction}' пока не поддерживается навигацией клиента.");
                return $"explore-unsupported:{direction}";
        }

        if (!WorldGen.InWorld(x, y, 3))
        {
            Reply(dummy, "Цель исследования находится за границей мира.");
            return "explore-out-of-world";
        }

        string name = GetBotName(dummy);
        dummy.HoldPosition = false;
        BrainHttp.SetOrder(name, "explore", x, y, direction, 900);
        state.CurrentGoal = $"explore:{direction}";
        state.GoalProgress = 0f;
        BotMemory.AddDiary(name, "goal", $"explore:{direction} -> ({x},{y})");
        BotMemory.Save(name);
        Reply(dummy, $"Исследую: {direction}.");
        return "goal-explore";
    }



    #region Примечание

    /// <summary>DIG asks the genuine Terraria client to use its own pickaxe.</summary>
    private static string Dig(DummyPlayer dummy, string arg)
    {
        var player = dummy.TSPlayer?.TPlayer;
        if (player == null) return "no-player";

        string mode = (arg ?? "").Trim().ToLowerInvariant();
        int tx;
        int ty;
        if (mode == "down")
        {
            tx = (int)(player.Center.X / 16f);
            ty = (int)((player.position.Y + player.height) / 16f);
            for (int dy = 0; dy <= 3 && WorldGen.InWorld(tx, ty + dy, 1); dy++)
            {
                var tile = Main.tile[tx, ty + dy];
                if (tile != null && tile.active()) { ty += dy; break; }
            }
        }
        else if (mode == "front" || mode.Length == 0)
        {
            int cx = (int)(player.Center.X / 16f);
            int cy = (int)(player.Center.Y / 16f);
            int direction = player.direction >= 0 ? 1 : -1;
            tx = cx + direction;
            ty = cy;
            for (int dx = 1; dx <= 3; dx++)
            {
                int x = cx + direction * dx;
                if (!WorldGen.InWorld(x, cy, 1)) break;
                var tile = Main.tile[x, cy];
                if (tile != null && tile.active()) { tx = x; break; }
            }
        }
        else
        {
            var match = Regex.Match(mode, @"^(-?\d+)\s*,\s*(-?\d+)$");
            if (!match.Success ||
                !int.TryParse(match.Groups[1].Value, out tx) ||
                !int.TryParse(match.Groups[2].Value, out ty))
            {
                Reply(dummy, "Формат: down, front или x,y.");
                return "dig-bad-arg";
            }
        }

        if (!WorldGen.InWorld(tx, ty, 2))
        {
            Reply(dummy, $"Вне границ мира: ({tx},{ty}).");
            return "dig-out-of-bounds";
        }
        var target = Main.tile[tx, ty];
        if (target == null || !target.active())
        {
            Reply(dummy, $"Тут уже пусто: ({tx},{ty}).");
            return "dig-empty";
        }

        string tool = NeedsDriver.GatherOrderArg(player, "stone");
        if (string.IsNullOrWhiteSpace(tool))
        {
            Reply(dummy, "Нет кирки в горячей панели.");
            return "dig-no-pick";
        }

        dummy.HoldPosition = false;
        BrainHttp.SetOrder(GetBotName(dummy), "mine", tx, ty, tool, 900);
        Reply(dummy, $"Клиент копает ({tx},{ty})...");
        return "dig-started";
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

    // FOLLOW удалён (задача 1): ResolveFollowTarget/IsValidTarget больше не используются.

    internal static void Reply(DummyPlayer dummy, string text)
    {
        if (!Config.BridgeReplies) return;
        string name = GetBotName(dummy);
        if (!BotSpeechGuard.TryAccept(name, text))
        {
            Plugin.Log($"[chat] suppressed repeated outbound reply bot='{name}'");
            return;
        }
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

    #endregion // Handlers: команды движения настоящего Terraria-клиента
}
