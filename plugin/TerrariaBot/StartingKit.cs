extern alias TrAlias;
using Terraria;
using Terraria.ID;
using TShockAPI;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;

namespace FakePlayer;

/// Примечание.
/// Стартовый набор бота (п.2 ТЗ): медный короткий меч (кинжал), медная кирка, медный топор
/// в слотах 0..2 и больше ничего. Защита/HP не трогаются — работают как у обычного игрока.
/// Примечание.
internal static class StartingKit
{
    // Примечание.
    internal static readonly int[] Types =
    {
        ItemID.CopperShortsword,
        ItemID.CopperPickaxe,
        ItemID.CopperAxe,
    };

    internal static void Apply(DummyPlayer dp)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return;

        // Очистить всё, что могло остаться от прошлой сессии/SSC (инвентарь, броня, аксессуары, красители).
        int lastSlot = PlayerItemSlotID.MiscDye0 + 5; // Примечание.
        for (int slot = 0; slot <= lastSlot; slot++)
        {
            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)slot,
                Stack = 0,
                Prefix = 0,
                ItemType = 0,
            });
        }

        for (int i = 0; i < Types.Length; i++)
        {
            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)i,
                Stack = 1,
                Prefix = 0,
                ItemType = (short)Types[i],
            });
        }
        dp.WeaponSlot = 0; // короткий меч в слоте 0

        // Подтверждаем именно серверный inventory после SyncEquipment, а не факт отправки пакета.
        bool verified = plr.inventory != null;
        if (verified)
        {
            for (int i = 0; i < Types.Length; i++)
            {
                var item = plr.inventory[i];
                if (item == null || item.type != Types[i] || item.stack != 1)
                {
                    verified = false;
                    Plugin.LogError($"[kit] {dp.TSPlayer?.Name}: server inventory mismatch at slot={i}; expected item={Types[i]}x1, actual={item?.type ?? 0}x{item?.stack ?? 0}");
                    break;
                }
            }
        }

        if (!verified)
        {
            Plugin.LogError($"[kit] {dp.TSPlayer?.Name}: starter kit was sent but server inventory verification failed");
            return;
        }

        string name = dp.TSPlayer?.Name ?? "bot";
        BotMemory.AddDiary(name, "kit", "verified starter kit: copper shortsword, pickaxe, axe");
        BotMemory.Save(name);
        Plugin.Log($"[kit] {name} starting kit verified in server inventory: copper shortsword/pickaxe/axe slots=0..2");
    }
}
