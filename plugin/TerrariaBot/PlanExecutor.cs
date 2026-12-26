using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

internal sealed class PlanStep
{
    public string Type { get; set; } = "";   // say | do | wait
    public string Value { get; set; } = "";
}

internal sealed class BotPlan
{
    public List<PlanStep> Blocks { get; } = new();
    public string GoalFn { get; set; } = "NONE";
    public string GoalArg { get; set; } = "";
    public string OnFail { get; set; } = "";
    public TSPlayer? Speaker { get; set; }
    public string Text { get; set; } = "";
    public string Source { get; set; } = "llm";
}

/// <summary>
/// Задача 5: план LLM = blocks (0–4 instant: say/do/wait) + goal (опционально) + on_fail.
/// Выполняется детерминированно в главном потоке (BotBridge.Update -> Tick).
/// Логи: [plan] start / step i/n / goal / fail.
/// </summary>
internal static class PlanExecutor
{
    private static readonly ConcurrentQueue<BotPlan> Queue = new();
    private static BotPlan? _active;
    private static int _step;
    private static long _waitUntilTick;
    private static long _lastWaitLogTick;

    internal static bool Busy => _active != null || !Queue.IsEmpty;

    internal static void Reset()
    {
        while (Queue.TryDequeue(out _)) { }
        _active = null;
        _step = 0;
        _waitUntilTick = 0;
    }

    internal static void Enqueue(BotPlan plan) => Queue.Enqueue(plan);

    // Instant-функции, допустимые в блоке "do".
    private static readonly string[] InstantFns =
    {
        "STOP", "JUMP", "STATUS", "SAY", "DIG", "CHECK", "CHEST", "ITEM", "CRAFT", "REST", "REMEMBER"
    };

    // ===== Валидация/парсинг JSON-плана =====

    /// <summary>Похож ли ответ на план (есть blocks или goal).</summary>
    internal static bool LooksLikePlan(string answer)
    {
        try
        {
            int a = answer.IndexOf('{'), b = answer.LastIndexOf('}');
            if (a < 0 || b <= a) return false;
            var obj = JObject.Parse(answer[a..(b + 1)]);
            return obj["blocks"] != null || obj["goal"] != null;
        }
        catch { return false; }
    }

    /// <summary>Распарсить и провалидировать план. null + error при ошибке.</summary>
    internal static BotPlan? Parse(string answer, out string error)
    {
        error = "";
        int a = answer.IndexOf('{'), b = answer.LastIndexOf('}');
        if (a < 0 || b <= a) { error = "no-json"; return null; }

        JObject obj;
        try { obj = JObject.Parse(answer[a..(b + 1)]); }
        catch (Exception ex) { error = $"json:{ex.GetType().Name}"; return null; }

        var plan = new BotPlan();
        var blocks = obj["blocks"] as JArray;
        if (blocks != null)
        {
            if (blocks.Count > 4) { error = $"too-many-blocks:{blocks.Count}"; return null; }
            for (int i = 0; i < blocks.Count; i++)
            {
                var item = blocks[i] as JObject;
                if (item == null) { error = $"block[{i}]:not-object"; return null; }
                string type = (item["type"]?.ToString() ?? "").Trim().ToLowerInvariant();
                string value = (item["value"]?.ToString() ?? "").Trim();
                var step = new PlanStep { Type = type, Value = value };
                switch (type)
                {
                    case "say":
                        if (value.Length == 0) { error = $"block[{i}]:say-empty"; return null; }
                        if (value.Length > 200) { error = $"block[{i}]:say-too-long"; return null; }
                        if (value.StartsWith("phrase:", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = value["phrase:".Length..].Trim();
                            var (cat, _, lines) = Phrases.Lookup(key);
                            if (lines.Length == 0) { error = $"block[{i}]:unknown-phrase:{cat}"; return null; }
                        }
                        else if (!value.StartsWith("free:", StringComparison.OrdinalIgnoreCase))
                        {
                            step.Value = "free:" + value;
                        }
                        break;

                    case "do":
                    {
                        if (value.Length == 0) { error = $"block[{i}]:do-empty"; return null; }
                        var parts = value.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                        string fn = parts[0].ToUpperInvariant();
                        string arg = parts.Length > 1 ? parts[1].Trim() : "";
                        if (!InstantFns.Contains(fn)) { error = $"block[{i}]:do-not-instant:{fn}"; return null; }
                        var pa = new ParsedAction { Fn = fn, Arg = arg };
                        if (!MenuBuilder.Validate(pa, new WorldSnapshot(), out var verr)) { error = $"block[{i}]:{verr}"; return null; }
                        step.Value = arg.Length > 0 ? $"{fn} {arg}" : fn;
                        break;
                    }

                    case "wait":
                    {
                        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float sec))
                        { error = $"block[{i}]:wait-bad:{value}"; return null; }
                        sec = Math.Clamp(sec, 0.1f, 10f);
                        step.Value = sec.ToString("0.0", CultureInfo.InvariantCulture);
                        break;
                    }

                    default:
                        error = $"block[{i}]:unknown-type:{type}";
                        return null;
                }
                plan.Blocks.Add(step);
            }
        }

