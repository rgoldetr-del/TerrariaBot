using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;
using static FakePlayer.TileUtil;

/// Примечание.
// EXPLORE).
/// LLM выбирает цель, а этот слой сам ищет тайлы/мобов, строит путь (PathFinder),
/// копает по пути (TryDigBlockingTile) и доводит действие до результата.
/// Результат пишется в дневник и возвращается в чат (TALK/decision log).
/// Примечание.
internal static class GoalDriver
{
    private const int SearchRadius = 60;
    private const int GatherLimit = 12;
    private const int ExploreWaypointTiles = 24;
    private const float DigReachTiles = 4.0f;

    private enum NavState { Moving, Arrived, NoPath }

    internal static bool IsActive(DummyPlayer dp) => !string.IsNullOrEmpty(dp.GoalKind);

    internal static void Set(DummyPlayer dp, string kind, string arg)
    {
        var plr = dp.TSPlayer?.TPlayer;
        dp.GoalKind = (kind ?? "").Trim().ToLowerInvariant();
        dp.GoalArg = (arg ?? "").Trim();
        dp.GoalOriginX = plr != null ? (int)(plr.Center.X / 16f) : 0;
        dp.GoalOriginY = plr != null ? (int)(plr.Center.Y / 16f) : 0;
        dp.GoalCount = 0;
        dp.GoalHadTarget = false;
        dp.GoalTargetX = -1;
        dp.GoalTargetY = -1;
        dp.GoalNextSearchTick = 0;
        dp.GoalLastPlanTick = 0;
        dp.GoalDirX = 0;
        dp.GoalDirY = 0;
        dp.GoalBudget = 0;
        dp.GoalStuckCount = 0;
        dp.GoalStuckEvents = 0;
        dp.Follow = null;
        dp.HoldPosition = false;
        dp.NeedsAutoHold = false;
        dp.NeedsHoldUntil = 0;
        dp.JumpFrames = 0;
        Builder.Reset(dp);
        PathExecutor.ClearPath(dp);
        dp.PathTargetPoint = new Point(-1, -1);

        if (dp.GoalKind == "explore") ResolveExploreDir(dp, dp.GoalArg);
        if (dp.GoalKind == "fight" && string.IsNullOrEmpty(dp.GoalArg)) dp.GoalArg = "nearest";
    }

    internal static void Clear(DummyPlayer dp)
    {
        if (string.IsNullOrEmpty(dp.GoalKind) && dp.GoalTargetX < 0) return;
        dp.GoalKind = null;
        dp.GoalArg = null;
        dp.GoalTargetX = -1;
        dp.GoalTargetY = -1;
        dp.GoalDirX = 0;
        dp.GoalDirY = 0;
        dp.GoalBudget = 0;
        PathExecutor.ClearPath(dp);
        dp.PathTargetPoint = new Point(-1, -1);
    }

    /// Примечание.Нормализация названия ресурса для GATHER. null — неизвестный ресурс.</summary>
    internal static string? NormalizeTrade(string? arg)
    {
        var a = (arg ?? "").Trim().ToLowerInvariant();
        if (a.Length == 0) return null;
        if (a.Contains("дерев") || a == "древесина" || a == "wood" || a == "tree" || a == "trees") return "wood";
        if (a.Contains("камен") || a == "stone" || a == "rock") return "stone";
        if (a.Contains("мед") || a == "copper" || a == "copper ore") return "copper";
        if (a.Contains("желез") || a == "iron" || a == "iron ore") return "iron";
        if (a.Contains("серебр") || a == "silver" || a == "silver ore") return "silver";
        if (a.Contains("золот") || a == "gold" || a == "gold ore") return "gold";
        return null;
    }

