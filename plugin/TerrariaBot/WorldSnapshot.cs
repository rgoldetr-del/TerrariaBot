using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;

namespace FakePlayer;

public class ItemInfo
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public int Stack { get; set; }
    public float DistanceTiles { get; set; }
}

public class EnemyInfo
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public float DistanceTiles { get; set; }
    public bool IsBoss { get; set; }
}

public class ChestInfo
{
    public int Index { get; set; }
    public int TileX { get; set; }
    public int TileY { get; set; }
    public int ItemCount { get; set; }
    public float DistanceTiles { get; set; }
}

public class InvSlot
{
    public int Slot { get; set; }
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public int Stack { get; set; }
    public int Damage { get; set; }
}

public class ChatMsg
{
    public string From { get; set; } = "";
    public string Text { get; set; } = "";
    public long Tick { get; set; }
}

public class WorldSnapshot
{
    // Position / vitals
    public int PosTileX { get; set; }
    public int PosTileY { get; set; }
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public int Mana { get; set; }
    public int MaxMana { get; set; }
    public bool Dead { get; set; }
    public int Defense { get; set; }

    // World
    public bool IsDay { get; set; }
    public bool BloodMoon { get; set; }
    public int MoonPhase { get; set; }
    public bool Raining { get; set; }
    public bool HardMode { get; set; }
    public bool BossAlive { get; set; }
    public string? BossName { get; set; }

    // Depth / biome
    public float DepthTiles { get; set; }     // >0 — вглубь от поверхности
    public string Biome { get; set; } = "forest";
    public string Layer { get; set; } = "surface";

    // Lists
    public List<ItemInfo> NearbyItems { get; set; } = new();
    public List<EnemyInfo> NearbyEnemies { get; set; } = new();
    public List<ChestInfo> NearbyChests { get; set; } = new();
    public List<InvSlot> Inventory { get; set; } = new();
    public List<InvSlot> Armor { get; set; } = new();

    // State
    public string CurrentStage { get; set; } = "none";
    public string CurrentGoal { get; set; } = "";
    public float GoalProgress { get; set; }
    public List<string> AvailableGoals { get; set; } = new();   // задача 5: 3–5 кандидатов для проактивного выбора
    public PendingQuestion? PendingQuestion { get; set; }
    public Dictionary<string, int> Trust { get; set; } = new();

    // Recent context
    public List<LearnedQa> RecentLearned { get; set; } = new();
    public List<ChatMsg> RecentChat { get; set; } = new();
    public List<DiaryEntry> RecentDiary { get; set; } = new();

    internal static WorldSnapshot Collect(DummyPlayer dp, BotState? state, List<ChatMsg>? recentChat = null)
    {
        var plr = dp?.TSPlayer?.TPlayer;
        if (plr == null) return new WorldSnapshot();

        var s = new WorldSnapshot
        {
            PosTileX = (int)(plr.Center.X / 16f),
            PosTileY = (int)(plr.Center.Y / 16f),
            Hp = plr.statLife,
            MaxHp = plr.statLifeMax2,
            Mana = plr.statMana,
            MaxMana = plr.statManaMax2,
            Dead = plr.dead,
            Defense = plr.statDefense,
            IsDay = Main.dayTime,
            BloodMoon = Main.bloodMoon,
            MoonPhase = Main.moonPhase,
            Raining = Main.raining,
            HardMode = Main.hardMode,
        };

        // Boss alive?
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var n = Main.npc[i];
            if (n != null && n.active && n.boss && n.life > 0)
            {
                s.BossAlive = true;
                s.BossName = n.FullName;
                break;
            }
        }

        s.DepthTiles = (float)((plr.position.Y / 16f) - Main.worldSurface);
        s.Layer = LayerOf(plr);
        s.Biome = BiomeOf(plr);

        // Items on ground (Main.item[i] is WorldItem in 1.4.6 — access .type/.stack directly)
        for (int i = 0; i < Main.maxItems; i++)
        {
            var it = Main.item[i];
            if (it == null || !it.active) continue;
            float d = it.Distance(plr.Center) / 16f;
            if (d > 20f) continue;

            string name;
            try
            {
                name = Lang.GetItemNameValue(it.type);
                if (string.IsNullOrEmpty(name)) name = $"item#{it.type}";
            }
            catch { name = $"item#{it.type}"; }

            s.NearbyItems.Add(new ItemInfo
            {
                Name = name,
                Type = it.type,
                Stack = it.stack,
                DistanceTiles = MathF.Round(d, 1),
            });
        }

