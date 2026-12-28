extern alias TrAlias;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Terraria;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;

namespace FakePlayer;

/// Примечание.
/// Крафтинг (п.11 ТЗ): находит рецепт в Main.recipe[] по имени,
/// проверяет ингредиенты в plr.inventory и станции в plr.adjTile[],
/// удаляет ингредиенты и кладёт результат через SyncEquipment.
/// Без пакета ItemCraft (TShock), но эффект эквивалентен.
/// Примечание.
internal static class CraftHandler
{
    /// <summary>
    /// Hybrid-путь размещает верстак серверной WorldGen-операцией, а не имитацией клиентского craft.
    /// Это важно: предмет WorkBench (item ID) не совпадает с TileID.WorkBenches.
    /// </summary>
    internal static string PlaceWorkBench(DummyPlayer dp)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr?.inventory == null) return "no-player";

        int itemId = 0;
        int style = 0;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var item = plr.inventory[i];
            if (item == null || item.IsAir || item.stack <= 0 ||
                item.createTile != TileID.WorkBenches)
                continue;
            itemId = item.type;
            style = item.placeStyle;
            break;
        }

        if (itemId <= 0) return "no-workbench-item";

        int centerX = (int)(plr.Center.X / 16f);
        int feetY = (int)((plr.position.Y + plr.height + 2f) / 16f);
        int groundY = -1;

        // Ищем ближайшую опорную поверхность непосредственно под игроком.
        for (int y = feetY; y >= feetY - 4; y--)
        {
            if (!WorldGen.InWorld(centerX, y, 1)) continue;
            var tile = Main.tile[centerX, y];
            if (tile != null && tile.active() && Main.tileSolid[tile.type] &&
                !Main.tileSolidTop[tile.type])
            {
                groundY = y;
                break;
            }
        }

        if (groundY < 0) return "no-ground";

        int[] offsets = plr.direction >= 0
            ? new[] { 0, 1, -1, 2, -2, 3, -3 }
            : new[] { 0, -1, 1, -2, 2, -3, 3 };

        string lastError = "place-failed";
        foreach (int dx in offsets)
        {
            int x = centerX + dx;
            int y = groundY - 1;
            if (!WorldGen.InWorld(x, y, 2)) continue;
            if (!Builder.PlaceBlock(dp, plr, x, y, itemId, TileID.WorkBenches, style, out string error))
            {
                lastError = error;
                continue;
            }

            BotMemory.AddDiary(dp.TSPlayer?.Name ?? "bot", "craft",
                $"placed workbench at ({x},{y})");
            Plugin.Log($"[craft] {dp.TSPlayer?.Name} placed workbench at ({x},{y})");
            return "workbench-placed";
        }

        Plugin.Log($"[craft] {dp.TSPlayer?.Name} workbench placement failed: {lastError}");
        return $"workbench-{lastError}";
    }

    internal static string Run(DummyPlayer dp, string arg)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        if (string.IsNullOrWhiteSpace(arg)) return "empty-arg";

        string query = arg.Trim();

        // 1) найти рецепт
        var found = FindRecipe(plr, query, out int recipeIdx, out string recipeName);
        if (recipeIdx < 0 || found == null)
        {
            BotBridge.Reply(dp, $"Не знаю рецепта «{query}».");
            Plugin.Log($"[craft] no recipe for '{query}'");
            return "no-recipe";
        }

        var recipe = found;

        // 2) проверка станций (в 1.4.4+ Recipe.requiredTile — int, не int[])
        if (recipe.requiredTile > 0)
        {
            int tile = recipe.requiredTile;
            if (tile >= TileID.Count)
            {
                Plugin.Log($"[craft] '{recipeName}' invalid requiredTile {tile}");
                return "bad-recipe";
            }
            if (!plr.adjTile[tile])
            {
                string tileName = "";
                try { tileName = TileID.Search.GetName(tile); } catch { }
                if (string.IsNullOrEmpty(tileName)) tileName = $"tile#{tile}";
                BotBridge.Reply(dp, $"Нужна станция: {tileName} (рядом нет).");
                Plugin.Log($"[craft] '{recipeName}' needs tile {tile} (adjTile=false)");
                return "missing-tile";
            }
        }

        // 3) проверка ингредиентов
        var missing = new List<string>();
        var neededByType = new Dictionary<int, int>();
        if (recipe.requiredItem != null)
        {
            foreach (var req in recipe.requiredItem)
            {
                if (req == null || req.IsAir || req.stack <= 0) continue;
                if (!neededByType.ContainsKey(req.type)) neededByType[req.type] = 0;
                neededByType[req.type] += req.stack;
            }
        }
        foreach (var kv in neededByType)
        {
            int have = CountInInventory(plr, kv.Key);
            if (have < kv.Value)
            {
                var nm = Lang.GetItemNameValue(kv.Key) ?? $"#{kv.Key}";
                missing.Add($"{nm} x{kv.Value} (есть {have})");
            }
        }
        if (missing.Count > 0)
        {
            BotBridge.Reply(dp, "Не хватает: " + string.Join(", ", missing));
            Plugin.Log($"[craft] '{recipeName}' missing: {string.Join("; ", missing)}");
            return "missing-items";
        }

        // 4) Проверяем вместимость ДО списания ингредиентов, чтобы не терять ресурсы.
        int resultType = recipe.createItem.type;
        int resultStack = Math.Max(1, recipe.createItem.stack);
        byte resultPrefix = (byte)recipe.createItem.prefix;
        if (!CanFitOutput(plr, resultType, resultStack, resultPrefix))
        {
            BotBridge.Reply(dp, "Инвентарь полон — не могу положить результат.");
            Plugin.Log($"[craft] inventory full before consuming ingredients, result {resultType} x{resultStack}");
            return "inventory-full";
        }

        // 5) удалить ингредиенты и положить результат.
        foreach (var kv in neededByType)
            ConsumeFromInventory(dp, plr, kv.Key, kv.Value);

        if (!AddToInventory(dp, plr, resultType, resultStack, resultPrefix))
        {
            // Защита на случай модификации инвентаря между preflight и commit.
            Plugin.LogError($"[craft] inventory changed during craft; result {resultType} x{resultStack} could not be added");
            return "inventory-race";
        }

        string resultName = Lang.GetItemNameValue(resultType) ?? $"#{resultType}";
        BotMemory.AddDiary(dp.TSPlayer!.Name, "craft", $"crafted {resultName} x{resultStack}");
        BotBridge.Reply(dp, $"Скрафтил {resultName} x{resultStack}.");
        Plugin.Log($"[craft] {dp.TSPlayer?.Name} crafted '{resultName}' x{resultStack} (recipe #{recipeIdx})");
        return "ok";
    }

    // Примечание.

    private static Recipe? FindRecipe(Player plr, string query, out int idx, out string name)
    {
        idx = -1;
        name = "";
        Recipe? best = null;
        int bestScore = int.MaxValue;

        for (int i = 0; i < Main.recipe.Length; i++)
        {
            var r = Main.recipe[i];
            if (r == null) continue;
            if (r.createItem == null || r.createItem.type <= 0) continue;
            if (r.needWater || r.needHoney || r.needLava) continue; // Примечание.

            string nm = Lang.GetItemNameValue(r.createItem.type) ?? "";
            if (string.IsNullOrEmpty(nm)) continue;

            bool match = nm.Equals(query, StringComparison.OrdinalIgnoreCase)
                      || nm.Contains(query, StringComparison.OrdinalIgnoreCase)
                      || query.Contains(nm, StringComparison.OrdinalIgnoreCase);
            if (!match) continue;

            // если рецепт доступен (все ингредиенты в инвентаре) — отдаём приоритет
            bool ready = AreIngredientsPresent(plr, r);
            int score = (ready ? 0 : 1000) + Math.Abs(nm.Length - query.Length);
            if (score < bestScore) { bestScore = score; best = r; idx = i; name = nm; }
        }
        return best;
    }

    private static bool AreIngredientsPresent(Player plr, Recipe r)
    {
        if (r.requiredItem == null) return true;
        var need = new Dictionary<int, int>();
        foreach (var req in r.requiredItem)
        {
            if (req == null || req.IsAir || req.stack <= 0) continue;
            if (!need.ContainsKey(req.type)) need[req.type] = 0;
            need[req.type] += req.stack;
        }
        foreach (var kv in need)
            if (CountInInventory(plr, kv.Key) < kv.Value) return false;
        return true;
    }

    private static int CountInInventory(Player plr, int type)
    {
        int total = 0;
        for (int i = 0; i < 58; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir) continue;
            if (it.type == type) total += it.stack;
        }
        return total;
    }

    private static void ConsumeFromInventory(DummyPlayer dp, Player plr, int type, int count)
    {
        for (int i = 0; i < 58 && count > 0; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir) continue;
            if (it.type != type) continue;

            int take = Math.Min(it.stack, count);
            int remaining = it.stack - take;

            if (remaining <= 0)
            {
                it.TurnToAir();
                dp.SendPacket(new SyncEquipment
                {
                    PlayerSlot = dp.PlayerSlot,
                    ItemSlot = (byte)i,
                    Stack = 0,
                    Prefix = 0,
                    ItemType = 0,
                });
            }
            else
            {
                it.stack = remaining;
                dp.SendPacket(new SyncEquipment
                {
                    PlayerSlot = dp.PlayerSlot,
                    ItemSlot = (byte)i,
                    Stack = (short)remaining,
                    Prefix = it.prefix,
                    ItemType = (short)it.type,
                });
            }
            count -= take;
        }
    }

    private static bool CanFitOutput(Player plr, int type, int stack, byte prefix)
    {
        if (plr.inventory == null || type <= 0 || stack <= 0) return false;

        int capacity = 0;
        int maxStack;
        try { maxStack = Math.Max(1, ContentSamples.ItemsByType[type].maxStack); }
        catch { return false; }

        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var item = plr.inventory[i];
            if (item == null || item.IsAir || item.stack <= 0)
                capacity += maxStack;
            else if (item.type == type && item.prefix == prefix)
                capacity += Math.Max(0, item.maxStack - item.stack);

            if (capacity >= stack) return true;
        }
        return false;
    }

    private static bool AddToInventory(DummyPlayer dp, Player plr, int type, int stack, byte prefix)
    {
        if (plr.inventory == null || type <= 0 || stack <= 0) return false;

        // Сначала заполняем существующие совместимые стеки.
        for (int i = 0; i < 58 && i < plr.inventory.Length && stack > 0; i++)
        {
            var item = plr.inventory[i];
            if (item == null || item.IsAir || item.type != type || item.prefix != prefix)
                continue;

            int add = Math.Min(Math.Max(0, item.maxStack - item.stack), stack);
            if (add <= 0) continue;
            item.stack += add;
            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)i,
                Stack = (short)item.stack,
                Prefix = item.prefix,
                ItemType = (short)item.type,
            });
            stack -= add;
        }

        // Остаток распределяем по свободным слотам, не превышая maxStack.
        for (int i = 0; i < 58 && i < plr.inventory.Length && stack > 0; i++)
        {
            var item = plr.inventory[i];
            if (item != null && !item.IsAir && item.stack > 0) continue;

            item ??= new Item();
            item.SetDefaults(type);
            int add = Math.Min(Math.Max(1, item.maxStack), stack);
            item.stack = add;
            item.prefix = prefix;
            plr.inventory[i] = item;

            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)i,
                Stack = (short)add,
                Prefix = prefix,
                ItemType = (short)type,
            });
            stack -= add;
        }

        return stack <= 0;
    }
}