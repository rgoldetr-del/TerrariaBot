extern alias TrAlias;
using System;
using Terraria;
using TShockAPI;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;

namespace FakePlayer;

/// Примечание.
/// Общие операции с инвентарём серверного фейк-игрока:
/// выдача предметов, поиск слота, списание одного предмета.
/// Синхронизация клиентов — packet SyncEquipment (как в ApplyRole).
/// Примечание.
internal static class InventoryUtil
{
    internal static void SyncSlot(DummyPlayer dp, int slot, int type, int stack, byte prefix = 0)
    {
        dp.SendPacket(new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = (short)stack,
            Prefix = prefix,
            ItemType = (short)type,
        });
    }

    internal static int FindFreeSlot(Player plr)
    {
        if (plr.inventory == null) return -1;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) return i;
        }
        return -1;
    }

    internal static int FindSlotByName(Player plr, string name)
    {
        if (plr.inventory == null || string.IsNullOrWhiteSpace(name)) return -1;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir) continue;
            string nm = "";
            try { nm = Lang.GetItemNameValue(it.type) ?? ""; } catch { }
            if (nm.Length == 0) continue;
            if (nm.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                nm.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                name.Contains(nm, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>Добавить предмет(ы) в инвентарь. Складывает в существующий стек, затем в свободный слот.</summary>
    internal static bool AddItem(DummyPlayer dp, Player plr, int type, int stack, byte prefix = 0)
    {
        if (type <= 0 || stack <= 0) return true;
        if (plr.inventory == null) return false;

        for (int i = 0; i < 58 && i < plr.inventory.Length && stack > 0; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.type != type) continue;
            int max = Math.Max(1, it.maxStack);
            if (it.stack >= max) continue;
            int add = Math.Min(max - it.stack, stack);
            it.stack += add;
            SyncSlot(dp, i, it.type, it.stack, it.prefix);
            stack -= add;
        }
        if (stack <= 0) return true;

        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it != null && !it.IsAir && it.stack > 0) continue;
            var slot = plr.inventory[i] ?? new Item();
            slot.SetDefaults(type);
            slot.stack = stack;
            slot.prefix = prefix;
            plr.inventory[i] = slot;
            SyncSlot(dp, i, type, stack, prefix);
            return true;
        }
        return false;
    }

    /// <summary>Списать count предметов указанного типа. true — хватило.</summary>
    internal static bool Consume(DummyPlayer dp, Player plr, int type, int count)
    {
        if (plr.inventory == null) return false;
        int have = 0;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.type != type) continue;
            have += it.stack;
            if (have >= count) break;
        }
        if (have < count) return false;

        for (int i = 0; i < 58 && i < plr.inventory.Length && count > 0; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.type != type) continue;
            int take = Math.Min(it.stack, count);
            int remaining = it.stack - take;
            if (remaining <= 0)
            {
                it.TurnToAir();
                SyncSlot(dp, i, 0, 0, 0);
            }
            else
            {
                it.stack = remaining;
                SyncSlot(dp, i, it.type, remaining, it.prefix);
            }
            count -= take;
        }
        return true;
    }

    /// <summary>Списать 1 предмет из слота (например, зелье).</summary>
    internal static bool ConsumeOne(DummyPlayer dp, Player plr, int slot)
    {
        if (plr.inventory == null || slot < 0 || slot >= 58 || slot >= plr.inventory.Length) return false;
        var it = plr.inventory[slot];
        if (it == null || it.IsAir || it.stack <= 0) return false;
        if (it.stack > 1)
        {
            it.stack--;
            SyncSlot(dp, slot, it.type, it.stack, it.prefix);
        }
        else
        {
            it.TurnToAir();
            SyncSlot(dp, slot, 0, 0, 0);
        }
        return true;
    }
}