        var goal = obj["goal"] as JObject;
        if (goal != null)
        {
            string gfn = (goal["fn"]?.ToString() ?? "NONE").Trim().ToUpperInvariant();
            string garg = (goal["arg"]?.ToString() ?? "").Trim();
            if (gfn.Length == 0) gfn = "NONE";
            if (!MenuBuilder.Functions.Contains(gfn)) { error = $"goal:unknown-fn:{gfn}"; return null; }
            if (gfn == "NONE") garg = "";
            var pa = new ParsedAction { Fn = gfn, Arg = garg };
            if (!MenuBuilder.Validate(pa, new WorldSnapshot(), out var gerr)) { error = $"goal:{gerr}"; return null; }
            plan.GoalFn = gfn;
            plan.GoalArg = garg;
        }

        string onFail = (obj["on_fail"]?.ToString() ?? "").Trim();
        if (onFail.Length > 0)
        {
            if (onFail.StartsWith("phrase:", StringComparison.OrdinalIgnoreCase))
            {
                var key = onFail["phrase:".Length..].Trim();
                var (cat, _, lines) = Phrases.Lookup(key);
                if (lines.Length == 0) { error = $"on_fail:unknown-phrase:{cat}"; return null; }
            }
            else if (!onFail.StartsWith("free:", StringComparison.OrdinalIgnoreCase))
            {
                onFail = "free:" + onFail;
            }
        }
        plan.OnFail = onFail;

        // Пустой план (blocks=[], goal.fn=NONE) — валидный no-op (LLM выбрала «ничего не делать»).

