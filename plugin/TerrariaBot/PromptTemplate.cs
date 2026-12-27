using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FakePlayer;

/// Примечание.
/// Сборка промпта для LLM: system prompt + few-shot + компактный снапшот + новое сообщение.
/// Примечание.
internal static class PromptTemplate
{
    internal static string SystemPrompt => """
Ты — диспетчер игрового бота Terraria (1.4.6.2). Всё выполняет бот, ты выбираешь действие.
Отвечай ТОЛЬКО JSON-планом: {"blocks":[...],"goal":{"fn":"ID","arg":"..."},"on_fail":"..."}

blocks — 0–4 быстрых блока:
- say: value "free:<текст>" или "phrase:<cat>:<idx>" (cat: need_help|found_ore|ask_biome|defer|stage_report|greet|dont_know|ok)
- do: value "<ФУНКЦИЯ> <arg>", только мгновенные: STOP, JUMP, CHECK, CHEST, ITEM, CRAFT, DIG, REST, REMEMBER, SAY, STATUS
- wait: value "<секунды>" 0.1–10
goal — одно главное действие (или NONE). on_fail — фраза при ошибке ("phrase:dont_know:0" | "free:<текст>" | "").

ФУНКЦИИ goal:
STOP | JUMP | STATUS — arg "";
SAY — "free:<текст>" (или просто текст);
DIG — down | front | x,y;
GATHER — wood | stone | copper | iron | silver | gold;
FIGHT — nearest | boss | <имя NPC>;
EXPLORE — cave | east | west | north | south | jungle | desert | snow | ocean | dungeon | corruption | crimson | underworld | sky;
CRAFT — <предмет>; CHECK — ground | nearby | inventory;
CHEST — "list" | "search <имя>" | "take <имя>" | "store <имя>";
REST — retreat | heal | afk; REMEMBER — <имя_места>;
ITEM — "pickup <имя|all>" | "drop <имя>" | "wear <имя>" | "give <имя> <игрок|me>";
BUILD — pillar | bridge | wall | torch; GOTO — "x,y"; NONE.

ПРАВИЛА:
- Обычно blocks=[], действие в goal.
- «скажи X» / «напиши X» -> SAY с arg "free:X" (НЕ phrase:).
- Несколько действий -> do-блоки в blocks + главное в goal.
- GATHER / FIGHT / EXPLORE / BUILD / GOTO — только в goal.
- «иди за мной», «следуй», «подойди ко мне», «не иди за мной» -> NONE. «ты где?» -> STATUS.
- Есть AVAILABLE GOALS -> выбирай цель из них.
- Есть WIKI CONTEXT и вопрос о Terraria -> SAY краткий факт из контекста (до 180 симв.), иначе NONE.
- Непонятно или невозможно -> NONE.

ПРИМЕРЫ:
«стой» -> {"blocks":[],"goal":{"fn":"STOP","arg":""},"on_fail":""}
«прыгни» -> {"blocks":[],"goal":{"fn":"JUMP","arg":""},"on_fail":""}
«где ты?» -> {"blocks":[],"goal":{"fn":"STATUS","arg":""},"on_fail":""}
«иди за мной» / «не иди за мной» -> {"blocks":[],"goal":{"fn":"NONE","arg":""},"on_fail":""}
«скажи привет» -> {"blocks":[],"goal":{"fn":"SAY","arg":"free:привет"},"on_fail":""}
«копай вниз» -> {"blocks":[],"goal":{"fn":"DIG","arg":"down"},"on_fail":""}
«добудь дерево» -> {"blocks":[],"goal":{"fn":"GATHER","arg":"wood"},"on_fail":""}
«что в сундуках?» -> {"blocks":[],"goal":{"fn":"CHEST","arg":"list"},"on_fail":""}
«возьми зелья и иди на восток» -> {"blocks":[{"type":"do","value":"CHEST search зелье"}],"goal":{"fn":"EXPLORE","arg":"east"},"on_fail":"free:Не получилось."}
«что делаешь?» -> {"blocks":[{"type":"say","value":"phrase:stage_report:0"}],"goal":{"fn":"NONE","arg":""},"on_fail":""}
""";

