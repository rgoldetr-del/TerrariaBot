using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Задача 5: детерминированный планировщик потребностей и прогрессии.
/// Работает без LLM: лечение/отступление, ночёвка дома, авто-экипировка,
/// чеклист станций (верстак → печь → наковальня) и взвешенный выбор доступных целей.
/// LLM остаётся вторичным диспетчером, когда детерминированный слой не дал кандидата.
/// Примечание.
internal static class NeedsDriver
{
    private const int EvalIntervalTicks = 30;
    private static readonly ConcurrentDictionary<string, long> NextDevelopmentDecisionTicks = new(StringComparer.OrdinalIgnoreCase);
    private const int StationUseRadius = 5;
    private const int AutoHoldTicks = 300;
    private const int RetreatHoldTicks = 600;
    private const int FailBackoffTicks = 600;
    private const int NavigationBlockedBackoffTicks = 15 * 60;
    private const int MaxCraftDepth = 4;
    private const float LowHpFraction = 0.35f;
    private const float EnemyNearTiles = 20f;
    private static readonly ConcurrentDictionary<string, long> HybridLogTicks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> NavigationBlockedUntilTicks = new(StringComparer.OrdinalIgnoreCase);
    private const int NavigationBlockRadiusX = 2;
    private const int NavigationBlockRadiusY = 10;

    internal static void MarkNavigationBlocked(string name, int tileX, int tileY)
    {
        if (string.IsNullOrWhiteSpace(name) || !WorldGen.InWorld(tileX, tileY, 2))
            return;

        string key = $"{name}|{tileX}|{tileY}";
        NavigationBlockedUntilTicks[key] = Plugin.Tick + NavigationBlockedBackoffTicks;

        // Keep this lightweight map bounded during long-running worlds.
        long now = Plugin.Tick;
        foreach (var pair in NavigationBlockedUntilTicks)
            if (pair.Value <= now)
                NavigationBlockedUntilTicks.TryRemove(pair.Key, out _);
    }

