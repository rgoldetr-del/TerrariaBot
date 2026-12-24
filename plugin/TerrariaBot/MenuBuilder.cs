using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FakePlayer;

internal class ParsedAction
{
    public string Fn { get; set; } = "NONE";
    public string Arg { get; set; } = "";
    public string? Error { get; set; }
}

/// <summary>
/// Меню действий для LLM: 14 функций + NONE.
/// Старые (STOP/JUMP/STATUS/SAY/DIG) сохранены для совместимости со smoke-тестами.
/// Новые: GATHER, FIGHT, EXPLORE, CRAFT, CHECK, REST, REMEMBER, CHEST, ITEM.
/// FOLLOW удалён (задача 1): бот больше не ходит за игроком по чату.
/// </summary>
internal static class MenuBuilder
{
    internal static readonly string[] Functions =
    {
        "STOP", "JUMP", "STATUS", "SAY", "DIG",
        "GATHER", "FIGHT", "EXPLORE", "CRAFT", "CHECK", "REST", "REMEMBER", "CHEST", "ITEM",
        "BUILD", "GOTO", "NONE"
    };

    /// <summary>Подсказки для промпта: fn -> допустимые arg. Используется PromptTemplate.</summary>
    internal static readonly Dictionary<string, string> ArgHint = new()
    {
        ["STOP"]     = "",
        ["JUMP"]     = "",
        ["STATUS"]   = "",
        ["SAY"]      = "free:<текст> | phrase:<category>:<index> | <текст>",
        ["DIG"]      = "down | front | x,y",
        ["GATHER"]   = "wood | stone | copper | iron | gold | <название>",
        ["FIGHT"]    = "nearest | boss | <имя NPC>",
        ["EXPLORE"]  = "cave | east | west | north | south | jungle | desert | snow | ocean | dungeon | corruption | crimson | underworld | sky",
        ["CRAFT"]    = "<название предмета>",
        ["CHECK"]    = "chests | ground | nearby | inventory",
        ["REST"]     = "retreat | heal | afk",
        ["REMEMBER"] = "<имя_места>",
        ["ITEM"]     = "pickup <name|all> | drop <name> | wear <name> | give <name> <player|me>",
        ["CHEST"]    = "list | search <name> | take <name> | store <name>",
        ["BUILD"]    = "pillar | bridge | wall | torch",
        ["GOTO"]     = "x,y",
        ["NONE"]     = "",
    };

