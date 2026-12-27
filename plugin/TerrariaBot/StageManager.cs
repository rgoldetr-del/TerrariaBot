using System;
using System.Linq;
using Terraria;
using Terraria.ID;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Задача 6b: стадии развития бота (п.17 ТЗ). Детерминированно вычисляются по инвентарю/миру:
/// wood_age (стартовый набор: медная кирка 35) → copper_age (есть медь/олово или кирка ≥35)
/// → iron_age (кирка ≥40 или железо/свинец/серебро/золото) → hardmode.
/// Стадия хранится в BotState.CurrentStage и влияет на порядок AVAILABLE GOALS; смена стадии — триггер проактивного вызова.
/// Примечание.
internal static class StageManager
{
    internal static readonly string[] Order = { "wood_age", "copper_age", "iron_age", "hardmode" };

    internal static string StageTitle(string stage) => stage switch
    {
        "wood_age" => "дерево/старт",
        "copper_age" => "медь",
        "iron_age" => "железо",
        "hardmode" => "хардмод",
        _ => stage,
    };

    internal static string Evaluate(Player? plr)
    {
        if (Main.hardMode) return "hardmode";
        if (plr == null) return "wood_age";

        int bestPick = 0, bestAxe = 0, bestHammer = 0;
        int copper = 0, ironPlus = 0;
        if (plr.inventory != null)
        {
            for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
            {
                var it = plr.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0) continue;
                if (it.pick > bestPick) bestPick = it.pick;
                if (it.axe > bestAxe) bestAxe = it.axe;
                if (it.hammer > bestHammer) bestHammer = it.hammer;
                switch (it.type)
                {
                    case ItemID.CopperOre:
                    case ItemID.TinOre:
                        copper += it.stack;
                        break;
                    case ItemID.IronOre:
                    case ItemID.LeadOre:
                    case ItemID.SilverOre:
                    case ItemID.TungstenOre:
                    case ItemID.GoldOre:
                    case ItemID.PlatinumOre:
                        ironPlus += it.stack;
                        break;
                }
            }
        }

        if (bestPick >= 40 || ironPlus > 0) return "iron_age";
        if (bestPick >= 35 || copper > 0) return "copper_age";
        return "wood_age";
    }

    /// <summary>Пересчитать стадию; true — если изменилась (current уже обновлён).</summary>
    internal static bool UpdateState(BotState state, Player? plr)
    {
        string st = Evaluate(plr);
        string old = state.CurrentStage;
        if (old == st) return false;
        state.CurrentStage = st;
        Plugin.Log($"[stage] {plr?.name ?? "bot"}: {old} -> {st}");
        return true;
    }
}