    internal static string FormatSnapshot(WorldSnapshot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("STATE:");
        sb.AppendLine($"  stage: {s.CurrentStage}");
        sb.AppendLine($"  goal: {(string.IsNullOrEmpty(s.CurrentGoal) ? "(none)" : $"\"{s.CurrentGoal}\" progress={s.GoalProgress:0.00}")}");
        sb.AppendLine($"  hp: {s.Hp}/{s.MaxHp}  mana: {s.Mana}/{s.MaxMana}  def: {s.Defense}  dead: {s.Dead}");
        sb.AppendLine($"  pos: ({s.PosTileX}, {s.PosTileY})  layer: {s.Layer}  biome: {s.Biome}  depth: {s.DepthTiles:0}t");
        sb.AppendLine($"  time: {(s.IsDay ? "day" : "night")}  blood_moon: {s.BloodMoon}  rain: {s.Raining}  hardmode: {s.HardMode}");
        sb.AppendLine($"  boss: {(s.BossAlive ? s.BossName : "none")}");
        if (s.AvailableGoals.Count > 0)
            sb.AppendLine("  AVAILABLE GOALS: " + string.Join(", ", s.AvailableGoals));

        if (s.PendingQuestion != null)
            sb.AppendLine($"  pending_question: \"{s.PendingQuestion.Text}\"");

        if (s.Trust.Count > 0)
            sb.AppendLine($"  trust: {string.Join(", ", s.Trust.Select(kv => $"{kv.Key}:{kv.Value:+0;-0;0}"))}");

        if (s.Inventory.Count > 0)
            sb.AppendLine("  inv: " + string.Join(", ", s.Inventory.Take(12).Select(i => $"{i.Name} x{i.Stack}")));
        if (s.Armor.Count > 0)
            sb.AppendLine("  armor: " + string.Join(", ", s.Armor.Select(i => i.Name)));

        if (s.NearbyItems.Count > 0)
            sb.AppendLine("  items: " + string.Join(", ", s.NearbyItems.Take(10).Select(i => $"{i.Name} x{i.Stack} @ {i.DistanceTiles}t")));
        if (s.NearbyEnemies.Count > 0)
            sb.AppendLine("  enemies: " + string.Join(", ", s.NearbyEnemies.OrderBy(e => e.DistanceTiles).Take(8).Select(e =>
                $"{e.Name}(hp {e.Hp}/{e.MaxHp}{(e.IsBoss ? ", BOSS" : "")}) @ {e.DistanceTiles}t")));
        if (s.NearbyChests.Count > 0)
            sb.AppendLine("  chests: " + string.Join(", ", s.NearbyChests.Take(6).Select(c =>
                $"idx={c.Index}@{c.TileX},{c.TileY} ({c.ItemCount} items) @ {c.DistanceTiles}t")));

        if (s.RecentLearned.Count > 0)
        {
            sb.AppendLine("MEMORY:");
            foreach (var l in s.RecentLearned)
                sb.AppendLine($"  \"{l.Question}\" -> \"{l.Answer}\" (w={l.Weight})");
        }

        if (s.RecentDiary.Count > 0)
        {
            sb.AppendLine("RECENT DIARY:");
            foreach (var d in s.RecentDiary.TakeLast(6))
                sb.AppendLine($"  [{d.Kind}] {d.Text}");
        }

        return sb.ToString();
    }

    internal static string BuildUserMessage(WorldSnapshot snap, string speaker, string text, List<ChatMsg>? recentChat = null, string? wikiContext = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(FormatSnapshot(snap));

        if (!string.IsNullOrEmpty(wikiContext))
        {
            sb.AppendLine("WIKI CONTEXT (факты из вики Terraria):");
            sb.AppendLine(wikiContext);
            sb.AppendLine();
        }

        if (recentChat != null && recentChat.Count > 0)
        {
            sb.AppendLine("RECENT CHAT:");
            foreach (var c in recentChat.TakeLast(6))
                sb.AppendLine($"  {c.From}: {c.Text}");
        }

        sb.AppendLine();
        sb.AppendLine($"NEW MESSAGE from {speaker}: \"{text}\"");
        sb.AppendLine("Respond with JSON only.");
        return sb.ToString();
    }

    /// <summary>Задача 5: проактивный промпт (цель завершена/провалилась/простой).</summary>
    internal static string BuildProactiveMessage(WorldSnapshot snap, string eventText)
    {
        var sb = new StringBuilder();
        sb.AppendLine(FormatSnapshot(snap));
        sb.AppendLine();
        sb.AppendLine("PROACTIVE EVENT:");
        sb.AppendLine("  " + eventText);
        sb.AppendLine("Ответь JSON-планом: {\"blocks\":[],\"goal\":{\"fn\":\"...\",\"arg\":\"...\"},\"on_fail\":\"...\"}.");
        sb.AppendLine("Выбери цель из AVAILABLE GOALS или NONE. Respond with JSON only.");
        return sb.ToString();
    }
}