    internal static void Drive(DummyPlayer dp, Player plr, ref Vector2 tarPos, ref NPC? npc)
    {
        if (string.IsNullOrEmpty(dp.GoalKind)) return;
        try
        {
            switch (dp.GoalKind)
            {
                case "gather":
                    DriveGather(dp, plr, ref tarPos);
                    break;
                case "explore":
                    DriveExplore(dp, plr, ref tarPos);
                    break;
                case "fight":
                    DriveFight(dp, plr, ref tarPos, ref npc);
                    break;
                case "build":
                    Builder.Drive(dp, plr, ref tarPos);
                    break;
                case "goto":
                    DriveGoto(dp, plr, ref tarPos);
                    break;
                default:
                    Clear(dp);
                    break;
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[goal] driver failed kind={dp.GoalKind} arg={dp.GoalArg}", ex);
            Finish(dp, null, "error");
        }
    }

    internal static void Finish(DummyPlayer dp, string? reply, string result)
    {
        string kind = dp.GoalKind ?? "";
        string arg = dp.GoalArg ?? "";
        string name = dp.TSPlayer?.Name ?? "bot";

        try
        {
            var state = BotMemory.Get(name);
            state.CurrentGoal = "";
            state.GoalProgress = 1f;
            BotMemory.AddDiary(name, "goal", $"{kind}:{arg} -> {result} (count={dp.GoalCount})");
            BotMemory.Save(name);
        }
        catch (Exception ex) { Plugin.LogError("[goal] finish state save failed", ex); }

        Plugin.Log($"[goal] {name} {kind} '{arg}' finished: {result} count={dp.GoalCount}");
        Clear(dp);
        if (!string.IsNullOrEmpty(reply)) BotBridge.Reply(dp, reply);

        // Задача 5: следующую цель выберет NeedsDriver на ближайшем тике.
        // Событие для LLM откладывается и уйдёт только если детерминированный слой не дал кандидата.
        try { NeedsDriver.OnGoalFinished(dp, kind, arg, result); }
        catch (Exception ex) { Plugin.LogError("[needs] finish integration failed", ex); }
    }

    // Примечание.

    private static bool TileMatches(int tileType, string trade) => trade switch
    {
        "wood"   => tileType == TileID.Trees,
        "stone"  => tileType == TileID.Stone,
        "copper" => tileType == TileID.Copper,
        "iron"   => tileType == TileID.Iron,
        "silver" => tileType == TileID.Silver,
        "gold"   => tileType == TileID.Gold,
        _        => false,
    };

    private static int GainItemType(string trade) => trade switch
    {
        "wood"   => ItemID.Wood,
        "stone"  => ItemID.StoneBlock,
        "copper" => ItemID.CopperOre,
        "iron"   => ItemID.IronOre,
        "silver" => ItemID.SilverOre,
        "gold"   => ItemID.GoldOre,
        _        => 0,
    };

    private static void DriveGather(DummyPlayer dp, Player plr, ref Vector2 tarPos)
    {
        string trade = dp.GoalArg ?? "";
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        int gainType = GainItemType(trade);
        string name = dp.TSPlayer?.Name ?? "bot";
        if (Plugin.Tick < dp.GoalIdleUntil)
        {
            tarPos = plr.Center;
            return;
        }

        // 1) Проверить актуальность текущей цели-тайла.
        if (dp.GoalTargetX >= 0)
        {
            int gx = dp.GoalTargetX, gy = dp.GoalTargetY;
            bool valid = WorldGen.InWorld(gx, gy, 1);
            if (valid)
            {
                var t = Main.tile[gx, gy];
                valid = t != null && t.active() && TileMatches(t.type, trade);
            }
            if (!valid)
            {
                // Тайл исчез: если его сломал наш TileDigger — забираем добычу с земли.
                bool byUs = dp.DigLastDoneX == gx && dp.DigLastDoneY == gy &&
                            Plugin.Tick - dp.DigLastDoneTick <= 20;
                if (byUs) { FinishGatherTile(dp, plr, trade, gainType, gx, gy); return; }
                dp.GoalTargetX = -1;
                dp.GoalTargetY = -1;
            }
        }

        // 2) Найти ближайший подходящий тайл.
        if (dp.GoalTargetX < 0)
        {
            if (Plugin.Tick < dp.GoalNextSearchTick) { tarPos = plr.Center; return; }

            Point? found = FindNearestTile(dp, plr, cx, cy, SearchRadius, tt => TileMatches(tt, trade));
            if (found == null)
            {
                if (HasAnyBlacklistedCandidate(dp, cx, cy, SearchRadius, tt => TileMatches(tt, trade)))
                {
                    dp.GoalIdleUntil = Plugin.Tick + 1800;
                    dp.GoalTargetX = -1;
                    dp.GoalTargetY = -1;
                    tarPos = plr.Center;
                    return;
                }
                string msg = dp.GoalCount > 0
                    ? $"Собрал {trade}: {dp.GoalCount}, больше рядом не вижу."
                    : $"Не нашёл {trade} рядом.";
                Finish(dp, msg, dp.GoalCount > 0 ? "done" : "not-found");
                return;
            }
            dp.GoalTargetX = found.Value.X;
            dp.GoalTargetY = found.Value.Y;
            dp.GoalStuckCount = 0;
            PathExecutor.ClearPath(dp);
            dp.PathTargetPoint = new Point(-1, -1);
            Plugin.Log($"[goal] gather '{trade}': target tile ({dp.GoalTargetX},{dp.GoalTargetY}) dist={(Vector2.Distance(plr.Center, new Vector2(dp.GoalTargetX * 16 + 8, dp.GoalTargetY * 16 + 8)) / 16f):0.0}t");
        }

        int tx = dp.GoalTargetX, ty = dp.GoalTargetY;
        var tileCenter = new Vector2(tx * 16 + 8, ty * 16 + 8);
        float distTiles = Vector2.Distance(plr.Center, tileCenter) / 16f;

        // 3) В радиусе — копаем инструментом с прогрессом (задача 3); прогресс тикает в TileDigger.Tick (DoWork).
        if (distTiles <= DigReachTiles)
        {
            if (TileDigger.IsDigging(dp, tx, ty))
            {
                tarPos = plr.Center; // стоим и копаем
                return;
            }
            if (TileDigger.Active(dp))
                TileDigger.Cancel(dp, "goal-retarget");

            if (!TileDigger.Start(dp, plr, tx, ty, out string err))
            {
                Plugin.Log($"[goal] gather '{trade}': dig start failed at ({tx},{ty}): {err}");
                if (err is "no-pick" or "no-axe")
                {
                    string msg = err == "no-pick" ? "Нет кирки — не могу копать." : "Нет топора — не могу рубить.";
                    Finish(dp, msg, $"no-tool:{err}");
                    return;
                }
                // too-far — пропускаем тайл и ищем другой.
                dp.GoalTargetX = -1;
                dp.GoalTargetY = -1;
                dp.GoalNextSearchTick = Plugin.Tick + 10;
                tarPos = plr.Center;
                return;
            }
            tarPos = plr.Center; // копку завершит TileDigger.Tick; на следующем вызове заберём дроп
            return;
        }
        if (TileDigger.IsDigging(dp, tx, ty))
        {
            tarPos = plr.Center;
            return;
        }

        var nav = Navigate(dp, plr, tx, ty, ref tarPos);
        if (!IsActive(dp)) return;
        if (nav == NavState.NoPath)
        {
            Plugin.Log($"[goal] gather '{trade}': no path to ({tx},{ty}), skipping");
            dp.GoalTargetX = -1;
            dp.GoalTargetY = -1;
            dp.GoalNextSearchTick = Plugin.Tick + 10;
        }
    }

    /// Примечание.Тайл сломан нашим TileDigger: подбираем дроп с земли и засчитываем добычу.</summary>
    private static void FinishGatherTile(DummyPlayer dp, Player plr, string trade, int gainType, int tx, int ty)
    {
        string name = dp.TSPlayer?.Name ?? "bot";
        int before = ItemHandler.CountInInventory(plr, gainType);
        int picked = ItemHandler.PickupNearby(dp, 8f, gainType);
        if (picked == 0) ItemHandler.PickupNearby(dp, 8f);
        int after = ItemHandler.CountInInventory(plr, gainType);
        int gain = Math.Max(0, after - before);

        if (gain > 0)
        {
            dp.GoalCount += gain;
            var state = BotMemory.Get(name);
            state.GoalProgress = Math.Min(1f, (float)dp.GoalCount / GatherLimit);
            BotMemory.AddDiary(name, "gather", $"mined {trade} tile=({tx},{ty}) +{gain} total={dp.GoalCount}");
            Plugin.Log($"[goal] gather '{trade}': mined tile=({tx},{ty}) +{gain} total={dp.GoalCount}");
        }
        else
        {
            Plugin.Log($"[goal] gather '{trade}': tile=({tx},{ty}) broken but no {trade} picked (before={before} after={after} picked={picked})");
        }

        dp.GoalTargetX = -1;
        dp.GoalTargetY = -1;
        dp.GoalNextSearchTick = Plugin.Tick + 5;
        dp.GoalStuckCount = 0;
        PathExecutor.ClearPath(dp);
        dp.PathTargetPoint = new Point(-1, -1);

        if (dp.GoalCount >= GatherLimit)
            Finish(dp, $"Собрал {trade}: {dp.GoalCount}.", "done");
    }

    private static Point? FindNearestTile(DummyPlayer dp, Player plr, int cx, int cy, int radius, Func<int, bool> match)
    {
        Point? best = null;
        float bestDistSq = float.MaxValue;
        int minX = Math.Max(2, cx - radius), maxX = Math.Min(Main.maxTilesX - 3, cx + radius);
        int minY = Math.Max(2, cy - radius), maxY = Math.Min(Main.maxTilesY - 3, cy + radius);
        CleanupTileBlacklist(dp);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                var candidate = new Point(x, y);
                if (IsTileBlacklisted(dp, candidate)) continue;
                var t = Main.tile[x, y];
                if (t == null || !t.active()) continue;
                if (t.liquid > 8 && t.liquidType() == 1) continue; // лава
                if (!match(t.type)) continue;
                float dx = x - cx, dy = y - cy;
                float dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = new Point(x, y);
                }
            }
        }
        return best;
    }

    private static void CleanupTileBlacklist(DummyPlayer dp)
    {
        var expired = dp.GoalTileBlacklistUntil
            .Where(pair => pair.Value <= Plugin.Tick)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var tile in expired)
        {
            dp.GoalTileBlacklistUntil.Remove(tile);
            dp.GoalTileNoPathFailures.Remove(tile);
        }
    }

    private static bool IsTileBlacklisted(DummyPlayer dp, Point tile)
        => dp.GoalTileBlacklistUntil.TryGetValue(tile, out long until) && until > Plugin.Tick;

    private static bool HasAnyBlacklistedCandidate(DummyPlayer dp, int cx, int cy, int radius, Func<int, bool> match)
    {
        CleanupTileBlacklist(dp);
        int minX = Math.Max(2, cx - radius), maxX = Math.Min(Main.maxTilesX - 3, cx + radius);
        int minY = Math.Max(2, cy - radius), maxY = Math.Min(Main.maxTilesY - 3, cy + radius);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                var tile = Main.tile[x, y];
                if (tile == null || !tile.active() || !match(tile.type)) continue;
                if (IsTileBlacklisted(dp, new Point(x, y))) return true;
            }
        }
        return false;
    }

    private static void RecordNoPath(DummyPlayer dp, Point tile)
    {
        CleanupTileBlacklist(dp);
        if (IsTileBlacklisted(dp, tile)) return;
        dp.GoalTileNoPathFailures.TryGetValue(tile, out int failures);
        failures++;
        dp.GoalTileNoPathFailures[tile] = failures;
        if (failures >= 3)
        {
            dp.GoalTileBlacklistUntil[tile] = Plugin.Tick + 7200;
            dp.GoalTileNoPathFailures.Remove(tile);
            Plugin.Log($"[goal] blacklist tile ({tile.X},{tile.Y}) 120s");
        }
    }

    private static bool ShouldLogNoPath(DummyPlayer dp, Point tile)
    {
        long until = Plugin.Tick + 300;
        if (dp.GoalTileNoPathLogUntil.TryGetValue(tile, out long existing) && existing > Plugin.Tick)
            return false;
        dp.GoalTileNoPathLogUntil[tile] = until;
        return true;
    }

    // Примечание.

    private static int ResolveDungeonSide()
    {
        int dungeonX = Main.dungeonX;
        if (dungeonX <= 0) return 1;
        return dungeonX >= Main.spawnTileX ? 1 : -1;
    }

    private static int FindCorruptColumn(int refX, int dir)
    {
        int y0 = Math.Max(1, (int)Main.worldSurface - 10);
        int y1 = Math.Min(Main.maxTilesY - 2, (int)Main.worldSurface + 80);
        for (int x = refX + dir; x >= 20 && x <= Main.maxTilesX - 20; x += dir)
        {
            for (int y = y0; y <= y1; y++)
            {
                var t = Main.tile[x, y];
                if (t == null || !t.active()) continue;
                int tp = t.type;
                if (tp == TileID.Ebonstone || tp == TileID.Crimstone ||
                    tp == TileID.CorruptGrass || tp == TileID.CrimsonGrass)
                    return x;
            }
        }
        return -1;
    }

    private static int ResolveCorruptionSide(Player? plr)
    {
        int refX = plr != null ? (int)(plr.Center.X / 16f) : Main.spawnTileX;
        int left = FindCorruptColumn(refX, -1);
        int right = FindCorruptColumn(refX, 1);
        bool hasL = left >= 0, hasR = right >= 0;
        if (hasL && hasR) return (refX - left) <= (right - refX) ? -1 : 1;
        if (hasL) return -1;
        return 1; // нет находок или нашли справа — на восток
    }

    private static void ResolveExploreDir(DummyPlayer dp, string arg)
    {
        string a = (arg ?? "").Trim().ToLowerInvariant();
        var plr = dp.TSPlayer?.TPlayer;
        int refX = plr != null ? (int)(plr.Center.X / 16f) : Main.spawnTileX;
        int refY = plr != null ? (int)(plr.Center.Y / 16f) : Main.spawnTileY;
        int dungeonSide = ResolveDungeonSide();
        // океан: ближайший край мира (явные границы 250 тайлов, иначе ближайшая сторона)
        int oceanSide = refX < 250 ? -1
            : refX > Main.maxTilesX - 250 ? 1
            : refX < Main.maxTilesX / 2 ? -1 : 1;
        int underBudget = Math.Max(20, Main.UnderworldLayer - refY + 20);
        (int dx, int dy, int budget) = a switch
        {
            "east" or "восток" => (1, 0, 80),
            "west" or "запад" => (-1, 0, 80),
            "north" or "север" or "up" or "вверх" => (0, -1, 60),
            "south" or "юг" or "down" or "вниз" => (0, 1, 45),
            "cave" or "пещера" or "пещеру" or "в пещеру" => (0, 1, 45),
            "underworld" or "ад" => (0, 1, underBudget),
            "sky" or "небо" => (0, -1, 80),
            "jungle" or "джунгли" => (-dungeonSide, 0, 250),
            "ocean" or "океан" => (oceanSide, 0, 350),
            "dungeon" or "данж" or "подземелье" => (dungeonSide, 0, 300),
            "corruption" or "порча" => (ResolveCorruptionSide(plr), 0, 250),
            "crimson" or "багрянец" => (ResolveCorruptionSide(plr), 0, 250),
            "desert" or "пустыня" => (1, 0, 150),
            "snow" or "снег" => (dungeonSide, 0, 150),
            _ => (1, 0, 60),
        };
        dp.GoalDirX = dx;
        dp.GoalDirY = dy;
        dp.GoalBudget = budget;
    }

    private static void DriveExplore(DummyPlayer dp, Player plr, ref Vector2 tarPos)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);

        int traveled = dp.GoalDirX != 0
            ? (cx - dp.GoalOriginX) * dp.GoalDirX
            : (cy - dp.GoalOriginY) * dp.GoalDirY;

        if (traveled >= dp.GoalBudget)
        {
            Finish(dp, $"Исследовал {dp.GoalArg}: прошёл {traveled} тайлов.", "reached");
            return;
        }

        // Анти-застревание (задача 2): blocked > ~1.4 c → пересчёт пути; 3 пересчёта → fail.
        if (dp.BlockedTimer > 20 && !TileDigger.Active(dp)) dp.GoalStuckCount++;
        else if (dp.BlockedTimer == 0) dp.GoalStuckCount = 0;
        if (dp.GoalStuckCount >= 6)
        {
            dp.GoalStuckCount = 0;
            dp.GoalStuckEvents++;
            PathExecutor.ClearPath(dp);
            dp.PathTargetPoint = new Point(-1, -1);
            dp.GoalLastPlanTick = 0;
            Plugin.Log($"[path] explore stuck -> force recalc #{dp.GoalStuckEvents} ({cx},{cy})");
            if (dp.GoalStuckEvents >= 3)
            {
                Finish(dp, "Застрял — не могу пройти дальше.", "stuck");
                return;
            }
        }

        // Если пути нет — строим путь к промежуточной точке (шаг <= 24 тайлов, чтобы A* уложился в радиус).
        if (!PathExecutor.HasActivePath(dp) && Plugin.Tick - dp.GoalLastPlanTick > 10)
        {
            dp.GoalLastPlanTick = Plugin.Tick;
            int remain = Math.Max(1, dp.GoalBudget - traveled);
            int step = Math.Min(ExploreWaypointTiles, remain);
            int wx = Math.Clamp(cx + dp.GoalDirX * step, 20, Main.maxTilesX - 20);
            int wy = Math.Clamp(cy + dp.GoalDirY * step, 20, Main.maxTilesY - 60);
            if (wx == cx && wy == cy)
            {
                Finish(dp, $"Дальше идти некуда ({dp.GoalArg}).", "blocked-end");
                return;
            }

            var path = PathFinder.FindPath(plr, wx, wy);
            if (path != null)
            {
                PathExecutor.SetPath(dp, path);
                dp.PathTargetPoint = new Point(wx, wy);
                Plugin.Log($"[goal] explore '{dp.GoalArg}': waypoint ({wx},{wy}) steps={path.Count} traveled={traveled}/{dp.GoalBudget}");
            }
            else
            {
                Plugin.Log($"[goal] explore '{dp.GoalArg}': no A* path to waypoint ({wx},{wy}); digging straight");
            }
        }

        // Копка тайла на следующем waypoint (задача 3): пока копаем — стоим на месте.
        var cur = PathExecutor.CurrentTarget(dp);
        if (cur.HasValue && DigForPath(dp, plr, cur.Value, -1, -1))
        {
            tarPos = plr.Center;
            return;
        }

        PathExecutor.Tick(dp, plr);
        var next = PathExecutor.CurrentTarget(dp);
        if (next.HasValue)
        {
            tarPos = next.Value;
            return;
        }

        // Нет пути — идём/копаем напрямую к ближайшей точке в выбранном направлении.
        int step2 = Math.Min(8, Math.Max(1, dp.GoalBudget - traveled));
        int dx = Math.Clamp(cx + dp.GoalDirX * step2, 20, Main.maxTilesX - 20);
        int dy = Math.Clamp(cy + dp.GoalDirY * step2, 20, Main.maxTilesY - 60);
        tarPos = new Vector2(dx * 16 + 8, dy * 16 + 8);
    }

    // Примечание.

    private static void DriveFight(DummyPlayer dp, Player plr, ref Vector2 tarPos, ref NPC? npc)
    {
        var target = FindFightTarget(dp, plr);
        if (target == null)
        {
            if (dp.GoalHadTarget) Finish(dp, "Цель повержена.", "killed");
            else Finish(dp, "Не вижу подходящей цели.", "no-target");
            return;
        }

        if (dp.GoalTargetX != target.whoAmI)
        {
            dp.GoalTargetX = target.whoAmI;
            Plugin.Log($"[goal] fight '{(dp.GoalArg ?? "")}': target {target.FullName} #{target.whoAmI} type={target.type} hp={target.life}/{target.lifeMax} dist={Vector2.Distance(plr.Center, target.Center) / 16f:0.0}t boss={target.boss}");
        }
        dp.GoalHadTarget = true;
        npc = target;

        if (target.boss)
            tarPos = DummyWork.BoxEdge(target, plr.Center, Config.StopDist);
        else
            tarPos = target.Center;

        try
        {
            var state = BotMemory.Get(dp.TSPlayer?.Name ?? "bot");
            state.GoalProgress = Math.Clamp(1f - (float)target.life / Math.Max(1, target.lifeMax), 0f, 1f);
        }
        catch { }
    }

    private static NPC? FindFightTarget(DummyPlayer dp, Player plr)
    {
        string arg = (dp.GoalArg ?? "nearest").Trim().ToLowerInvariant();
        bool wantBoss = arg == "boss";
        bool any = arg == "nearest" || arg.Length == 0;
        float maxTiles = wantBoss ? 4000f : (any ? 40f : 80f);

        NPC? best = null;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var n = Main.npc[i];
            if (n == null || !n.active || n.friendly || n.townNPC || n.life <= 0) continue;
            if (n.type == NPCID.TargetDummy || n.dontTakeDamage || n.catchItem > 0) continue; // не бьём криттеров/манекенов

            bool match;
            if (wantBoss) match = n.boss;
            else if (any) match = true;
            else
            {
                string full = n.FullName ?? "";
                string loc = "";
                try { loc = Lang.GetNPCNameValue(n.type) ?? ""; } catch { }
                match = full.Contains(arg, StringComparison.OrdinalIgnoreCase)
                     || loc.Contains(arg, StringComparison.OrdinalIgnoreCase)
                     || (n.TypeName ?? "").Contains(arg, StringComparison.OrdinalIgnoreCase);
            }
            if (!match) continue;

            float d = Vector2.Distance(plr.Center, n.Center);
            if (d / 16f > maxTiles) continue;
            if (d < bestDist) { bestDist = d; best = n; }
        }
        return best;
    }

    // ===================== Общая навигация =====================

    // ===================== GOTO x,y (замена «иди за мной» после удаления FOLLOW) =====================

    private static void DriveGoto(DummyPlayer dp, Player plr, ref Vector2 tarPos)
    {
        var parts = (dp.GoalArg ?? "").Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out int gx) || !int.TryParse(parts[1].Trim(), out int gy))
        {
            Finish(dp, "Не понял координаты.", "bad-arg");
            return;
        }
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        int dist = Math.Abs(cx - gx) + Math.Abs(cy - gy);
        var state = BotMemory.Get(dp.TSPlayer?.Name ?? "bot");
        state.GoalProgress = Math.Clamp(1f - dist / (float)Math.Max(1, Math.Abs(dp.GoalOriginX - gx) + Math.Abs(dp.GoalOriginY - gy)), 0f, 1f);

        if (Math.Abs(cx - gx) <= 2 && Math.Abs(cy - gy) <= 3)
        {
            Finish(dp, $"Пришёл к ({gx},{gy}).", "reached");
            return;
        }
        var nav = Navigate(dp, plr, gx, gy, ref tarPos);
        if (!IsActive(dp)) return;
        if (nav == NavState.NoPath)
        {
            // Цель могла быть недостижима напрямую — идём к ближайшей точке в радиусе видимости.
            Finish(dp, $"Не могу дойти до ({gx},{gy}) — нет пути (я на {cx},{cy}).", "no-path");
        }
    }

    private static NavState Navigate(DummyPlayer dp, Player plr, int tx, int ty, ref Vector2 tarPos)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);

        // Анти-застревание (задача 2): >20 blocked вызовов DoWork (~1.4 c) — пересчёт пути,
        // после 3 безуспешных пересчётов — goal fail.
        if (dp.BlockedTimer > 20 && !TileDigger.Active(dp)) dp.GoalStuckCount++;
        else if (dp.BlockedTimer == 0) dp.GoalStuckCount = 0;
        if (dp.GoalStuckCount >= 6)
        {
            dp.GoalStuckCount = 0;
            dp.GoalStuckEvents++;
            PathExecutor.ClearPath(dp);
            dp.PathTargetPoint = new Point(-1, -1);
            Plugin.Log($"[path] stuck -> force recalc #{dp.GoalStuckEvents} ({cx},{cy})->({tx},{ty})");
            if (dp.GoalStuckEvents >= 3)
            {
                Finish(dp, "Застрял — не могу пройти.", "stuck");
                return NavState.NoPath;
            }
        }

        bool targetChanged = dp.PathTargetPoint.X != tx || dp.PathTargetPoint.Y != ty;
        if (!PathExecutor.HasActivePath(dp) && targetChanged)
        {
            var path = PathFinder.FindPath(plr, tx, ty);
            dp.PathTargetPoint = new Point(tx, ty);
            if (path == null)
            {
                PathExecutor.ClearPath(dp);
                var target = new Point(tx, ty);
                RecordNoPath(dp, target);
                if (ShouldLogNoPath(dp, target))
                    Plugin.Log($"[goal] navigate: NO path ({cx},{cy})->({tx},{ty})");
                return NavState.NoPath;
            }
            PathExecutor.SetPath(dp, path);
            dp.PathStartedTick = Plugin.Tick;
            Plugin.Log($"[goal] navigate: path ({cx},{cy})->({tx},{ty}) steps={path.Count} first={(path.Count > 0 ? path[0].ToString() : "-")}");
        }

        // Копка тайла на текущем waypoint (задача 3): пока копаем — стоим, индекс не двигаем.
        var cur = PathExecutor.CurrentTarget(dp);
        if (cur.HasValue && DigForPath(dp, plr, cur.Value, tx, ty))
        {
            tarPos = plr.Center;
            return NavState.Moving;
        }

        PathExecutor.Tick(dp, plr);
        var next = PathExecutor.CurrentTarget(dp);
        if (next.HasValue)
        {
            tarPos = next.Value;
            return NavState.Moving;
        }

        float d = Vector2.Distance(plr.Center, new Vector2(tx * 16 + 8, ty * 16 + 8));
        if (d <= 32f) return NavState.Arrived;

        // Путь закончился, но мы не у цели — пересчитать в следующий раз.
        PathExecutor.ClearPath(dp);
        dp.PathTargetPoint = new Point(-1, -1);
        tarPos = new Vector2(tx * 16 + 8, ty * 16 + 8);
        return NavState.Moving;
    }

    /// <summary>
    /// Копает твёрдый тайл в колонке waypoint (тело ny или голова ny-1), чтобы бот мог пройти.
    /// Возвращает true, если копка идёт/начата — боту нужно стоять на месте.
    /// Целевой тайл добычи (goalTx, goalTy) не трогаем — его копает DriveGather через TileDigger.