        return plan;
    }

    // ===== Исполнение (главный поток) =====

    internal static void Tick()
    {
        if (_active == null)
        {
            if (!Queue.TryDequeue(out _active)) return;
            _step = 0;
            _waitUntilTick = 0;
            Plugin.Log($"[plan] start source={_active.Source} blocks={_active.Blocks.Count} goal={_active.GoalFn} {(string.IsNullOrEmpty(_active.GoalArg) ? "" : _active.GoalArg)} on_fail='{_active.OnFail}'".Replace("  ", " "));
        }

        if (_waitUntilTick > 0)
        {
            if (Plugin.Tick < _waitUntilTick) return;
            _waitUntilTick = 0;
            Plugin.Log("[plan] wait done");
        }

        int guard = 0;
        while (_active != null && guard++ < 16)
        {
            var plan = _active;
            int total = plan.Blocks.Count;

            if (_step >= total)
            {
                _active = null;
                RunGoal(plan);
                return;
            }

            var step = plan.Blocks[_step];
            int idx = _step + 1;

            if (step.Type == "wait")
            {
                float sec = float.TryParse(step.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float s) ? s : 0.5f;
                _waitUntilTick = Plugin.Tick + Math.Max(1, (long)(Math.Clamp(sec, 0.1f, 10f) * 60f));
                _step++;
                Plugin.Log($"[plan] step {idx}/{total} wait {step.Value}s");
                return;
            }

            string fn, arg;
            if (step.Type == "say") { fn = "SAY"; arg = step.Value; }
            else
            {
                var parts = step.Value.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                fn = parts[0];
                arg = parts.Length > 1 ? parts[1] : "";
            }

            string res;
            try { res = BotBridge.ApplyPlanAction(fn, arg, plan.Speaker, plan.Text, "plan"); }
            catch (Exception ex) { Plugin.LogError($"[plan] step {idx}/{total} threw", ex); res = "error"; }

            bool fail = IsFailure(res);
            Plugin.Log($"[plan] step {idx}/{total} {step.Type} {step.Value} -> {(fail ? "FAIL:" : "")}{res}");
            if (fail)
            {
                Abort(plan, $"block {idx}/{total} {step.Type} '{step.Value}' failed: {res}");
                return;
            }
            _step++;
        }
    }

    private static void RunGoal(BotPlan plan)
    {
        string name = plan.Speaker?.Name ?? "bot";
        if (string.IsNullOrEmpty(plan.GoalFn) || plan.GoalFn == "NONE")
        {
            // No-op: прогоняем через Apply, чтобы в логе/decision было честное -> NONE.
            try { BotBridge.ApplyPlanAction("NONE", "", plan.Speaker, plan.Text ?? "", plan.Source); }
            catch (Exception ex) { Plugin.LogError("[plan] none failed", ex); }
            Diary(plan, $"plan done: blocks only (goal NONE)");
            Plugin.Log($"[plan] done: blocks only");
            return;
        }

        Plugin.Log($"[plan] goal {plan.GoalFn} {plan.GoalArg}".TrimEnd());
        string res;
        try { res = BotBridge.ApplyPlanAction(plan.GoalFn, plan.GoalArg, plan.Speaker, plan.Text, plan.Source); }
        catch (Exception ex) { Plugin.LogError("[plan] goal threw", ex); res = "error"; }

        bool fail = IsFailure(res);
        Plugin.Log($"[plan] goal {plan.GoalFn} {plan.GoalArg} -> {(fail ? "FAIL:" : "")}{res}".Replace("  ", " "));
        Diary(plan, $"goal {plan.GoalFn} {(string.IsNullOrEmpty(plan.GoalArg) ? "" : plan.GoalArg)} -> {(fail ? "fail:" : "")}{res}");

        if (fail && !string.IsNullOrEmpty(plan.OnFail))
        {
            try { BotBridge.ApplyPlanAction("SAY", plan.OnFail, plan.Speaker, plan.Text, "plan"); }
            catch (Exception ex) { Plugin.LogError("[plan] on_fail say threw", ex); }
            Plugin.Log($"[plan] on_fail '{plan.OnFail}'");
        }
    }

    private static void Abort(BotPlan plan, string reason)
    {
        _active = null;
        _step = 0;
        _waitUntilTick = 0;
        Plugin.Log($"[plan] abort: {reason}");
        if (!string.IsNullOrEmpty(plan.OnFail))
        {
            try { BotBridge.ApplyPlanAction("SAY", plan.OnFail, plan.Speaker, plan.Text, "plan"); }
            catch (Exception ex) { Plugin.LogError("[plan] on_fail say threw", ex); }
            Plugin.Log($"[plan] on_fail '{plan.OnFail}'");
        }
        Diary(plan, $"abort: {reason}; on_fail='{plan.OnFail}'");
    }

    private static void Diary(BotPlan plan, string text)
    {
        try
        {
            var name = BotBridge.FindActiveBotName();
            if (string.IsNullOrEmpty(name)) return;
            BotMemory.AddDiary(name, "plan", text);
            BotMemory.Save(name);
        }
        catch (Exception ex) { Plugin.LogError("[plan] diary failed", ex); }
    }

    internal static bool IsFailure(string? res)
    {
        if (string.IsNullOrEmpty(res)) return true;
        string r = res.ToLowerInvariant();
        if (r == "ok" || r.StartsWith("ok-") || r.StartsWith("ok_") || r.StartsWith("goal-")) return false;
        if (r.StartsWith("check-") && r != "check-unknown") return false;
        if (r.StartsWith("rest-") && r != "rest-unknown" && !r.Contains("fail") && !r.Contains("no-")) return false;
        if (r == "dig-started" || r == "remember-ok") return false;
        return r.Contains("fail") || r.Contains("unknown") || r.Contains("error") || r.Contains("bad") || r.Contains("no-potion")
            || r.StartsWith("no-") || r.StartsWith("empty") || r.StartsWith("not-") || r.StartsWith("missing")
            || r.StartsWith("cannot") || r.StartsWith("too-") || r.Contains("cooldown") || r.Contains("unresolved")
            || r.Contains("out-of") || r.Contains("no-path") || r.Contains("nopath") || r.Contains("timeout")
            || r == "dig-empty" || r == "dig-lava" || r == "no-bot" || r == "no-player" || r == "inventory-full";
    }
}
