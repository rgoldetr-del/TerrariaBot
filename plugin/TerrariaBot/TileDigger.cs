using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;
using static FakePlayer.TileUtil;

/// Примечание.
/// Копка инструментом (задача 3): не мгновенное удаление тайла, а прогресс по времени
/// (hardness * 60 / power тиков), выбор кирки/топора из инвентаря, дроп предметов
/// через KillTile_GetItemDrops + Item.NewItem.
/// Примечание.
internal static class TileDigger
{
    internal const float MaxStartReachTiles = 5.5f;
    internal const float MaxKeepReachTiles = 7.0f;

    internal static bool Active(DummyPlayer dp) => dp.DigX >= 0;
    internal static bool IsDigging(DummyPlayer dp, int tx, int ty) => dp.DigX == tx && dp.DigY == ty;

    private static bool IsWoodLike(int tileType) =>
        tileType == TileID.Trees || tileType == TileID.PalmTree || tileType == TileID.Cactus ||
        tileType == TileID.Pots || TileID.Sets.IsATreeTrunk[tileType] ||
        tileType == TileID.WoodBlock || tileType == TileID.PalmWood || tileType == TileID.BorealWood ||
        tileType == TileID.RichMahogany || tileType == TileID.Ebonwood || tileType == TileID.Shadewood ||
        tileType == TileID.Pearlwood || tileType == TileID.SpookyWood || tileType == TileID.DynastyWood ||
        tileType == TileID.Bamboo || tileType == TileID.LivingWood || tileType == TileID.LeafBlock;

    /// <summary>Условная «твёрдость» тайла (Terraria-подобная): дерево ~40, грунт ~15, камень/руда ~100.</summary>
    internal static float Hardness(int tileType)
    {
        if (IsWoodLike(tileType)) return 40f;
        if (TileID.Sets.IsATreeTrunk[tileType] || tileType == TileID.Trees) return 60f;
        if (tileType == TileID.Stone || tileType == TileID.Copper || tileType == TileID.Iron ||
            tileType == TileID.Silver || tileType == TileID.Gold || tileType == TileID.Lead ||
            tileType == TileID.Tin || tileType == TileID.Tungsten || tileType == TileID.Platinum ||
            tileType == TileID.Demonite || tileType == TileID.Crimtane || tileType == TileID.Meteorite ||
            tileType == TileID.Obsidian || tileType == TileID.Hellstone || tileType == TileID.Marble ||
            tileType == TileID.Granite) return 100f;
        if (tileType == TileID.Dirt || tileType == TileID.Grass || tileType == TileID.Mud ||
            tileType == TileID.ClayBlock || tileType == TileID.Sand || tileType == TileID.SnowBlock ||
            tileType == TileID.IceBlock || tileType == TileID.Ash || tileType == TileID.Silt ||
            tileType == TileID.Slush || tileType == TileID.JungleGrass || tileType == TileID.MushroomGrass ||
            tileType == TileID.CorruptGrass || tileType == TileID.HallowedGrass)
            return 15f;
        return 60f;
    }

    private static string ItemName(int type)
    {
        try { return Lang.GetItemNameValue(type) ?? $"item#{type}"; }
        catch { return $"item#{type}"; }
    }

