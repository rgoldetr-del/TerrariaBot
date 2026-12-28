extern alias TrAlias;
using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using TShockAPI;
using TrAlias.TrProtocol.NetPackets;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
// give.
/// Всё через серверные операции + SyncEquipment, без клиентской физики подбора.
/// Примечание.
internal static class ItemHandler
{
    internal static string Run(DummyPlayer dp, TSPlayer? speaker, string arg)
    {
        var parts = (arg ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "empty-arg";
        var sub = parts[0].ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1].Trim() : "";

        return sub switch
        {
            "pickup" => Pickup(dp, rest),
            "drop"   => Drop(dp, rest),
            "wear"   => Wear(dp, rest),
            "give"   => Give(dp, speaker, rest),
            _        => $"unknown-sub:{sub}",
        };
    }

    private static bool NameMatch(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return a.Contains(b, StringComparison.OrdinalIgnoreCase) ||
               b.Contains(a, StringComparison.OrdinalIgnoreCase);
    }

    private static int FindFreeInventorySlot(Player plr)
    {
        for (int i = 0; i < 58; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack == 0) return i;
        }
        return -1;
    }

    private static int FindInventorySlotByName(Player plr, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        for (int i = 0; i < 58; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir) continue;
            string nm = Lang.GetItemNameValue(it.type) ?? "";
            if (NameMatch(nm, name)) return i;
        }
        return -1;
    }

    /// <summary>Подобрать все активные предметы в радиусе (в тайлах). onlyType=0 — любые. Возвращает число подобранных стеков.</summary>
    internal static int PickupNearby(DummyPlayer dp, float radiusTiles, int onlyType = 0)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return 0;
        int taken = 0;
        for (int i = 0; i < Main.maxItems; i++)
        {
            var it = Main.item[i];
            if (it == null || !it.active) continue;
            if (onlyType > 0 && it.type != onlyType) continue;
            if (it.Distance(plr.Center) / 16f > radiusTiles) continue;

            int free = FindFreeInventorySlot(plr);
            if (free < 0) break;

            int type = it.type;
            int stack = it.stack;
            byte prefix = it.prefix;

            it.TurnToAirAndSync();
            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)free,
                Stack = (short)stack,
                Prefix = (byte)prefix,
                ItemType = (short)type,
            });
            plr.inventory[free].SetDefaults(type);
            plr.inventory[free].stack = stack;
            plr.inventory[free].prefix = prefix;

            BotMemory.AddDiary(dp.TSPlayer!.Name, "pickup", $"auto-picked {Lang.GetItemNameValue(type)} x{stack}");
            Plugin.Log($"[item] pickup-nearby type={type} x{stack} slot={free} r={radiusTiles}t");
            taken++;
        }
        return taken;
    }

    internal static int CountInInventory(Player plr, int type)
    {
        if (plr.inventory == null || type <= 0) return 0;
        int n = 0;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.type != type) continue;
            n += it.stack;
        }
        return n;
    }

    private static string Pickup(DummyPlayer dp, string name)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(name)) return "bad-arg";

        bool all = string.Equals(name, "all", StringComparison.OrdinalIgnoreCase);
        int taken = 0;

        for (int i = 0; i < Main.maxItems; i++)
        {
            var it = Main.item[i];
            if (it == null || !it.active) continue;
            float d = it.Distance(plr.Center) / 16f;
            if (d > 30f) continue;

            string nm = Lang.GetItemNameValue(it.type) ?? "";
            if (!all && !NameMatch(nm, name)) continue;

            int free = FindFreeInventorySlot(plr);
            if (free < 0) return taken > 0 ? "ok-partial" : "inventory-full";

            int type = it.type;
            int stack = it.stack;
            byte prefix = it.prefix;

            // убрать с земли: WorldItem в 1.4.6 (свой active read-only) — штатный TurnToAirAndSync
            it.TurnToAirAndSync();

            // положить в инвентарь через SyncEquipment
            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)free,
                Stack = (short)stack,
                Prefix = (byte)prefix,
                ItemType = (short)type,
            });

            // синхронизировать серверную копию инвентаря
            plr.inventory[free].SetDefaults(type);
            plr.inventory[free].stack = stack;
            plr.inventory[free].prefix = prefix;

            BotMemory.AddDiary(dp.TSPlayer!.Name, "pickup", $"picked {nm} x{stack}");
            taken++;
            if (!all) break;
        }

        if (taken == 0)
        {
            int active = 0, near = 0;
            string names = "";
            for (int i = 0; i < Main.maxItems; i++)
            {
                var it = Main.item[i];
                if (it == null || !it.active) continue;
                active++;
                float d = it.Distance(plr.Center) / 16f;
                if (d <= 30f)
                {
                    near++;
                    if (near <= 4) names += $" [{i}]type={it.type}x{it.stack}@{d:0.0}t '{Lang.GetItemNameValue(it.type)}'";
                }
                else if (active <= 8)
                {
                    names += $" (far[{i}]type={it.type}x{it.stack}@{d:0.0}t center={it.Center})";
                }
            }
            Plugin.Log($"[item] pickup '{name}' not-found: plrCenter={plr.Center} active={active} near={near}{names}");
            return "not-found";
        }
        Plugin.Log($"[item] pickup '{name}' taken={taken}");
        return "ok";
    }

    private static string Drop(DummyPlayer dp, string name)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(name)) return "bad-arg";

        int slot = FindInventorySlotByName(plr, name);
        if (slot < 0) return "not-found";

        var it = plr.inventory[slot];
        int type = it.type;
        int stack = it.stack;
        byte prefix = it.prefix;

        int idx = Item.NewItem(new EntitySource_DebugCommand(), plr.Center, type, stack);
        var w = (idx >= 0 && idx < Main.maxItems) ? Main.item[idx] : null;
        if (w == null || !w.active)
        {
            Plugin.Log($"[item] drop '{name}' type={type} x{stack} failed: no world item slot");
            return "drop-failed";
        }

        w.prefix = prefix;
        w.velocity = new Vector2(plr.direction * 2, -2);
        TSPlayer.All.SendData(PacketTypes.ItemDrop, "", idx);
        Plugin.Log($"[item] drop '{name}' type={type} x{stack} idx={idx} active={w.active}");

        // Списываем предмет только после подтверждения активного WorldItem.
        plr.inventory[slot].TurnToAir();
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = 0,
            Prefix = 0,
            ItemType = 0,
        });

        string nm = Lang.GetItemNameValue(type) ?? name;
        BotMemory.AddDiary(dp.TSPlayer!.Name, "drop", $"dropped {nm} x{stack}");
        return "ok";
    }

    private static string Wear(DummyPlayer dp, string name)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(name)) return "bad-arg";

        int slot = FindInventorySlotByName(plr, name);
        if (slot < 0) return "not-found";

        var it = plr.inventory[slot];
        int targetSlot = -1;

        try
        {
            var cs = ContentSamples.ItemsByType[it.type];
            if (cs.headSlot >= 0) targetSlot = PlayerItemSlotID.Armor0;          // Примечание.
            else if (cs.bodySlot >= 0) targetSlot = PlayerItemSlotID.Armor0 + 1; // Примечание.
            else if (cs.legSlot >= 0) targetSlot = PlayerItemSlotID.Armor0 + 2;  // Примечание.
            else if (cs.accessory)
            {
                for (int i = 0; i < 5; i++)
                {
                    int accSlot = PlayerItemSlotID.Armor0 + 3 + i; // Примечание.
                    var cur = plr.armor[3 + i];
                    if (cur == null || cur.IsAir) { targetSlot = accSlot; break; }
                }
            }
        }
        catch { }

        if (targetSlot < 0) return "not-armor";

        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)targetSlot,
            Stack = (short)it.stack,
            Prefix = (byte)it.prefix,
            ItemType = (short)it.type,
        });

        plr.inventory[slot].TurnToAir();
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = 0,
            Prefix = 0,
            ItemType = 0,
        });

        BotMemory.AddDiary(dp.TSPlayer!.Name, "wear", $"wore {Lang.GetItemNameValue(it.type)}");
        return "ok";
    }

    private static string Give(DummyPlayer dp, TSPlayer? speaker, string rest)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";

        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return "bad-arg";

        string target = parts[^1];
        string name = string.Join(" ", parts.Take(parts.Length - 1));

        TSPlayer? targetPlayer = null;
        if (string.Equals(target, "me", StringComparison.OrdinalIgnoreCase))
            targetPlayer = speaker;
        else
        {
            foreach (var p in TShock.Players)
                if (p != null && p.Active && string.Equals(p.Name, target, StringComparison.OrdinalIgnoreCase))
                { targetPlayer = p; break; }
        }
        if (targetPlayer?.TPlayer == null) return "player-not-found";

        int slot = FindInventorySlotByName(plr, name);
        if (slot < 0) return "item-not-found";

        var it = plr.inventory[slot];
        int type = it.type;
        int stack = it.stack;
        byte prefix = it.prefix;

        int idx = Item.NewItem(new EntitySource_DebugCommand(), targetPlayer.TPlayer.Center, type, stack);
        var worldItem = (idx >= 0 && idx < Main.maxItems) ? Main.item[idx] : null;
        if (worldItem == null || !worldItem.active)
        {
            Plugin.Log($"[item] give type={type} x{stack} to='{targetPlayer.Name}' failed: no world item slot");
            return "give-failed";
        }

        worldItem.prefix = prefix;
        worldItem.velocity = new Vector2(0, -2);
        TSPlayer.All.SendData(PacketTypes.ItemDrop, "", idx);

        // Не удаляем исходный стек, пока сервер не создал предмет у получателя.
        plr.inventory[slot].TurnToAir();
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = 0,
            Prefix = 0,
            ItemType = 0,
        });

        BotMemory.AddDiary(dp.TSPlayer!.Name, "give", $"gave {Lang.GetItemNameValue(type)} to {targetPlayer.Name}");
        return "ok";
    }
}