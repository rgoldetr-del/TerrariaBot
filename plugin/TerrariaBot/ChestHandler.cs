extern alias TrAlias;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using TrAlias.TrProtocol.NetPackets;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// <summary>
/// Обработка CHEST-действий (п.13 ТЗ): list / search / take / store.
/// Бот работает с Main.chest[] напрямую (in-process fake player),
/// синхронизация клиентов — PacketTypes.ChestItem, инвентарь — SyncEquipment.
/// Если сундук дальше 4 тайлов — телепорт (до шага 5 с pathfinding).
/// </summary>
internal static class ChestHandler
{
    private const float UseRangeTiles = 4f;
    private const float SearchRangeTiles = 30f;

    internal static string Run(DummyPlayer dp, string arg)
    {
        var parts = (arg ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "empty-arg";
        var sub = parts[0].ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1].Trim() : "";

        return sub switch
        {
            "list"   => List(dp),
            "search" => Search(dp, rest),
            "take"   => Search(dp, rest),  // take = то же, что search (найти и взять)
            "store"  => Store(dp, rest),
            _        => $"unknown-sub:{sub}",
        };
    }

    private static void Reply(DummyPlayer dp, string text) => BotBridge.Reply(dp, text);

    private static bool NameMatch(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return a.Contains(b, StringComparison.OrdinalIgnoreCase) ||
               b.Contains(a, StringComparison.OrdinalIgnoreCase);
    }