        // Enemies
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var n = Main.npc[i];
            if (n == null || !n.active || n.friendly || n.townNPC || n.life <= 0) continue;
            float d = n.Distance(plr.Center) / 16f;
            if (d > 50f) continue;
            s.NearbyEnemies.Add(new EnemyInfo
            {
                Name = n.FullName ?? "",
                Type = n.type,
                Hp = n.life,
                MaxHp = n.lifeMax,
                DistanceTiles = MathF.Round(d, 1),
                IsBoss = n.boss,
            });
        }

        // Chests
        for (int i = 0; i < Main.maxChests; i++)
        {
            var c = Main.chest[i];
            if (c == null) continue;
            var cpos = new Vector2(c.x * 16 + 16, c.y * 16 + 16);
            float d = Vector2.Distance(plr.Center, cpos) / 16f;
            if (d > 30f) continue;
            int count = 0;
            if (c.item != null)
                foreach (var ci in c.item)
                    if (ci != null && !ci.IsAir && ci.stack > 0) count++;
            s.NearbyChests.Add(new ChestInfo
            {
                Index = i,
                TileX = c.x,
                TileY = c.y,
                ItemCount = count,
                DistanceTiles = MathF.Round(d, 1),
            });
        }

        // Inventory (hotbar 0..9 + backpack 10..57)
        if (plr.inventory != null)
        {
            for (int i = 0; i < plr.inventory.Length && i < 58; i++)
            {
                var it = plr.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0) continue;
                s.Inventory.Add(new InvSlot
                {
                    Slot = i,
                    Name = SafeItemName(it),
                    Type = it.type,
                    Stack = it.stack,
                    Damage = it.damage,
                });
            }
        }

        // Armor + accessories
        if (plr.armor != null)
        {
            for (int i = 0; i < plr.armor.Length; i++)
            {
                var it = plr.armor[i];
                if (it == null || it.IsAir) continue;
                s.Armor.Add(new InvSlot
                {
                    Slot = PlayerItemSlotID.Armor0 + i,
                    Name = SafeItemName(it),
                    Type = it.type,
                    Stack = it.stack,
                    Damage = 0,
                });
            }
        }

        if (state != null)
        {
            s.CurrentStage = state.CurrentStage;
            s.CurrentGoal = state.CurrentGoal;
            s.GoalProgress = state.GoalProgress;
            s.PendingQuestion = state.PendingQuestion;
            s.Trust = new Dictionary<string, int>(state.Trust);
            s.RecentLearned = state.Learned
                .OrderByDescending(l => l.Weight)
                .ThenByDescending(l => l.SavedAt)
                .Take(5).ToList();
            s.RecentDiary = state.Diary.TakeLast(10).ToList();
        }

        s.AvailableGoals = ComputeAvailableGoals(plr, s);

        if (recentChat != null)
            s.RecentChat = recentChat.TakeLast(10).ToList();

        return s;
    }

    /// <summary>3–5 доступных целей по окружению (ресурсы/враги/направления/стройка).</summary>
    internal static List<string> ComputeAvailableGoals(Player plr, WorldSnapshot s)
    {
        var list = new List<string>();
        int cx = s.PosTileX, cy = s.PosTileY;
        int wood = 0, stone = 0, copper = 0, iron = 0;
        const int rx = 28, ry = 16;
        int x0 = Math.Max(1, cx - rx), x1 = Math.Min(Main.maxTilesX - 2, cx + rx);
        int y0 = Math.Max(1, cy - ry), y1 = Math.Min(Main.maxTilesY - 2, cy + ry);
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                var t = Main.tile[x, y];
                if (t == null || !t.active()) continue;
                int tp = t.type;
                if (tp == TileID.Trees || TileID.Sets.IsATreeTrunk[tp]) wood++;
                else if (tp == TileID.Stone) stone++;
                else if (tp == TileID.Copper) copper++;
                else if (tp == TileID.Iron) iron++;
            }
        }

        bool hasBoss = s.NearbyEnemies.Any(e => e.IsBoss);
        if (hasBoss) list.Add("FIGHT boss");
        else if (s.NearbyEnemies.Count > 0) list.Add("FIGHT nearest");

        int res = 0;
        // Порядок ресурсов зависит от стадии (6b): на меди — сначала медь, на железе — железо.
        string[] order = s.CurrentStage == "copper_age" ? new[] { "copper", "iron", "wood", "stone" }
                       : s.CurrentStage == "iron_age" ? new[] { "iron", "copper", "wood", "stone" }
                       : new[] { "wood", "copper", "iron", "stone" };
        foreach (var name in order)
        {
            if (res >= 2) break;
            int cnt = name switch { "wood" => wood, "copper" => copper, "iron" => iron, _ => stone };
            if (cnt > 0) { list.Add("GATHER " + name); res++; }
        }

        bool hasTorch = s.Inventory.Any(i => i.Type == ItemID.Torch && i.Stack > 0);
        if (hasTorch && list.Count < 4) list.Add("BUILD torch");

        if (list.Count < 5) list.Add("EXPLORE east");
        if (list.Count < 5) list.Add("EXPLORE west");
        if (list.Count < 5) list.Add(s.Layer is "cavern" or "underground" ? "EXPLORE cave" : "EXPLORE cave");

        return list.Take(5).ToList();
    }

    private static string SafeItemName(Item it)
    {
        try
        {
            if (!string.IsNullOrEmpty(it.Name)) return it.Name;
            return Lang.GetItemNameValue(it.type) ?? $"item#{it.type}";
        }
        catch { return $"item#{it.type}"; }
    }

    private static string LayerOf(Player plr)
    {
        if (plr.ZoneUnderworldHeight) return "underworld";
        if (plr.ZoneSkyHeight) return "sky";
        double ty = plr.position.Y / 16.0;
        if (ty > Main.rockLayer) return "cavern";
        if (ty > Main.worldSurface) return "underground";
        return "surface";
    }

    private static string BiomeOf(Player plr)
    {
        if (plr.ZoneShimmer) return "shimmer";
        if (plr.ZoneJungle) return "jungle";
        if (plr.ZoneDungeon) return "dungeon";
        if (plr.ZoneCorrupt) return "corruption";
        if (plr.ZoneCrimson) return "crimson";
        if (plr.ZoneHallow) return "hallow";
        if (plr.ZoneGlowshroom) return "mushroom";
        if (plr.ZoneSnow) return "snow";
        if (plr.ZoneDesert) return "desert";
        if (plr.ZoneBeach) return "beach";
        if (plr.ZoneHive) return "hive";
        if (plr.ZoneLihzhardTemple) return "temple";
        if (plr.ZoneGraveyard) return "graveyard";
        if (plr.ZoneRockLayerHeight) return "cave";
        return "forest";
    }
}