    internal static void ClearNavigationBlocked(string name, int tileX, int tileY)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        // A successfully reached target invalidates nearby short-lived failure
        // memory. This prevents a previous recovery from poisoning a later route
        // back to a surface the bot has now physically reached.
        for (int dx = -NavigationBlockRadiusX; dx <= NavigationBlockRadiusX; dx++)
        {
            for (int dy = -NavigationBlockRadiusY; dy <= NavigationBlockRadiusY; dy++)
                NavigationBlockedUntilTicks.TryRemove($"{name}|{tileX + dx}|{tileY + dy}", out _);
        }
    }

    internal static bool IsValidCombatNpc(NPC? npc)
    {
        return npc != null &&
               npc.active &&
               npc.life > 0 &&
               npc.damage > 0 &&
               !npc.friendly &&
               !npc.townNPC &&
               npc.type != NPCID.TargetDummy &&
               npc.catchItem <= 0 &&
               !npc.SpawnedFromStatue &&
               !(Config.BlockNpc?.Contains(npc.type) ?? false);
    }

    internal static void ApplyDevelopmentPercent(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        NextDevelopmentDecisionTicks.Clear();

        foreach (DummyPlayer? dp in Plugin.Fakes)
        {
            if (dp == null || !dp.Active || !dp.IsPlaying || dp.TSPlayer == null)
                continue;

            string name = dp.TSPlayer.Name;
            dp.NeedsNextTick = Plugin.Tick;
            if (percent > 0 || ManualRouteRunner.ControlsBot(name))
                continue;

            dp.HoldPosition = false;
            dp.NeedsAutoHold = false;
            dp.NeedsHoldUntil = 0;
            BrainHttp.SetOrder(name, "rest", 0, 0, "development-paused", 0);
        }

        if (percent == 0)
        {
            var known = new HashSet<string>(
                Plugin.Fakes.Where(dp => dp != null && dp.Active && dp.IsPlaying && dp.TSPlayer != null)
                    .Select(dp => dp!.TSPlayer.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (string name in HybridBodies.Names)
            {
                if (!known.Add(name) || ManualRouteRunner.ControlsBot(name))
                    continue;
                BrainHttp.SetOrder(name, "rest", 0, 0, "development-paused", 0);
            }
        }
    }

    private static bool IsDevelopmentDecisionDue(string name, int percent)
    {
        if (percent >= 100)
            return true;
        if (percent <= 0)
            return false;

        long now = Plugin.Tick;
        if (NextDevelopmentDecisionTicks.TryGetValue(name, out long next) && now < next)
            return false;

        int interval = GenuineClientSteering.GetDevelopmentDecisionIntervalTicks(
            percent, EvalIntervalTicks);
        NextDevelopmentDecisionTicks[name] = now + interval;
        return true;
    }

    private static bool IsNavigationTargetBlocked(string name, int tileX, int tileY)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        long now = Plugin.Tick;
        for (int dx = -NavigationBlockRadiusX; dx <= NavigationBlockRadiusX; dx++)
        {
            for (int dy = -NavigationBlockRadiusY; dy <= NavigationBlockRadiusY; dy++)
            {
                string key = $"{name}|{tileX + dx}|{tileY + dy}";
                if (!NavigationBlockedUntilTicks.TryGetValue(key, out long until))
                    continue;
                if (until > now)
                    return true;
                NavigationBlockedUntilTicks.TryRemove(key, out _);
            }
        }

        return false;
    }

    private static bool IsExactNavigationTargetBlocked(string name, int tileX, int tileY)
    {
        string key = $"{name}|{tileX}|{tileY}";
        if (!NavigationBlockedUntilTicks.TryGetValue(key, out long until))
            return false;
        if (until > Plugin.Tick)
            return true;
        NavigationBlockedUntilTicks.TryRemove(key, out _);
        return false;
    }

    private enum ActResult { Ready, Started, Failed }

    internal static string? NormalizeGatherTrade(string? arg)
    {
        string value = (arg ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) return null;
        if (value.Contains("дерев") || value is "древесина" or "wood" or "tree" or "trees") return "wood";
        if (value.Contains("камен") || value is "stone" or "rock") return "stone";
        if (value.Contains("мед") || value is "copper" or "copper ore") return "copper";
        if (value.Contains("олов") || value is "tin" or "tin ore") return "tin";
        if (value.Contains("желез") || value is "iron" or "iron ore") return "iron";
        if (value.Contains("свин") || value is "lead" or "lead ore") return "lead";
        if (value.Contains("серебр") || value is "silver" or "silver ore") return "silver";
        if (value.Contains("вольфрам") || value is "tungsten" or "tungsten ore") return "tungsten";
        if (value.Contains("золот") || value is "gold" or "gold ore") return "gold";
        if (value.Contains("платин") || value is "platinum" or "platinum ore") return "platinum";
        return null;
    }

    internal static bool TryQueueManualGather(DummyPlayer dp, string requestedTrade)
    {
        Player? player = dp.TSPlayer?.TPlayer;
        if (player == null) return false;
        string? trade = NormalizeGatherTrade(requestedTrade);
        if (trade == null) return false;

        int tileType = trade switch
        {
            "wood" => TileID.Trees,
            "stone" => TileID.Stone,
            "copper" => TileID.Copper,
            "tin" => TileID.Tin,
            "iron" => TileID.Iron,
            "lead" => TileID.Lead,
            "silver" => TileID.Silver,
            "tungsten" => TileID.Tungsten,
            "gold" => TileID.Gold,
            "platinum" => TileID.Platinum,
            _ => -1,
        };
        if (tileType < 0 || !FindNearestTile(player, tileType, dp.Name, out int x, out int y))
            return false;

        string arg = GatherOrderArg(player, trade);
        if (string.IsNullOrWhiteSpace(arg)) return false;
        dp.HoldPosition = false;
        BrainHttp.SetOrder(dp.Name, "gather", x, y, arg, 900);
        return true;
    }

    internal static bool TryQueueManualFight(DummyPlayer dp, string requestedTarget)
    {
        Player? player = dp.TSPlayer?.TPlayer;
        if (player == null || Main.npc == null) return false;
        string target = (requestedTarget ?? "nearest").Trim();
        bool bossOnly = target.Equals("boss", StringComparison.OrdinalIgnoreCase);
        bool byType = int.TryParse(target, out int npcType);

        NPC? enemy = Main.npc
            .Where(IsValidCombatNpc)
            .Where(n => bossOnly ? n.boss :
                        byType ? n.type == npcType :
                        target.Length == 0 || target.Equals("nearest", StringComparison.OrdinalIgnoreCase) ||
                        n.FullName.Contains(target, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => Vector2.DistanceSquared(n.Center, player.Center))
            .FirstOrDefault();
        if (enemy == null) return false;

        string arg = BuildFightOrderArg(player, enemy);
        if (string.IsNullOrWhiteSpace(arg)) return false;
        dp.HoldPosition = false;
        BrainHttp.SetOrder(dp.Name, "fight",
            (int)(enemy.Center.X / 16f), (int)(enemy.Center.Y / 16f), arg, 900);
        return true;
    }

    /// <summary>Гибридная выдача приказывает телу: без WorldGen и серверного движения.</summary>
    internal static void HybridTick(DummyPlayer dp)
    {
        if (dp == null || !dp.Active || !dp.IsPlaying || dp.TSPlayer?.TPlayer == null) return;
        if (!Config.HybridMode) return;
        if (Plugin.Tick < dp.NeedsNextTick) return;
        dp.NeedsNextTick = Plugin.Tick + EvalIntervalTicks;

        var plr = dp.TSPlayer.TPlayer;
        string name = dp.TSPlayer.Name;
        var state = BotMemory.Get(name);

        // A dead server player is waiting for Terraria's genuine respawn flow.
        // Do not issue gather/rest/combat orders until the client is alive again.
        if (plr.dead) return;

        // A player-marked Stage 1 route owns the genuine client's movement order
        // until the route runner consumes its terminal telemetry. In particular,
        // do not replace a just-blocked goto with night rest before it is recorded.
        if (ManualRouteRunner.ControlsBot(name)) return;

        // Zero means manual-only mode: the panel applies a persistent rest order
        // once, while explicit manual commands and Stage 1 routes remain usable.
        if (Config.DevelopmentPercent <= 0) return;

        // Active work orders are stable while safe, but they must not suppress
        // emergency healing or the normal hostile-NPC response.
        var activeOrder = BrainHttp.CurrentOrder(name);
        bool hasActiveOrder = activeOrder.Seq > 0 && !BrainHttp.IsDone(name) &&
            (activeOrder.Kind is "goto" or "explore" or "gather" or "mine" or "fight" or "jump");
        bool activeWorkOrder = hasActiveOrder &&
            (activeOrder.Kind is "explore" or "gather" or "mine");
        NPC? activeOrderThreat = activeWorkOrder ? FindNearestEnemy(plr, name) : null;
        bool urgentHealing = activeWorkOrder &&
            plr.statLifeMax2 > 0 &&
            plr.statLife < plr.statLifeMax2 * LowHpFraction &&
            HasHealPotion(plr);
        bool interruptActiveWork = GenuineClientSteering.ShouldInterruptWorkOrder(
            activeOrder.Kind, activeOrderThreat != null, urgentHealing);

        if (hasActiveOrder && !interruptActiveWork)
        {
            if (activeOrder.Kind is "explore" or "gather" or "mine" or "fight")
                BrainHttp.SetOrder(name, activeOrder.Kind, activeOrder.X, activeOrder.Y, activeOrder.Arg, 900);
            return;
        }

        // A lower development level slows only the selection of new autonomous
        // goals. Existing orders above are still renewed at the normal server tick.
        if (!IsDevelopmentDecisionDue(name, Config.DevelopmentPercent)) return;

        // Reuse a threat discovered while evaluating an active work order.
        // Night rest also checks continuously for a new hostile near the player.
        NPC? priorityThreat = activeOrderThreat;
        if (priorityThreat == null && dp.NeedsAutoHold && !Main.dayTime && IsSurface(plr))
            priorityThreat = FindNearestEnemy(plr, name);

        if (dp.NeedsAutoHold)
        {
            if (Main.dayTime || !IsSurface(plr) || priorityThreat != null)
            {
                dp.HoldPosition = false;
                dp.NeedsAutoHold = false;
                dp.NeedsHoldUntil = 0;
                if (priorityThreat != null)
                    LogHybrid(name, $"rest/work interrupted by hostile npc={priorityThreat.whoAmI} type={priorityThreat.type}");
            }
            else
            {
                // Продлеваем серверный приказ ночного отдыха, пока рядом нет угроз.
                // Без этого TTL истечёт через 10 секунд.
                if (BrainHttp.SetOrder(name, "rest", 0, 0, "night", 600))
                    LogHybrid(name, "rest night: TTL refreshed");
                return;
            }
        }

        // A manual stop/afk is a rest order for the genuine client, not a simulated body hold.
        if (dp.HoldPosition && !dp.NeedsAutoHold)
        {
            BrainHttp.SetOrder(name, "rest", 0, 0, "manual-hold", 600);
            return;
        }

        if (plr.statLifeMax2 > 0 && plr.statLife < plr.statLifeMax2 * LowHpFraction)
        {
            if (HasHealPotion(plr))
            {
                // Зелье употребляется сервером: изменение HP и списание инвентаря подтверждены
                // авторитетным состоянием Terraria, а не фиктивным клиентским "rest".
                string result = BotBridge.ApplyHybridRest(dp, "heal");
                if (result.StartsWith("rest-heal", StringComparison.Ordinal))
                    LogHybrid(name, $"rest heal result={result}");
                return;
            }

            var retreatEnemy = priorityThreat ?? FindNearestEnemy(plr, name);
            if (retreatEnemy != null)
            {
                if (TryGetRetreatTarget(plr, retreatEnemy, name, out int retreatX, out int retreatY))
                {
                    if (BrainHttp.SetOrder(name, "goto", retreatX, retreatY, "retreat", RetreatHoldTicks))
                        LogHybrid(name, $"retreat from npc={retreatEnemy.whoAmI} -> ({retreatX},{retreatY})");
                }
                else
                {
                    // Нет безопасного пути — удерживаем тело, а не отправляем его в бой
                    // с критически низким HP и пустым слотом лечения.
                    if (BrainHttp.SetOrder(name, "rest", 0, 0, "afk", RetreatHoldTicks))
                        LogHybrid(name, "retreat blocked: holding position");
                }
                return;
            }
        }

        var enemy = priorityThreat ?? FindNearestEnemy(plr, name);
        if (enemy != null)
        {
            int ex = (int)(enemy.Center.X / 16f), ey = (int)(enemy.Center.Y / 16f);
            string fightArg = BuildFightOrderArg(plr, enemy);
            if (string.IsNullOrWhiteSpace(fightArg))
            {
                if (TryGetRetreatTarget(plr, enemy, name, out int retreatX, out int retreatY))
                {
                    if (BrainHttp.SetOrder(name, "goto", retreatX, retreatY, "no-weapon-retreat", RetreatHoldTicks))
                        LogHybrid(name, $"no usable weapon; retreat from npc={enemy.whoAmI} -> ({retreatX},{retreatY})");
                }
                else
                {
                    if (BrainHttp.SetOrder(name, "rest", 0, 0, "afk", RetreatHoldTicks))
                        LogHybrid(name, $"no usable weapon and no safe path from npc={enemy.whoAmI}; holding");
                }
                return;
            }

            if (BrainHttp.SetOrder(name, "fight", ex, ey, fightArg, 600))
                LogHybrid(name, $"fight npc={enemy.whoAmI} type={enemy.type} ({ex},{ey}) weapon={fightArg.Split(',')[2]} dmg={fightArg.Split(',')[3]}");
            return;
        }

        // Подбор дропа — серверная атомарная операция: так исключаем гонку двух
        // SyncItem пакетов и ложное подтверждение подбора, если сервер сохранил предмет.
        int pickedStacks = ItemHandler.PickupNearby(dp, 7f);
        if (pickedStacks > 0)
        {
            LogHybrid(name, $"pickup stacks={pickedStacks}");
            return;
        }

        if (!Main.dayTime && IsSurface(plr))
        {
            dp.HoldPosition = true;
            dp.NeedsAutoHold = true;
            dp.NeedsHoldUntil = 0; // Завершение определяется фактическим временем мира, не таймером.
            if (BrainHttp.SetOrder(name, "rest", 0, 0, "night", 600))
                LogHybrid(name, "rest night: holding until daytime");
            return;
        }

        // Do not place stations through server-side WorldGen. This runtime only
        // uses the real Terraria client for placement/movement; continue with goals
        // that do not require a missing workbench.
        if (FindNearestOre(plr, state.CurrentStage, name, out int oreX, out int oreY, out string oreTrade) &&
            TryQueueGather(name, plr, oreX, oreY, oreTrade, $"ore {oreTrade} ({oreX},{oreY})"))
            return;

        if (FindNearestWoodOrStone(plr, name, out int tx, out int ty, out string trade) &&
            TryQueueGather(name, plr, tx, ty, trade, $"gather {trade} ({tx},{ty})"))
            return;

        if (CopperUnits(plr) < 15 &&
            FindNearestTile(plr, TileID.Copper, name, out tx, out ty) &&
            TryQueueGather(name, plr, tx, ty, "copper", $"gather copper ({tx},{ty})"))
            return;

        int cx = (int)(plr.Center.X / 16f), cy = (int)(plr.Center.Y / 16f);
        bool queuedExplore = false;
        int preferredX = cx;
        int preferredY = cy;
        string worldKey = NavigationLearning.WorldKey(Main.worldName, Main.maxTilesX, Main.maxTilesY);
        IReadOnlyList<NavigationFrontierCandidate> frontiers =
            NavigationLearning.GetFrontierCandidates(name, worldKey, cx, cy);

        // Every frontier remains subject to the genuine surface graph.
        // Learned failures lower priority but never permanently forbid a route.
        foreach (NavigationFrontierCandidate frontier in frontiers.Take(32))
        {
            preferredX = frontier.X;
            preferredY = frontier.Y;
            if (!WorldGen.InWorld(preferredX, preferredY, 4) ||
                IsNavigationTargetBlocked(name, preferredX, preferredY))
            {
                NavigationLearning.RecordFrontierAttempt(
                    name, worldKey, preferredX, preferredY, routeFound: false);
                continue;
            }

            SurfaceRouteResult? exploreRoute = FindSurfaceRouteToTile(
                plr, preferredX, preferredY, horizontalRange: 28f, verticalRange: 40f);
            if (exploreRoute == null)
            {
                NavigationLearning.RecordFrontierAttempt(
                    name, worldKey, preferredX, preferredY, routeFound: false);
                continue;
            }

            queuedExplore = BrainHttp.SetOrder(
                name, "explore", preferredX, preferredY, state.CurrentStage, 900);
            if (queuedExplore)
            {
                NavigationLearning.RecordFrontierAttempt(
                    name, worldKey, preferredX, preferredY, routeFound: true);
                LogHybrid(name,
                    $"explore frontier ({preferredX},{preferredY}) score={frontier.Score:0.0} routePoints={exploreRoute.Waypoints.Count}");
            }
            break;
        }

        if (!queuedExplore &&
            BrainHttp.SetOrder(name, "rest", 0, 0, "no-reachable-explore-frontier", 300))
            LogHybrid(name,
                $"explore paused: no reachable frontier near ({preferredX},{preferredY}) after {frontiers.Count} candidates");
    }

    private static void LogHybrid(string name, string message)
    {
        if (!TryReserveHybridLog(name)) return;
        Plugin.Log($"[needs-hybrid] {name}: {message}");
    }

    internal static void LogHybridFailure(DummyPlayer dp, Exception ex)
    {
        string name = dp.TSPlayer?.Name ?? "bot";
        if (!TryReserveHybridLog(name)) return;
        Plugin.LogError($"[needs-hybrid] {name}: tick failed", ex);
    }

    private static bool TryReserveHybridLog(string name)
    {
        long now = Plugin.Tick;
        if (HybridLogTicks.TryGetValue(name, out long last) && now - last < 5 * 60) return false;
        HybridLogTicks[name] = now;
        return true;
    }

    private static bool TryQueueGather(string name, Player plr, int x, int y, string trade, string logMessage)
    {
        string arg = GatherOrderArg(plr, trade);
        if (string.IsNullOrWhiteSpace(arg))
        {
            LogHybrid(name, $"skip {trade}: no matching hotbar tool");
            return false;
        }

        if (BrainHttp.SetOrder(name, "gather", x, y, arg, 900))
            LogHybrid(name, logMessage);
        return true;
    }

    internal static string GatherOrderArg(Player plr, string trade)
    {
        bool useAxe = string.Equals(trade, "wood", StringComparison.OrdinalIgnoreCase);
        int power = 0;
        int animation = 15;
        int selectedSlot = useAxe ? 2 : 1; // Начальный набор: кирка в 1, топор в 2.
        if (plr.inventory != null)
        {
            // SelectedItem addresses only hotbar slots 0..9.
            for (int slot = 0; slot < plr.inventory.Length && slot < 10; slot++)
            {
                var item = plr.inventory[slot];
                if (item == null || item.IsAir || item.stack <= 0) continue;
                int candidatePower = useAxe ? item.axe : item.pick;
                if (candidatePower <= power) continue;
                power = candidatePower;
                animation = Math.Max(1, item.useAnimation);
                selectedSlot = slot;
            }
        }
        return power > 0 ? $"{trade}|{power}|{animation}|{selectedSlot}" : "";
    }

    internal static string BuildFightOrderArg(Player plr, NPC enemy)
    {
        Item? weapon = null;
        int weaponSlot = 0;
        int bestDamage = 0;

        if (plr.inventory != null)
        {
            for (int slot = 0; slot < plr.inventory.Length && slot < 10; slot++)
            {
                var item = plr.inventory[slot];
                if (item == null || item.IsAir || item.stack <= 0 ||
                    item.damage <= bestDamage || item.pick > 0 || item.axe > 0 || item.hammer > 0 ||
                    item.sentry || !(item.melee || item.ranged || item.magic || item.summon))
                    continue;

                bestDamage = item.damage;
                weapon = item;
                weaponSlot = slot;
            }
        }

        int damage = Math.Clamp(weapon?.damage ?? 0, 0, short.MaxValue);
        float knockback = weapon?.knockBack ?? 0f;
        int useAnimation = Math.Clamp(weapon?.useAnimation ?? 15, 1, 300);
        int crit = Math.Clamp(weapon?.crit ?? 0, 0, 100);
        if (weapon == null || damage <= 0)
            return "";

        int defense = Math.Clamp(plr.statDefense, 0, 500);
        int npcDamage = Math.Clamp(enemy.damage, 0, short.MaxValue);
        int npcWidth = Math.Clamp(enemy.width, 1, 1000);
        int npcHeight = Math.Clamp(enemy.height, 1, 1000);

        return string.Join(",",
            enemy.whoAmI.ToString(System.Globalization.CultureInfo.InvariantCulture),
            enemy.type.ToString(System.Globalization.CultureInfo.InvariantCulture),
            weaponSlot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            damage.ToString(System.Globalization.CultureInfo.InvariantCulture),
            knockback.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            useAnimation.ToString(System.Globalization.CultureInfo.InvariantCulture),
            crit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            defense.ToString(System.Globalization.CultureInfo.InvariantCulture),
            npcDamage.ToString(System.Globalization.CultureInfo.InvariantCulture),
            npcWidth.ToString(System.Globalization.CultureInfo.InvariantCulture),
            npcHeight.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static bool TryGetRetreatTarget(Player plr, NPC enemy, string name, out int targetX, out int targetY)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        int enemyX = (int)(enemy.Center.X / 16f);
        int direction = cx >= enemyX ? 1 : -1;
        if (cx == enemyX)
            direction = plr.direction >= 0 ? -1 : 1;

        // Ищем ближайшую точку на полу в направлении от врага. Не выдаём
        // приказ на координаты за границей мира или без серверного пути.
        foreach (int distance in new[] { 8, 12, 16, 20 })
        {
            int x = cx + direction * distance;
            if (!WorldGen.InWorld(x, cy, 3) || IsNavigationTargetBlocked(name, x, cy))
                continue;
            if (FindSurfaceRouteToTile(plr, x, cy, horizontalRange: 28f, verticalRange: 40f) == null)
                continue;
            targetX = x;
            targetY = cy;
            return true;
        }

        targetX = cx;
        targetY = cy;
        return false;
    }

    private static NPC? FindNearestEnemy(Player plr, string name)
    {
        NPC? result = null;
        float best = EnemyNearTiles * 16f;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var npc = Main.npc[i];
            if (!IsValidCombatNpc(npc)) continue;
            int npcTileX = (int)(npc.Center.X / 16f);
            int npcTileY = (int)(npc.Center.Y / 16f);
            if (IsExactNavigationTargetBlocked(name, npcTileX, npcTileY))
                continue;
            float distance = Vector2.Distance(npc.Center, plr.Center);
            if (distance <= best) { best = distance; result = npc; }
        }
        return result;
    }

    private static bool FindNearestOre(Player plr, string stage, string name, out int tx, out int ty, out string trade)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        tx = cx;
        ty = cy;
        trade = "";

        int bestPick = 0;
        if (plr.inventory != null)
        {
            for (int i = 0; i < plr.inventory.Length && i < 58; i++)
            {
                var item = plr.inventory[i];
                if (item != null && !item.IsAir && item.pick > bestPick)
                    bestPick = item.pick;
            }
        }

        // Сканируем квадрат один раз (старый расширяющийся цикл повторно обходил
        // одни и те же клетки) и выполняем pathfinding только для ближайших кандидатов.
        var candidates = new List<(int X, int Y, string Trade, int DistanceSquared)>();
        for (int dy = -40; dy <= 40; dy += 2)
        {
            for (int dx = -40; dx <= 40; dx += 2)
            {
                int x = cx + dx;
                int y = cy + dy;
                if (!WorldGen.InWorld(x, y, 2)) continue;

                var tile = Main.tile[x, y];
                if (tile == null || !tile.active() ||
                    !TryGetOreTrade(stage, tile.type, out string candidateTrade))
                    continue;

                if (y > cy + 15)
                {
                    int requiredPick = stage == "hardmode" ? 200 : stage == "iron_age" ? 40 : 35;
                    if (bestPick < requiredPick) continue;
                }

                candidates.Add((x, y, candidateTrade, dx * dx + dy * dy));
            }
        }

        foreach (var candidate in candidates
                     .Where(c => !IsNavigationTargetBlocked(name, c.X, c.Y))
                     .OrderBy(c => c.DistanceSquared)
                     .Take(8))
        {
            // The candidate itself is a resource tile, not a standing position.
            // Check the same interaction range using the runtime surface graph.
            if (!IsResourceReachableFromCurrentPosition(plr, candidate.X, candidate.Y))
                continue;

            tx = candidate.X;
            ty = candidate.Y;
            trade = candidate.Trade;
            return true;
        }

        return false;
    }

    private static bool TryGetOreTrade(string stage, int tileType, out string trade)
    {
        trade = tileType switch
        {
            TileID.Copper => "copper",
            TileID.Tin => "tin",
            TileID.Iron => "iron",
            TileID.Lead => "lead",
            TileID.Silver => "silver",
            TileID.Tungsten => "tungsten",
            TileID.Gold => "gold",
            TileID.Platinum => "platinum",
            TileID.Cobalt => "cobalt",
            TileID.Palladium => "palladium",
            TileID.Mythril => "mythril",
            TileID.Orichalcum => "orichalcum",
            TileID.Adamantite => "adamantite",
            TileID.Titanium => "titanium",
            _ => "",
        };
        if (trade.Length == 0) return false;
        if (stage == "wood_age")
            return trade is "copper" or "tin";
        if (stage == "copper_age")
            return trade is "copper" or "tin" or "iron" or "lead";
        return true;
    }

    private static bool FindNearestWoodOrStone(Player plr, string name, out int tx, out int ty, out string trade)
    {
        int cx = (int)(plr.Center.X / 16f), cy = (int)(plr.Center.Y / 16f);
        if (FindNearestTile(plr, TileID.Trees, name, out tx, out ty)) { trade = "wood"; return true; }
        if (FindNearestTile(plr, TileID.Stone, name, out tx, out ty)) { trade = "stone"; return true; }
        tx = cx; ty = cy; trade = ""; return false;
    }

    private static bool FindNearestTile(Player plr, int tileType, string name, out int tx, out int ty)
    {
        int cx = (int)(plr.Center.X / 16f), cy = (int)(plr.Center.Y / 16f);
        tx = cx; ty = cy;

        var candidates = new List<(int X, int Y, int DistanceSquared)>();
        // Tree trunks are one tile wide; a four-tile sample step can skip an
        // otherwise reachable tree entirely. Keep the cheaper coarse scan for stone.
        int scanStep = tileType == TileID.Trees ? 1 : 4;
        for (int dy = -60; dy <= 60; dy += scanStep)
        {
            for (int dx = -60; dx <= 60; dx += scanStep)
            {
                int x = cx + dx;
                int y = cy + dy;
                if (!WorldGen.InWorld(x, y, 2))
                    continue;

                ITile? tile = Main.tile[x, y];
                if (tile == null || !tile.active() || tile.type != tileType)
                    continue;

                candidates.Add((x, y, dx * dx + dy * dy));
            }
        }

        // One expensive surface-graph check per candidate, capped so a dense ore
        // field cannot stall the server update. A blocked nearest resource no
        // longer traps the gather order when another nearby target is reachable.
        IEnumerable<(int X, int Y, int DistanceSquared)> orderedCandidates = candidates
            .OrderBy(candidate => candidate.DistanceSquared);
        if (tileType == TileID.Trees)
        {
            // A trunk contains many consecutive Tree tiles. Test one representative
            // per X column, closest to the player's height, before trying another tree.
            orderedCandidates = candidates
                .GroupBy(candidate => candidate.X)
                .Select(group => group
                    .OrderBy(candidate => Math.Abs(candidate.Y - cy))
                    .ThenBy(candidate => candidate.DistanceSquared)
                    .First())
                .OrderBy(candidate => candidate.DistanceSquared);
        }

        foreach (var candidate in orderedCandidates
                     .Where(candidate => !IsNavigationTargetBlocked(name, candidate.X, candidate.Y))
                     .Take(8))
        {
            if (!IsResourceReachableFromCurrentPosition(plr, candidate.X, candidate.Y))
                continue;

            tx = candidate.X;
            ty = candidate.Y;
            return true;
        }

        return false;
    }

    private static bool IsResourceReachableFromCurrentPosition(Player player, int tileX, int tileY)
    {
        // Use the same integer tile rectangle Terraria uses for mining. A fixed
        // 80px square incorrectly treats the three-tile vertical range as five.
        if (TileReachMath.IsInTileInteractionRange(
            player.position.X, player.position.Y,
            player.width, player.height,
            tileX, tileY,
            Player.tileRangeX, Player.tileRangeY))
            return true;

        TileReachMath.GetCenterRangePixels(
            player.width, player.height,
            Player.tileRangeX, Player.tileRangeY,
            itemTileBoost: 0,
            out float rangeX,
            out float rangeY);

        return FindSurfaceRouteToTile(
            player, tileX, tileY,
            horizontalRange: rangeX,
            verticalRange: rangeY) != null;
    }

    private static SurfaceRouteResult? FindSurfaceRouteToTile(
        Player player, int tileX, int tileY, float horizontalRange, float verticalRange)
        => SurfaceNavigator.FindRoute(
            player,
            player.position.X,
            player.position.Y,
            player.velocity.X,
            player.velocity.Y,
            tileX * 16f + 8f,
            tileY * 16f + 8f,
            horizontalRange,
            verticalRange,
            out _,
            allowPartialFrontier: true,
            allowEngineVerifiedJumps: true);

    private sealed class StationDef
    {
        public string Key { get; }
        public string Title { get; }
        public int ItemType { get; }
        public int TileType { get; }

        public StationDef(string key, string title, int itemType, int tileType)
        {
            Key = key;
            Title = title;
            ItemType = itemType;
            TileType = tileType;
        }
    }

    private static readonly StationDef WorkBench = new("workbench", "верстак", ItemID.WorkBench, TileID.WorkBenches);
    private static readonly StationDef Furnace = new("furnace", "печь", ItemID.Furnace, TileID.Furnaces);
    private static readonly StationDef Anvil = new("anvil", "наковальня", ItemID.IronAnvil, TileID.Anvils);

    private static StationDef? StationForTile(int tileType) => tileType switch
    {
        TileID.WorkBenches => WorkBench,
        TileID.Furnaces => Furnace,
        TileID.Anvils => Anvil,
        _ => null,
    };

    /// <summary>Запомнить результат завершённой цели для анти-зацикливания.</summary>
    internal static void OnGoalFinished(DummyPlayer dp, string kind, string arg, string result)
    {
        string key = $"{kind}:{arg}".ToLowerInvariant();
        dp.LastNeedsGoal = key;
        bool ok = result == "done" || result == "reached" || result == "built" ||
                  result == "killed" || result == "ok" ||
                  result.StartsWith("built-", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(kind))
        {
            if (!ok)
            {
                dp.NeedsFailKey = key;
                dp.NeedsFailUntil = Plugin.Tick + FailBackoffTicks;
            }
            else if (dp.NeedsFailKey == key)
            {
                dp.NeedsFailKey = "";
                dp.NeedsFailUntil = 0;
            }
        }
        dp.NeedsNextTick = Plugin.Tick;

        // Событие для LLM: если бот основной — отложим до ближайшей оценки;
        // если детерминированный слой не найдёт цель, событие будет передано в BotBridge.
        if (IsPrimary(dp))
        {
            dp.NeedsPendingEvent = true;
            dp.NeedsPendingKind = kind ?? "";
            dp.NeedsPendingArg = arg ?? "";
            dp.NeedsPendingResult = result ?? "";
        }
        else
        {
            try { BotBridge.OnGoalFinished(kind, arg, result); }
            catch (Exception ex) { Plugin.LogError("[goal] OnGoalFinished failed", ex); }
        }
    }

    private static void FlushPendingEvent(DummyPlayer dp)
    {
        if (!dp.NeedsPendingEvent) return;
        string kind = dp.NeedsPendingKind;
        string arg = dp.NeedsPendingArg;
        string result = dp.NeedsPendingResult;
        dp.NeedsPendingEvent = false;
        dp.NeedsPendingKind = "";
        dp.NeedsPendingArg = "";
        dp.NeedsPendingResult = "";
        try { BotBridge.OnGoalFinished(kind, arg, result); }
        catch (Exception ex) { Plugin.LogError("[goal] OnGoalFinished failed", ex); }
    }

    // ===================== Основной выбор =====================

    private static bool Evaluate(DummyPlayer dp, Player plr)
    {
        string name = dp.TSPlayer?.Name ?? "bot";
        var state = BotMemory.Get(name);

        // Подбираем дроп рядом (например, слизь после боя) перед оценкой потребностей.
        try { ItemHandler.PickupNearby(dp, 6f); } catch { }

        // 1. Здоровье ниже 35%: зелье → лечение; нет зелья и враги рядом → отступление.
        if (plr.statLifeMax2 > 0 && plr.statLife < plr.statLifeMax2 * LowHpFraction)
        {
            if (HasHealPotion(plr))
            {
                string res = BotBridge.ApplyPlanAction("REST", "heal", null, "", "needs");
                if (res == "rest-heal")
                    return true;
            }
            else if (HasEnemyNear(plr, EnemyNearTiles))
            {
                string res = BotBridge.ApplyPlanAction("REST", "retreat", null, "", "needs");
                if (res.StartsWith("rest-", StringComparison.Ordinal))
                {
                    HoldAuto(dp, RetreatHoldTicks);
                    return true;
                }
            }
        }

        // 2. Ночь + поверхность + слабая экипировка → домой (home) или на спавн.
        if (!Main.dayTime && IsSurface(plr) && IsWeakEquipment(plr))
        {
            HandleNightHome(dp, plr, name);
            return true;
        }

        // 3. Авто-экипировка лучшего оружия/кирки/топора из инвентаря.
        bool equipChanged = AutoEquip(dp, plr);

        // 4. Прогрессия стадий: чеклист станций и добыча/крафт ресурсов.
        if (TryProgression(dp, plr, state, name)) return true;

        // 5. Иначе — взвешенный детерминированный выбор из доступных целей мира.
        if (TryAvailableGoal(dp, plr, state)) return true;

        return equipChanged;
    }

    // ===================== Приоритет 1: выживание =====================

    private static bool HasHealPotion(Player plr)
    {
        if (plr.inventory == null) return false;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            if (it.healLife > 0) return true;
        }
        return false;
    }

    private static bool HasEnemyNear(Player plr, float tiles)
    {
        float maxDist = tiles * 16f;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var n = Main.npc[i];
            if (!IsValidCombatNpc(n)) continue;
            if (Vector2.Distance(n.Center, plr.Center) <= maxDist) return true;
        }
        return false;
    }

    // ===================== Приоритет 2: ночёвка =====================

    private static bool IsSurface(Player plr)
    {
        int ty = (int)(plr.position.Y / 16f);
        return !plr.ZoneSkyHeight && !plr.ZoneUnderworldHeight && ty <= Main.worldSurface + 2;
    }

    private static bool IsWeakEquipment(Player plr)
    {
        int bestDmg = 0;
        if (plr.inventory != null)
        {
            for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
            {
                var it = plr.inventory[i];
                if (it == null || it.IsAir || it.stack <= 0) continue;
                if (it.damage <= bestDmg) continue;
                if (it.pick > 0 || it.axe > 0 || it.hammer > 0) continue;
                if (it.sentry) continue;
                if (it.summon && !it.noMelee && it.useStyle == 1) continue;
                if (!(it.melee || it.ranged || it.magic || it.summon)) continue;
                bestDmg = it.damage;
            }
        }
        bool hasArmor = false;
        if (plr.armor != null)
        {
            for (int i = 0; i < 3 && i < plr.armor.Length; i++)
            {
                var a = plr.armor[i];
                if (a != null && !a.IsAir) { hasArmor = true; break; }
            }
        }
        return !hasArmor || bestDmg < 10;
    }

    private static void HandleNightHome(DummyPlayer dp, Player plr, string name)
    {
        int hx, hy;
        if (BotMemory.TryGetPlace(name, "home", out var place) &&
            WorldGen.InWorld(place.X, place.Y, 3))
        {
            hx = place.X;
            hy = place.Y;
        }
        else
        {
            hx = Main.spawnTileX;
            hy = Main.spawnTileY;
        }

        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        if (Math.Abs(cx - hx) <= 4 && Math.Abs(cy - hy) <= 5)
        {
            HoldAuto(dp, AutoHoldTicks);
            return;
        }

        string key = $"goto:{hx},{hy}";
        if (!IsBackedOff(dp, key))
        {
            string res = BotBridge.ApplyPlanAction("GOTO", $"{hx},{hy}", null, "", "needs");
            if (res == "goal-goto")
            {
                Plugin.Log($"[needs] {name}: night home -> goto ({hx},{hy})");
                return;
            }
        }
        // Если дойти не вышло — пережидаем ночь на месте.
        HoldAuto(dp, AutoHoldTicks);
    }

    private static void HoldAuto(DummyPlayer dp, int ticks)
    {
        dp.HoldPosition = true;
        dp.NeedsAutoHold = true;
        dp.NeedsHoldUntil = Plugin.Tick + ticks;
    }

    // ===================== Приоритет 3: авто-экипировка =====================

    private static bool AutoEquip(DummyPlayer dp, Player plr)
    {
        var inv = plr.inventory;
        if (inv == null) return false;
        string name = dp.TSPlayer?.Name ?? "bot";
        bool changed = false;

        // Оружие — в слот 0 (WeaponSlot).
        int weaponSlot = FindBestWeaponSlot(inv);
        if (weaponSlot >= 0)
        {
            if (weaponSlot != 0 && SwapSlots(dp, plr, weaponSlot, 0))
            {
                Plugin.Log($"[needs] {name}: equipped weapon slot {weaponSlot}->0 type={plr.inventory[0].type}");
                changed = true;
            }
            if (dp.WeaponSlot != 0)
            {
                dp.WeaponSlot = 0;
                changed = true;
            }
        }

        // Кирка — в слот 1.
        int pickSlot = FindBestToolSlot(inv, true);
        if (pickSlot >= 0 && pickSlot != 1)
        {
            if (SwapSlots(dp, plr, pickSlot, 1))
            {
                Plugin.Log($"[needs] {name}: equipped pickaxe slot {pickSlot}->1 power={plr.inventory[1].pick}");
                pickSlot = 1;
                changed = true;
            }
        }

        // Топор — в слот 2; если тот же инструмент уже кирка/топор, не двигаем.
        int axeSlot = FindBestToolSlot(plr.inventory, false);
        if (axeSlot >= 0 && axeSlot != pickSlot && axeSlot != 2)
        {
            if (SwapSlots(dp, plr, axeSlot, 2))
            {
                Plugin.Log($"[needs] {name}: equipped axe slot {axeSlot}->2 power={plr.inventory[2].axe}");
                changed = true;
            }
        }

        return changed;
    }

    private static int FindBestWeaponSlot(Item[] inv)
    {
        int best = -1, bestDamage = -1;
        int limit = Math.Min(58, inv.Length);
        for (int i = 0; i < limit; i++)
        {
            var it = inv[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            if (it.damage <= 0) continue;
            if (it.pick > 0 || it.axe > 0 || it.hammer > 0) continue;
            if (it.sentry) continue;
            if (it.summon && !it.noMelee && it.useStyle == 1) continue;
            if (!(it.melee || it.ranged || it.magic || it.summon)) continue;
            if (it.damage > bestDamage)
            {
                bestDamage = it.damage;
                best = i;
            }
        }
        return best;
    }

    private static int FindBestToolSlot(Item[] inv, bool pick)
    {
        int best = -1, bestPower = 0;
        int limit = Math.Min(58, inv.Length);
        for (int i = 0; i < limit; i++)
        {
            var it = inv[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            int p = pick ? it.pick : it.axe;
            if (p <= 0) continue;
            if (p > bestPower)
            {
                bestPower = p;
                best = i;
            }
        }
        return best;
    }

    private static bool SwapSlots(DummyPlayer dp, Player plr, int a, int b)
    {
        if (a == b || plr.inventory == null) return false;
        if (a < 0 || b < 0 || a >= plr.inventory.Length || b >= plr.inventory.Length) return false;
        var ia = plr.inventory[a];
        var ib = plr.inventory[b];
        if (ia == null || ib == null) return false;

        try
        {
            var copyA = ia.Clone();
            var copyB = ib.Clone();
            var ra = new PlayerItemSlotID.SlotReference(plr, a);
            ra.Item = copyB;
            var rb = new PlayerItemSlotID.SlotReference(plr, b);
            rb.Item = copyA;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[needs] swap slots {a}<->{b} failed", ex);
            return false;
        }

        var na = plr.inventory[a];
        var nb = plr.inventory[b];
        if (na != null) InventoryUtil.SyncSlot(dp, a, na.type, na.stack, (byte)na.prefix);
        if (nb != null) InventoryUtil.SyncSlot(dp, b, nb.type, nb.stack, (byte)nb.prefix);
        return true;
    }

    // ===================== Приоритет 4: прогрессия/станции =====================

    private static bool TryProgression(DummyPlayer dp, Player plr, BotState state, string name)
    {
        // Таблица: дерево → верстак → камень → печь → медь → железо (наковальня).
        // Неудача одного пункта не блокирует следующие: иначе чеклист застревает навсегда.
        var wb = EnsureStation(dp, plr, state, name, WorkBench, 0);
        if (wb == ActResult.Started) return true;

        var fr = EnsureStation(dp, plr, state, name, Furnace, 0);
        if (fr == ActResult.Started) return true;

        if (state.CurrentStage == "copper_age" && CopperUnits(plr) < 15)
        {
            if (TryStartGather(dp, plr, "copper")) return true;
        }

        var an = EnsureStation(dp, plr, state, name, Anvil, 0);
        if (an == ActResult.Started) return true;
        return false;
    }

    private static int CopperUnits(Player plr)
    {
        return ItemHandler.CountInInventory(plr, ItemID.CopperOre)
             + ItemHandler.CountInInventory(plr, ItemID.TinOre)
             + ItemHandler.CountInInventory(plr, ItemID.CopperBar)
             + ItemHandler.CountInInventory(plr, ItemID.TinBar);
    }

    private static ActResult EnsureStation(DummyPlayer dp, Player plr, BotState state, string name, StationDef def, int depth)
    {
        if (depth > MaxCraftDepth) return ActResult.Failed;

        if (FindNearbyTile(plr, def.TileType, StationUseRadius))
        {
            RefreshAdj(plr, def.TileType);
            return ActResult.Ready;
        }

        if (HasItem(plr, def.ItemType))
        {
            if (TryPlaceStation(dp, plr, name, def))
            {
                if (FindNearbyTile(plr, def.TileType, StationUseRadius))
                    RefreshAdj(plr, def.TileType);
                return ActResult.Ready;
            }
            return ActResult.Failed;
        }

        if (FindRecordedStation(name, def, out int rx, out int ry))
        {
            int cx = (int)(plr.Center.X / 16f);
            int cy = (int)(plr.Center.Y / 16f);
            if (Math.Abs(cx - rx) + Math.Abs(cy - ry) <= StationUseRadius + 2 &&
                FindNearbyTile(plr, def.TileType, StationUseRadius + 3))
            {
                RefreshAdj(plr, def.TileType);
                return ActResult.Ready;
            }
            string key = $"goto:{rx},{ry}";
            if (!IsBackedOff(dp, key))
            {
                string res = BotBridge.ApplyPlanAction("GOTO", $"{rx},{ry}", null, "", "needs");
                if (res == "goal-goto")
                {
                    Plugin.Log($"[needs] {name}: return to {def.Key} ({rx},{ry})");
                    return ActResult.Started;
                }
            }
            return ActResult.Failed;
        }

        bool started;
        bool handled = TryCraftItem(dp, plr, state, name, def.ItemType, depth, out started);
        if (handled && started) return ActResult.Started;
        if (handled) return ActResult.Ready;
        return ActResult.Failed;
    }

    private static bool TryCraftItem(DummyPlayer dp, Player plr, BotState state, string name, int itemType, int depth, out bool started)
    {
        started = false;
        if (depth > MaxCraftDepth) return false;

        var recipe = FindRecipeFor(itemType, plr);
        if (recipe == null) return false;

        int reqTile = recipe.requiredTile;
        if (reqTile > 0)
        {
            bool near = reqTile < plr.adjTile.Length && plr.adjTile[reqTile];
            if (!near && FindNearbyTile(plr, reqTile, StationUseRadius))
            {
                RefreshAdj(plr, reqTile);
                near = true;
            }
            if (!near)
            {
                var stDef = StationForTile(reqTile);
                if (stDef == null) return false;
                var sr = EnsureStation(dp, plr, state, name, stDef, depth + 1);
                if (sr == ActResult.Started) { started = true; return true; }
                if (sr != ActResult.Ready) return false;
            }
            if (reqTile < plr.adjTile.Length) plr.adjTile[reqTile] = true;
        }

        var missing = GetMissing(recipe, plr);
        if (missing.Count == 0)
        {
            string itemName = SafeItemName(itemType);
            if (string.IsNullOrEmpty(itemName)) return false;
            string res = BotBridge.ApplyPlanAction("CRAFT", itemName, null, "", "needs");
            Plugin.Log($"[needs] {name}: craft '{itemName}' type={itemType} depth={depth} result={res}");
            if (res == "ok")
            {
                started = true;
                return true;
            }
            return false;
        }

        foreach (var m in missing)
        {
            string? trade = TradeForItem(m.Type);
            if (trade != null)
            {
                if (TryStartGather(dp, plr, trade))
                {
                    started = true;
                    return true;
                }
                continue;
            }

            bool subStarted;
            if (TryCraftItem(dp, plr, state, name, m.Type, depth + 1, out subStarted))
            {
                if (subStarted)
                {
                    started = true;
                    return true;
                }
            }

            if (m.Type == ItemID.Gel && TryHuntNearestEnemy(dp, plr, out subStarted))
            {
                started = subStarted;
                return true;
            }
        }
        return false;
    }

    private static Recipe? FindRecipeFor(int itemType, Player plr)
    {
        Recipe? best = null;
        int bestScore = int.MaxValue;
        for (int i = 0; i < Main.recipe.Length; i++)
        {
            var r = Main.recipe[i];
            if (r == null || r.createItem == null || r.createItem.type != itemType) continue;
            if (r.needWater || r.needHoney || r.needLava) continue;
            int missing = CountMissing(r, plr);
            int score = missing * 100 + (r.requiredTile > 0 ? 5 : 0);
            if (score < bestScore)
            {
                bestScore = score;
                best = r;
            }
        }
        return best;
    }

    private static List<(int Type, int Need, int Have)> GetMissing(Recipe recipe, Player plr)
    {
        var need = new Dictionary<int, int>();
        if (recipe.requiredItem != null)
        {
            foreach (var req in recipe.requiredItem)
            {
                if (req == null || req.IsAir || req.stack <= 0) continue;
                if (!need.ContainsKey(req.type)) need[req.type] = 0;
                need[req.type] += req.stack;
            }
        }
        var list = new List<(int Type, int Need, int Have)>();
        foreach (var kv in need)
        {
            int have = ItemHandler.CountInInventory(plr, kv.Key);
            if (have < kv.Value) list.Add((kv.Key, kv.Value, have));
        }
        return list;
    }

    private static int CountMissing(Recipe recipe, Player plr)
    {
        int missing = 0;
        var need = new Dictionary<int, int>();
        if (recipe.requiredItem != null)
        {
            foreach (var req in recipe.requiredItem)
            {
                if (req == null || req.IsAir || req.stack <= 0) continue;
                if (!need.ContainsKey(req.type)) need[req.type] = 0;
                need[req.type] += req.stack;
            }
        }
        foreach (var kv in need)
            if (ItemHandler.CountInInventory(plr, kv.Key) < kv.Value) missing++;
        return missing;
    }

    private static string? TradeForItem(int itemType) => itemType switch
    {
        ItemID.Wood => "wood",
        ItemID.StoneBlock => "stone",
        ItemID.CopperOre => "copper",
        ItemID.IronOre => "iron",
        ItemID.SilverOre => "silver",
        ItemID.GoldOre => "gold",
        _ => null,
    };

    private static bool HasItem(Player plr, int itemType) => ItemHandler.CountInInventory(plr, itemType) > 0;

    private static bool TryStartGather(DummyPlayer dp, Player plr, string trade)
    {
        string key = $"gather:{trade}";
        if (IsBackedOff(dp, key)) return false;
        string res = BotBridge.ApplyPlanAction("GATHER", trade, null, "", "needs");
        if (res == "goal-gather")
        {
            string name = dp.TSPlayer?.Name ?? "bot";
            Plugin.Log($"[needs] {name}: gather '{trade}' for progression");
            return true;
        }
        return false;
    }

    private static bool TryHuntNearestEnemy(DummyPlayer dp, Player plr, out bool started)
    {
        started = false;
        if (!HasEnemyNear(plr, 45f)) return false;
        if (IsBackedOff(dp, "fight:nearest")) return false;
        string res = BotBridge.ApplyPlanAction("FIGHT", "nearest", null, "", "needs");
        started = res == "goal-fight";
        return started;
    }

    private static bool FindRecordedStation(string name, StationDef def, out int x, out int y)
    {
        x = y = 0;
        if (!BotMemory.TryGetPlace(name, def.Key, out var place)) return false;
        if (!WorldGen.InWorld(place.X, place.Y, 5)) return false;
        if (!HasTileNear(place.X, place.Y, def.TileType, 3)) return false;
        x = place.X;
        y = place.Y;
        return true;
    }

    private static bool FindNearbyTile(Player plr, int tileType, int radius)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        return HasTileNear(cx, cy, tileType, radius);
    }

    private static bool HasTileNear(int cx, int cy, int tileType, int radius)
    {
        int x0 = Math.Max(1, cx - radius), x1 = Math.Min(Main.maxTilesX - 2, cx + radius);
        int y0 = Math.Max(1, cy - radius), y1 = Math.Min(Main.maxTilesY - 2, cy + radius);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var t = Main.tile[x, y];
                if (t != null && t.active() && t.type == tileType) return true;
            }
        }
        return false;
    }

    private static void RefreshAdj(Player plr, int tileType)
    {
        try { plr.AdjTiles(); } catch { }
        if (tileType > 0 && plr.adjTile != null && tileType < plr.adjTile.Length)
            plr.adjTile[tileType] = true;
    }

    private static bool TryPlaceStation(DummyPlayer dp, Player plr, string name, StationDef def)
    {
        if (plr.inventory == null) return false;
        int tileType = def.TileType;
        int style = 0;
        bool found = false;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0 || it.type != def.ItemType) continue;
            if (it.createTile > 0) tileType = it.createTile;
            style = it.placeStyle;
            found = true;
            break;
        }
        if (!found) return false;

        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        int feetY = (int)((plr.position.Y + plr.height) / 16f);
        var candidates = new List<(int X, int Y, int Dist)>();

        for (int dx = -6; dx <= 6; dx++)
        {
            int x = cx + dx;
            if (x < 5 || x > Main.maxTilesX - 6) continue;
            for (int gy = feetY - 1; gy <= feetY + 5; gy++)
            {
                if (gy < 2 || gy >= Main.maxTilesY - 2) break;
                var ground = Main.tile[x, gy];
                if (ground == null || !ground.active()) continue;
                if (!Main.tileSolid[ground.type] || Main.tileSolidTop[ground.type]) continue;

                int py = gy - 1;
                if (!WorldGen.InWorld(x, py, 1)) break;
                var cell = Main.tile[x, py];
                if (cell == null || cell.active()) break;
                if (cell.liquid > 8 && cell.liquidType() == 1) break;
                if (x == cx && (py == cy || py == cy - 1)) break;

                int dist = Math.Abs(x - cx) + Math.Abs(py - cy);
                if (dist <= 5) candidates.Add((x, py, dist));
                break;
            }
        }

        foreach (var cand in candidates.OrderBy(c => c.Dist).ThenBy(c => c.X))
        {
            int x = cand.X, py = cand.Y;
            var cell = Main.tile[x, py];
            if (cell == null || cell.active()) continue;
            bool lavaNear = false;
            foreach (var (ox, oy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int nx = x + ox, ny = py + oy;
                if (WorldGen.InWorld(nx, ny, 1))
                {
                    var nt = Main.tile[nx, ny];
                    if (nt != null && nt.liquid > 8 && nt.liquidType() == 1) { lavaNear = true; break; }
                }
            }
            if (lavaNear) continue;

            bool ok;
            try { ok = WorldGen.PlaceObject(x, py, tileType, false, style); }
            catch (Exception ex)
            {
                Plugin.LogError($"[needs] PlaceObject ({x},{py}) type={tileType} failed", ex);
                continue;
            }
            if (!ok) continue;
            if (!HasTileNear(x, py, tileType, 3)) continue;

            if (!InventoryUtil.Consume(dp, plr, def.ItemType, 1))
            {
                Plugin.Log($"[needs] {name}: placed {def.Key} but failed to consume item {def.ItemType}");
                return false;
            }
            try { TSPlayer.All.SendTileSquareCentered(x, py, 5); } catch { }
            RefreshAdj(plr, def.TileType);
            BotMemory.SetPlace(name, def.Key, x, py, "needs");
            BotMemory.AddDiary(name, "needs", $"placed {def.Key} at ({x},{py})");
            BotMemory.Save(name);
            Plugin.Log($"[needs] {name}: placed {def.Title} ({def.Key}) at ({x},{py}) tileType={tileType} style={style}");
            return true;
        }
        return false;
    }

    private static string SafeItemName(int type)
    {
        try { return Lang.GetItemNameValue(type) ?? ""; }
        catch { return ""; }
    }

    // ===================== Приоритет 5: доступные цели =====================

    private static bool TryAvailableGoal(DummyPlayer dp, Player plr, BotState state)
    {
        var snap = WorldSnapshot.Collect(dp, state, null);
        var goals = snap.AvailableGoals;
        if (goals == null || goals.Count == 0) return false;

        var candidates = new List<(string Goal, int Weight)>();
        foreach (var g in goals)
        {
            if (string.IsNullOrWhiteSpace(g)) continue;
            string key = GoalKey(g);
            if (IsBackedOff(dp, key)) continue;
            int w = WeightFor(g, dp, state);
            if (w > 0) candidates.Add((g, w));
        }
        if (candidates.Count == 0) return false;

        int total = 0;
        foreach (var c in candidates) total += c.Weight;
        if (total <= 0) return false;

        uint seed = unchecked((uint)(Plugin.Tick / EvalIntervalTicks) * 2654435761u
                             + (uint)(dp.PlayerSlot + 1) * 40503u);
        int roll = (int)(seed % (uint)total);
        string picked = candidates[0].Goal;
        foreach (var c in candidates)
        {
            roll -= c.Weight;
            if (roll < 0) { picked = c.Goal; break; }
        }

        var parts = picked.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        string fn = parts[0].ToUpperInvariant();
        string arg = parts.Length > 1 ? parts[1].Trim() : "";
        string res = BotBridge.ApplyPlanAction(fn, arg, null, "", "needs");
        string name = dp.TSPlayer?.Name ?? "bot";
        Plugin.Log($"[needs] {name}: available goal '{picked}' result={res}");
        return res.StartsWith("goal-", StringComparison.Ordinal) || res == "ok";
    }

    private static string GoalKey(string goal)
    {
        var parts = goal.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        string fn = parts[0].ToLowerInvariant();
        string arg = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "";
        return $"{fn}:{arg}";
    }

    private static int WeightFor(string goal, DummyPlayer dp, BotState state)
    {
        var parts = goal.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return 0;
        string fn = parts[0].ToUpperInvariant();
        string arg = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "";
        int w = fn switch
        {
            "GATHER" => 4,
            "FIGHT" => arg == "boss" ? 1 : 3,
            "EXPLORE" => 2,
            "BUILD" => 1,
            _ => 1,
        };
        string stageRes = state.CurrentStage switch
        {
            "wood_age" => "wood",
            "copper_age" => "copper",
            "iron_age" => "iron",
            _ => "",
        };
        if (fn == "GATHER" && stageRes.Length > 0 && arg == stageRes) w += 3;
        if (GoalKey(goal) == dp.LastNeedsGoal) w = Math.Max(1, w / 2);
        return w;
    }

    // ===================== Служебное =====================

    private static bool IsBackedOff(DummyPlayer dp, string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        if (dp.NeedsFailKey != key) return false;
        if (Plugin.Tick >= dp.NeedsFailUntil)
        {
            dp.NeedsFailKey = "";
            return false;
        }
        return true;
    }

    private static bool IsPrimary(DummyPlayer dp)
    {
        var fakes = Plugin.Fakes;
        if (fakes == null) return false;
        for (int i = 0; i < fakes.Length; i++)
        {
            var f = fakes[i];
            if (f == null || !f.Active || !f.IsPlaying) continue;
            if (f.TSPlayer == null || !f.TSPlayer.Active) continue;
            return ReferenceEquals(f, dp);
        }
        return false;
    }
}