    internal static JObject BuildSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JObject
        {
            ["fn"] = new JObject
            {
                ["type"] = "string",
                ["enum"] = new JArray(Functions),
            },
            ["arg"] = new JObject { ["type"] = "string" },
        },
        ["required"] = new JArray("fn", "arg"),
        ["additionalProperties"] = false,
    };

    /// <summary>
    /// Задача 5: JSON-схема плана для llama.cpp (json_schema).
    /// {"blocks":[{"type":"say|do|wait","value":"..."}],"goal":{"fn":"...","arg":"..."},"on_fail":"..."}
    /// </summary>
    internal static JObject BuildPlanSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JObject
        {
            ["blocks"] = new JObject
            {
                ["type"] = "array",
                ["maxItems"] = 4,
                ["items"] = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject
                    {
                        ["type"] = new JObject { ["type"] = "string", ["enum"] = new JArray("say", "do", "wait") },
                        ["value"] = new JObject { ["type"] = "string" },
                    },
                    ["required"] = new JArray("type", "value"),
                    ["additionalProperties"] = false,
                },
            },
            ["goal"] = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["fn"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Functions) },
                    ["arg"] = new JObject { ["type"] = "string" },
                },
                ["required"] = new JArray("fn", "arg"),
                ["additionalProperties"] = false,
            },
            ["on_fail"] = new JObject { ["type"] = "string" },
        },
        ["required"] = new JArray("blocks", "goal", "on_fail"),
        ["additionalProperties"] = false,
    };

    internal static ParsedAction Parse(string answer)
    {
        var result = new ParsedAction { Fn = "NONE", Arg = "" };
        if (string.IsNullOrWhiteSpace(answer)) { result.Error = "empty"; return result; }

        int a = answer.IndexOf('{'), b = answer.LastIndexOf('}');
        if (a < 0 || b <= a) { result.Error = "no-json"; return result; }

        try
        {
            var obj = JObject.Parse(answer[a..(b + 1)]);
            var fn = (obj["fn"]?.ToString() ?? "NONE").Trim().ToUpperInvariant();
            var arg = (obj["arg"]?.ToString() ?? "").Trim();

            if (!Functions.Contains(fn)) { result.Error = $"unknown-fn:{fn}"; return result; }
            if (fn == "NONE") arg = "";

            result.Fn = fn;
            result.Arg = arg;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"parse:{ex.GetType().Name}";
            return result;
        }
    }

    internal static bool Validate(ParsedAction act, WorldSnapshot snap, out string error)
    {
        error = "";
        switch (act.Fn)
        {
            case "NONE":
            case "STOP":
            case "JUMP":
            case "STATUS":
                if (!string.IsNullOrEmpty(act.Arg)) { error = $"{act.Fn}:arg-not-empty"; return false; }
                return true;

            case "SAY":
                if (act.Arg.Length == 0) { error = "SAY:empty-arg"; return false; }
                if (act.Arg.Length > 200) { error = "SAY:arg-too-long"; return false; }
                if (act.Arg.StartsWith("phrase:", StringComparison.OrdinalIgnoreCase))
                {
                    var key = act.Arg["phrase:".Length..].Trim();
                    var (cat, _, lines) = Phrases.Lookup(key);
                    if (lines.Length == 0) { error = $"SAY:unknown-phrase:{cat}"; return false; }
                }
                return true;

            case "DIG":
                if (act.Arg == "down" || act.Arg == "front") return true;
                if (Regex.IsMatch(act.Arg, @"^-?\d+\s*,\s*-?\d+$")) return true;
                error = "DIG:bad-arg";
                return false;

            case "GATHER":
                if (act.Arg.Length == 0 || act.Arg.Length > 40) { error = "GATHER:bad-arg"; return false; }
                return true;

            case "FIGHT":
                if (act.Arg == "nearest" || act.Arg == "boss") return true;
                if (act.Arg.Length > 0 && act.Arg.Length <= 40) return true;
                error = "FIGHT:bad-arg";
                return false;

            case "EXPLORE":
                var dirs = new[] { "cave", "east", "west", "north", "south", "jungle", "desert", "snow",
                                   "ocean", "dungeon", "corruption", "crimson", "underworld", "sky" };
                if (dirs.Contains(act.Arg.ToLowerInvariant())) return true;
                error = $"EXPLORE:unknown:{act.Arg}";
                return false;

            case "CRAFT":
                if (act.Arg.Length == 0 || act.Arg.Length > 60) { error = "CRAFT:bad-arg"; return false; }
                return true;

            case "CHECK":
                var cks = new[] { "ground", "nearby", "inventory", "chests" };  // chests — legacy-совместимость (HandleCheck умеет)
                if (cks.Contains(act.Arg.ToLowerInvariant())) return true;
                error = $"CHECK:unknown:{act.Arg}";
                return false;

            case "CHEST":
            {
                var parts = act.Arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) { error = "CHEST:empty-arg"; return false; }
                var sub = parts[0].ToLowerInvariant();
                var subs = new[] { "list", "search", "take", "store" };
                if (!subs.Contains(sub)) { error = $"CHEST:unknown-sub:{sub}"; return false; }
                return true;
            }

            case "REST":
                var rs = new[] { "retreat", "heal", "afk" };
                if (rs.Contains(act.Arg.ToLowerInvariant())) return true;
                error = $"REST:unknown:{act.Arg}";
                return false;

            case "REMEMBER":
                if (Regex.IsMatch(act.Arg, @"^[A-Za-zА-Яа-яЁё0-9_\- ]{1,30}$")) return true;
                error = "REMEMBER:bad-name";
                return false;

            case "BUILD":
            {
                var bs = new[] { "pillar", "bridge", "wall", "torch" };
                if (bs.Contains(act.Arg.ToLowerInvariant())) return true;
                error = $"BUILD:unknown:{act.Arg}";
                return false;
            }

            case "GOTO":
                if (Regex.IsMatch(act.Arg, @"^-?\d+\s*,\s*-?\d+$")) return true;
                error = "GOTO:expected x,y";
                return false;

            case "ITEM":
            {
                var parts = act.Arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) { error = "ITEM:empty-arg"; return false; }
                var sub = parts[0].ToLowerInvariant();
                var subs = new[] { "pickup", "drop", "wear", "give" };
                if (!subs.Contains(sub)) { error = $"ITEM:unknown-sub:{sub}"; return false; }
                return true;
            }

            default:
                error = $"unknown-fn:{act.Fn}";
                return false;
        }
    }
}