    /// <summary>Выбрать лучший инструмент для тайла: топор для дерева, кирка для остального.</summary>
    internal static bool PickTool(Player plr, int tileType, out int slot, out int power, out bool wood, out string kind)
    {
        slot = -1; power = 0; wood = IsWoodLike(tileType);
        kind = wood ? "axe" : "pick";
        if (plr.inventory == null) return false;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            int p = wood ? it.axe : it.pick;
            if (p <= 0) continue;
            if (p > power) { power = p; slot = i; }
        }
        return slot >= 0 && power > 0;
    }

    /// <summary>Начать копку тайла (tx,ty). false — причина в error (no-pick/no-axe/too-far/...).</summary>
    internal static bool Start(DummyPlayer dp, Player plr, int tx, int ty, out string error)
    {
        error = "";
        if (!WorldGen.InWorld(tx, ty, 1)) { error = "out-of-world"; return false; }
        var t = Main.tile[tx, ty];
        if (t == null || !t.active()) { error = "empty"; return false; }
        if (t.liquid > 8 && t.liquidType() == 1) { error = "lava"; return false; }

        var tileCenter = new Vector2(tx * 16 + 8, ty * 16 + 8);
        float distTiles = Vector2.Distance(plr.Center, tileCenter) / 16f;
        if (distTiles > MaxStartReachTiles)
        {
            error = $"too-far:{distTiles:0.0}t";
            Plugin.Log($"[dig] start denied tile=({tx},{ty}) {error}");
            return false;
        }

        if (IsDigging(dp, tx, ty)) return true;
        if (Active(dp)) Cancel(dp, "retarget");

        int oldType = t.type;
        if (!PickTool(plr, oldType, out int slot, out int power, out bool wood, out string kind))
        {
            error = wood ? "no-axe" : "no-pick";
            Plugin.Log($"[dig] {dp.TSPlayer?.Name} {error} for tile=({tx},{ty}) type={oldType}");
            return false;
        }

        float hardness = Hardness(oldType);
        int total = Math.Max(8, (int)MathF.Ceiling(hardness * 60f / power));
        dp.DigX = tx;
        dp.DigY = ty;
        dp.DigPower = power;
        dp.DigToolSlot = slot;
        dp.DigWood = wood;
        dp.DigTotal = total;
        dp.DigRemaining = total;
        dp.DigLastTick = Plugin.Tick;

        string toolName = ItemName(plr.inventory[slot].type);
        Plugin.Log($"[dig] start {dp.TSPlayer?.Name} tile=({tx},{ty}) oldType={oldType} tool='{toolName}' slot={slot} {kind}={power} hardness={hardness:0} total={total}ticks dist={distTiles:0.0}t");
        return true;
    }

    internal static void Cancel(DummyPlayer dp, string reason)
    {
        if (!Active(dp)) return;
        Plugin.Log($"[dig] cancel tile=({dp.DigX},{dp.DigY}) reason={reason} left={dp.DigRemaining:0}/{dp.DigTotal}");
        dp.DigX = -1;
        dp.DigY = -1;
        dp.DigRemaining = 0;
        dp.DigTotal = 0;
    }

    /// <summary>Прогресс копки; вызывается раз в DoWork. При завершении ломает тайл и спавнит дроп.</summary>
    internal static bool Tick(DummyPlayer dp, Player plr)
    {
        if (!Active(dp)) return false;
        int tx = dp.DigX, ty = dp.DigY;
        if (!WorldGen.InWorld(tx, ty, 1))
        {
            Cancel(dp, "out-of-world");
            return false;
        }
        var t = Main.tile[tx, ty];
        if (t == null || !t.active())
        {
            Cancel(dp, "tile-gone");
            return false;
        }
        var tileCenter = new Vector2(tx * 16 + 8, ty * 16 + 8);
        float distTiles = Vector2.Distance(plr.Center, tileCenter) / 16f;
        if (distTiles > MaxKeepReachTiles)
        {
            Cancel(dp, $"moved-too-far:{distTiles:0.0}t");
            return false;
        }

        long now = Plugin.Tick;
        long elapsed = Math.Clamp(now - dp.DigLastTick, 1L, 12L);
        dp.DigLastTick = now;
        dp.DigRemaining -= elapsed;
        if (dp.DigRemaining > 0) return true;

        int oldType = t.type;
        int total = dp.DigTotal;
        // Сброс состояния до BreakTile, чтобы он не зависел от dp.Dig*.
        dp.DigX = -1;
        dp.DigY = -1;
        dp.DigRemaining = 0;
        BreakTile(dp, tx, ty, oldType, total, out int dropCount);
        dp.DigLastDoneX = tx;
        dp.DigLastDoneY = ty;
        dp.DigLastDoneTick = now;
        return true;
    }

    /// <summary>Сломать тайл и заспавнить предметы (KillTile_GetItemDrops + Item.NewItem).</summary>
    internal static bool BreakTile(DummyPlayer dp, int tx, int ty, int oldType, int totalTicks, out int dropCount)
    {
        dropCount = 0;
        if (!WorldGen.InWorld(tx, ty, 1)) return false;
        var t = Main.tile[tx, ty];
        if (t == null || !t.active()) return false;

        int d1 = 0, s1 = 0, d2 = 0, s2 = 0;
        try
        {
            WorldGen.KillTile_GetItemDrops(tx, ty, t, out d1, out s1, out d2, out s2, out _);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[dig] KillTile_GetItemDrops failed ({tx},{ty}) type={oldType}", ex);
        }

        // Деревья: гарантированно даём древесину, даже если таблица дропа вернула только жёлудь/ничего.
        if (oldType == TileID.Trees || TileID.Sets.IsATreeTrunk[oldType])
        {
            if (d1 != ItemID.Wood && d2 != ItemID.Wood)
            {
                if (d1 == 0) { d1 = ItemID.Wood; s1 = 4; }
                else { d2 = ItemID.Wood; s2 = 4; }
            }
        }

        // Фолбэк, если для тайла нет таблицы дропа.
        if (d1 <= 0 && t.type == oldType)
        {
            int fb = oldType switch
            {
                TileID.Trees => ItemID.Wood,
                TileID.Dirt or TileID.Grass => ItemID.DirtBlock,
                TileID.Stone => ItemID.StoneBlock,
                TileID.Copper => ItemID.CopperOre,
                TileID.Iron => ItemID.IronOre,
                TileID.Silver => ItemID.SilverOre,
                TileID.Gold => ItemID.GoldOre,
                TileID.Sand => ItemID.SandBlock,
                TileID.ClayBlock => ItemID.ClayBlock,
                TileID.Mud => ItemID.MudBlock,
                TileID.SnowBlock => ItemID.SnowBlock,
                TileID.IceBlock => ItemID.IceBlock,
                TileID.WoodBlock => ItemID.Wood,
                TileID.Ash => ItemID.AshBlock,
                _ => 0,
            };
            if (fb > 0)
            {
                d1 = fb;
                s1 = oldType == TileID.Trees ? 4 : 1;
            }
        }

        t.active(false);
        t.type = 0;
        t.halfBrick(false);
        t.slope(0);
        WorldGen.SquareTileFrame(tx, ty, true);
        TSPlayer.All.SendTileSquareCentered(tx, ty, 3);

        string drops = "";
        if (d1 > 0 && s1 > 0 && !SpawnDrop(tx, ty, d1, s1)) { /* лог внутри */ }
        if (d1 > 0 && s1 > 0) { drops += $"{ItemName(d1)} x{s1}"; dropCount++; }
        if (d2 > 0 && s2 > 0 && SpawnDrop(tx, ty, d2, s2))
        {
            drops += (drops.Length > 0 ? ", " : "") + $"{ItemName(d2)} x{s2}";
            dropCount++;
        }

        Plugin.Log($"[dig] {dp.TSPlayer?.Name} broke tile=({tx},{ty}) oldType={oldType} ticks={totalTicks} drops=[{drops}]");
        return true;
    }

    private static bool SpawnDrop(int tx, int ty, int type, int stack)
    {
        try
        {
            int idx = Item.NewItem(new EntitySource_DebugCommand(), new Vector2(tx * 16 + 8, ty * 16 + 8), type, stack);
            if (idx < 0 || idx >= Main.maxItems)
            {
                Plugin.Log($"[dig] spawn drop failed type={type} x{stack} idx={idx}");
                return false;
            }
            var w = Main.item[idx];
            if (w != null)
            {
                w.velocity = new Vector2((float)(Main.rand.NextDouble() * 2.0 - 1.0), -1.6f);
                TSPlayer.All.SendData(PacketTypes.ItemDrop, "", idx);
            }
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[dig] SpawnDrop failed type={type} x{stack}", ex);
            return false;
        }
    }

    /// <summary>Быстрая справка для ответа (например, «нет кирки»).</summary>
    internal static string ErrorReply(string error) => error switch
    {
        "no-pick" => "Нет кирки в сумке.",
        "no-axe" => "Нет топора в сумке.",
        "lava" => "Там лава — не полезу.",
        "empty" => "Там уже пусто.",
        "out-of-world" => "Это вне мира.",
        _ => error.StartsWith("too-far") ? "Слишком далеко — не достану." : $"Не могу копать ({error}).",
    };
}