    private static int FindFreeInvSlot(Player plr)
    {
        for (int i = 0; i < 58; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack == 0) return i;
        }
        return -1;
    }

    private static int FindInvSlotByName(Player plr, string name)
    {
        for (int i = 0; i < 58; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir) continue;
            var nm = Lang.GetItemNameValue(it.type) ?? "";
            if (NameMatch(nm, name)) return i;
        }
        return -1;
    }

    private static float DistanceTiles(Player plr, Chest c)
    {
        var cpos = new Vector2(c.x * 16 + 16, c.y * 16 + 16);
        return Vector2.Distance(plr.Center, cpos) / 16f;
    }

    private static bool ApproachChest(DummyPlayer dp, int chestIndex)
    {
        var plr = dp.TSPlayer?.TPlayer;
        var c = Main.chest[chestIndex];
        if (plr == null || c == null) return false;

        float d = DistanceTiles(plr, c);
        if (d <= UseRangeTiles) return true;

        Reply(dp, $"Сундук #{chestIndex} слишком далеко ({d:0.0} тайлов), подойди ближе.");
        Plugin.Log($"[chest] too far: #{chestIndex} dist={d:0.0}t (teleport removed)");
        return false;
    }

    // ===== list =====
    private static string List(DummyPlayer dp)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";

        var found = new List<(int idx, float dist, string summary)>();
        for (int i = 0; i < Main.maxChests; i++)
        {
            var c = Main.chest[i];
            if (c?.item == null) continue;
            float d = DistanceTiles(plr, c);
            if (d > SearchRangeTiles) continue;

            var items = new List<string>();
            foreach (var ci in c.item)
            {
                if (ci == null || ci.IsAir || ci.stack <= 0) continue;
                var nm = Lang.GetItemNameValue(ci.type) ?? $"#{ci.type}";
                items.Add($"{nm} x{ci.stack}");
            }
            string summary = items.Count == 0 ? "пусто" : string.Join(", ", items.Take(5));
            found.Add((i, d, summary));
        }

        if (found.Count == 0)
        {
            Reply(dp, "Сундуков рядом не вижу.");
            return "no-chests";
        }

        var sb = new StringBuilder("Вижу: ");
        sb.Append(string.Join("; ", found.Take(5).Select(x => $"#{x.idx}({x.dist:0}t): {x.summary}")));
        Reply(dp, sb.ToString());
        return $"ok-list:{found.Count}";
    }

    // ===== search / take =====
    private static string Search(DummyPlayer dp, string name)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(name)) return "bad-arg";

        int foundChest = -1, foundSlot = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Main.maxChests; i++)
        {
            var c = Main.chest[i];
            if (c?.item == null) continue;
            float d = DistanceTiles(plr, c);
            if (d > SearchRangeTiles) continue;

            for (int j = 0; j < c.item.Length; j++)
            {
                var ci = c.item[j];
                if (ci == null || ci.IsAir || ci.stack <= 0) continue;
                var nm = Lang.GetItemNameValue(ci.type) ?? "";
                if (NameMatch(nm, name) && d < bestDist)
                {
                    foundChest = i;
                    foundSlot = j;
                    bestDist = d;
                }
            }
        }

        if (foundChest < 0)
        {
            Reply(dp, $"Не нашёл {name} в сундуках рядом.");
            return "not-found";
        }

        if (!ApproachChest(dp, foundChest)) return "cannot-reach";

        var c2 = Main.chest[foundChest];
        if (c2?.item == null || foundSlot >= c2.item.Length) return "bad-slot";
        var ci2 = c2.item[foundSlot];
        if (ci2 == null || ci2.IsAir || ci2.stack <= 0) return "empty-slot";

        int type = ci2.type;
        int stack = ci2.stack;
        byte prefix = (byte)ci2.prefix;
        string nm2 = Lang.GetItemNameValue(type) ?? name;

        int freeInv = FindFreeInvSlot(plr);
        if (freeInv < 0) { Reply(dp, "Инвентарь полон."); return "inventory-full"; }

        // chest -> inventory
        c2.item[foundSlot].TurnToAir();
        TSPlayer.All.SendData(PacketTypes.ChestItem, "", foundChest, foundSlot, 0, 0, 0);

        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)freeInv,
            Stack = (short)stack,
            Prefix = prefix,
            ItemType = (short)type,
        });
        plr.inventory[freeInv].SetDefaults(type);
        plr.inventory[freeInv].stack = stack;
        plr.inventory[freeInv].prefix = prefix;

        BotMemory.AddDiary(dp.TSPlayer!.Name, "chest", $"took {nm2} x{stack} from #{foundChest}");
        Plugin.Log($"[chest] took {nm2} x{stack} from chest #{foundChest} slot {foundSlot}");
        Reply(dp, $"Взял {nm2} x{stack} из сундука #{foundChest}.");
        return "ok";
    }

    // ===== store =====
    private static string Store(DummyPlayer dp, string name)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(name)) return "bad-arg";

        int invSlot = FindInvSlotByName(plr, name);
        if (invSlot < 0)
        {
            Reply(dp, $"В сумке нет {name}.");
            return "not-in-inventory";
        }

        int chestIdx = -1, chestSlot = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Main.maxChests; i++)
        {
            var c = Main.chest[i];
            if (c?.item == null) continue;
            float d = DistanceTiles(plr, c);
            if (d > SearchRangeTiles) continue;

            for (int j = 0; j < c.item.Length; j++)
            {
                var ci = c.item[j];
                if (ci == null || ci.IsAir || ci.stack <= 0)
                {
                    if (d < bestDist) { chestIdx = i; chestSlot = j; bestDist = d; }
                    break;
                }
            }
        }

        if (chestIdx < 0)
        {
            Reply(dp, "Все сундуки рядом полны.");
            return "no-free-slot";
        }

        if (!ApproachChest(dp, chestIdx)) return "cannot-reach";

        var it = plr.inventory[invSlot];
        int type = it.type;
        int stack = it.stack;
        byte prefix = (byte)it.prefix;
        string nm = Lang.GetItemNameValue(type) ?? name;

        var c2 = Main.chest[chestIdx];
        if (c2?.item == null || chestSlot >= c2.item.Length) return "bad-slot";
        c2.item[chestSlot].SetDefaults(type);
        c2.item[chestSlot].stack = stack;
        c2.item[chestSlot].prefix = prefix;
        TSPlayer.All.SendData(PacketTypes.ChestItem, "", chestIdx, chestSlot, type, stack, prefix);

        plr.inventory[invSlot].TurnToAir();
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)invSlot,
            Stack = 0,
            Prefix = 0,
            ItemType = 0,
        });

        BotMemory.AddDiary(dp.TSPlayer!.Name, "chest", $"stored {nm} x{stack} into #{chestIdx}");
        Plugin.Log($"[chest] stored {nm} x{stack} into chest #{chestIdx} slot {chestSlot}");
        Reply(dp, $"Положил {nm} в сундук #{chestIdx}.");
        return "ok";
    }
}