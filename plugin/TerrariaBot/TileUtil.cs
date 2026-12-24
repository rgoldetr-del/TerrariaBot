using Terraria;
using Terraria.ID;

namespace FakePlayer;

/// <summary>Мелкие общие предикаты по тайлам (задача 2/3).</summary>
internal static class TileUtil
{
    /// <summary>Платформа/стол/верстак: tileSolidTop (можно стоять, не блокирует тело).</summary>
    internal static bool IsPlatformLike(ITile? t) => t != null && t.active() && Main.tileSolidTop[t.type];

    internal static bool IsClosedDoor(ITile? t) =>
        t != null && t.active() && TileID.Sets.ForAdvancedCollision.ClosedDoors[t.type];

    internal static bool IsRope(ITile? t) => t != null && t.active() && Main.tileRope[t.type];

    internal static bool IsLava(ITile? t) => t != null && t.liquid > 0 && t.liquidType() == 1;
}
