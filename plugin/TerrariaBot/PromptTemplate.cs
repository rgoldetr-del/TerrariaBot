using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FakePlayer;

/// <summary>
/// Сборка промпта для LLM: system prompt + few-shot + компактный снапшот + новое сообщение.
/// </summary>
internal static class PromptTemplate
{
    internal static string SystemPrompt => """
Ты — диспетчер действий игрового бота в Terraria (1.4.6.2, TShock).
Ты выбираешь ОДНО действие из списка ниже. Бот выполнит его сам.

Отвечай ТОЛЬКО JSON: {"fn":"ID","arg":"..."}. Ничего больше.

ДЕЙСТВИЯ:
- FOLLOW: идти за игроком. arg: имя игрока, "me" (тот, кто говорит) или пусто = тот, кто говорит.
- STOP: остановиться. arg пустой.
- JUMP: прыгнуть. arg пустой.
- STATUS: сообщить координаты и HP. arg пустой.
- SAY: сказать в чат. arg: "free:<текст>" (например, {"fn":"SAY","arg":"free:привет"}) или просто <текст>. Готовые фразы: "phrase:<cat>:<idx>", где cat — ТОЛЬКО из списка: need_help, found_ore, ask_biome, defer, stage_report, greet, dont_know, ok.
- DIG: сломать один блок. arg: "down" (под собой), "front" (перед собой) или "x,y" (координаты тайла).
- GATHER: добыть ресурс. arg: wood | stone | copper | iron | gold | <название>.
- FIGHT: атаковать. arg: nearest | boss | <имя NPC>.
- EXPLORE: исследовать. arg: cave | east | west | north | south | jungle | desert | snow | ocean | dungeon | corruption | crimson | underworld | sky.
- CRAFT: скрафтить. arg: <название предмета>.
- CHECK: посмотреть. arg: chests | ground | nearby | inventory.
- REST: отступить / полечиться. arg: retreat | heal | afk.
- REMEMBER: запомнить текущее место. arg: <имя_места>.
- ITEM: действие с предметом. arg: "pickup <name|all>" | "drop <name>" | "wear <name>" | "give <name> <player|me>".
- NONE: ничего не делать (если непонятно, болтовня, или действие невозможно).

ПРАВИЛА:
- Явная команда игрока («скажи …», «копай …», «прыгни», «стой», «иди за мной») — выполняй сразу.
- Если игрок говорит «скажи X» или «напиши X» — используй SAY с arg="free:X" (НЕ phrase:).
- Если действие невозможно — верни NONE.
- Не спрашивай, если и так понятно: «иди сюда» -> FOLLOW.

ПРИМЕРЫ:
«иди за мной» -> {"fn":"FOLLOW","arg":"me"}
«стой» -> {"fn":"STOP","arg":""}
«прыгни» -> {"fn":"JUMP","arg":""}
«где ты?» -> {"fn":"STATUS","arg":""}
«скажи привет» -> {"fn":"SAY","arg":"free:привет"}
«копай вниз» -> {"fn":"DIG","arg":"down"}
«добудь дерево» -> {"fn":"GATHER","arg":"wood"}
«убей слизня» -> {"fn":"FIGHT","arg":"Blue Slime"}
«иди в пещеру» -> {"fn":"EXPLORE","arg":"cave"}
«сделай факел» -> {"fn":"CRAFT","arg":"Torch"}
«что в сундуках?» -> {"fn":"CHECK","arg":"chests"}
«отступи» -> {"fn":"REST","arg":"retreat"}
«запомни это место как дом» -> {"fn":"REMEMBER","arg":"home"}
«подбери медь» -> {"fn":"ITEM","arg":"pickup медь"}
«выбрось меч» -> {"fn":"ITEM","arg":"drop меч"}
«надень броню» -> {"fn":"ITEM","arg":"wear броня"}
«отдай меч мне» -> {"fn":"ITEM","arg":"give меч me"}
«как дела?» -> {"fn":"NONE","arg":""}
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

        if (s.PendingQuestion != null)
            sb.AppendLine($"  pending_question: \"{s.PendingQuestion.Text}\"");

        if (s.Trust.Count > 0)
            sb.AppendLine($"  trust: {string.Join(", ", s.Trust.Select(kv => $"{kv.Key}:{kv.Value:+0;-0;0}"))}");

        if (s.Inventory.Count > 0)
            sb.AppendLine("  inv: " + string.Join(", ", s.Inventory.Select(i => $"{i.Name} x{i.Stack}")));
        if (s.Armor.Count > 0)
            sb.AppendLine("  armor: " + string.Join(", ", s.Armor.Select(i => i.Name)));

        if (s.NearbyItems.Count > 0)
            sb.AppendLine("  items: " + string.Join(", ", s.NearbyItems.Select(i => $"{i.Name} x{i.Stack} @ {i.DistanceTiles}t")));
        if (s.NearbyEnemies.Count > 0)
            sb.AppendLine("  enemies: " + string.Join(", ", s.NearbyEnemies.Select(e =>
                $"{e.Name}(hp {e.Hp}/{e.MaxHp}{(e.IsBoss ? ", BOSS" : "")}) @ {e.DistanceTiles}t")));
        if (s.NearbyChests.Count > 0)
            sb.AppendLine("  chests: " + string.Join(", ", s.NearbyChests.Select(c =>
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

    internal static string BuildUserMessage(WorldSnapshot snap, string speaker, string text, List<ChatMsg>? recentChat = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(FormatSnapshot(snap));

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
}