/// Примечание.
    private static bool DigForPath(DummyPlayer dp, Player plr, Vector2 wp, int goalTx, int goalTy)
    {
        int nx = (int)(wp.X / 16f);
        int ny = (int)(wp.Y / 16f);
        for (int dy = 0; dy >= -1; dy--)
        {
            int tx = nx, ty = ny + dy;
            if (tx == goalTx && ty == goalTy) continue;
            if (!WorldGen.InWorld(tx, ty, 1)) continue;
            var t = Main.tile[tx, ty];
            if (t == null || !t.active()) continue;
            if (t.liquid > 8 && t.liquidType() == 1) continue;
            if (TileID.Sets.ForAdvancedCollision.ClosedDoors[t.type]) continue; // двери открываются doorHelper
            if (!Main.tileSolid[t.type] || Main.tileSolidTop[t.type] || IsPlatformLike(t) || Main.tileRope[t.type]) continue;

            var cellCenter = new Vector2(tx * 16 + 8, ty * 16 + 8);
            if (Vector2.Distance(plr.Center, cellCenter) > TileDigger.MaxStartReachTiles * 16f) return false;
            if (TileDigger.IsDigging(dp, tx, ty)) return true;
            if (TileDigger.Start(dp, plr, tx, ty, out string err))
            {
                Plugin.Log($"[goal] dig path tile ({tx},{ty}) oldType={t.type} start=ok");
                return true;
            }
            Plugin.Log($"[goal] dig path tile ({tx},{ty}) oldType={t.type} start=failed:{err}");
            return false;
        }
        return false;
    }
}
