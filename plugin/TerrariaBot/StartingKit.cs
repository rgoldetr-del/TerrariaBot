extern alias TrAlias;
using Terraria;
using Terraria.ID;
using TShockAPI;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;

namespace FakePlayer;

/// <summary>
/// Стартовый набор бота (п.2 ТЗ): медный короткий меч (кинжал), медная кирка, медный топор
/// в слотах 0..2 и больше ничего. Защита/HP не трогаются — работают как у обычного игрока.
/// </summary>
internal static class StartingKit
{
    // Copper Shortsword, Copper Pickaxe, Copper Axe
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
        int lastSlot = PlayerItemSlotID.MiscDye0 + 5; // 98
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
        DummyWork.SetNoPick(dp);   // глушим серверный авто-подбор; ITEM pickup работает напрямую
        dp.WeaponSlot = 0; // короткий меч в слоте 0

        string name = dp.TSPlayer?.Name ?? "bot";
        BotMemory.AddDiary(name, "kit", "starting kit: copper shortsword, pickaxe, axe");
        BotMemory.Save(name);
        Plugin.Log($"[kit] {name} starting kit applied: copper shortsword/pickaxe/axe slots=0..2");
    }
}
