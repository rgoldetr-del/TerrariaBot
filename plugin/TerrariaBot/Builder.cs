using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;
using static FakePlayer.TileUtil;

namespace FakePlayer;

/// Примечание.
/// Строительство (задача 4): примитив PlaceBlock + шаблоны pillar / bridge / wall / torch.
/// Выполняется детерминированно как цель GoalKind="build" (Drive вызывается из GoalDriver.Drive).
/// Примечание.
internal static class Builder
{
    private const float ReachTiles = 5.0f;
    private const int MaxPillar = 10;

    internal static void Reset(DummyPlayer dp)
    {
        dp.BuildKind = null;
        dp.BuildStage = 0;
        dp.BuildTries = 0;
        dp.BuildCount = 0;
        dp.BuildGroundY = 0;
        dp.BuildDir = 1;
        dp.BuildTargetX = -1;
        dp.BuildTargetY = -1;
    }

    private static string Normalize(string? arg)
    {
        var a = (arg ?? "").Trim().ToLowerInvariant();
        if (a.Length == 0) return "";
        if (a.Contains("pillar") || a.Contains("столб") || a.Contains("выбер") || a.Contains("вылез") || a.Contains("выбрат")) return "pillar";
        if (a.Contains("bridge") || a.Contains("мост")) return "bridge";
        if (a.Contains("wall") || a.Contains("стен") || a.Contains("закрой") || a.Contains("загород")) return "wall";
        if (a.Contains("torch") || a.Contains("факел") || a.Contains("свет") || a.Contains("освет")) return "torch";
        return "";
    }

    internal static string Start(DummyPlayer dp, BotState state, string arg)
    {
        var plr = dp.TSPlayer?.TPlayer;
        if (plr == null) return "no-player";
        string kind = Normalize(arg);
        if (kind.Length == 0)
        {
            BotBridge.Reply(dp, "Формат: pillar (выбраться) | bridge (мост) | wall (стена) | torch (факелы).");
            return $"build-bad-arg:{arg}";
        }

        int dir = plr.direction >= 0 ? 1 : -1;
        var a = (arg ?? "").ToLowerInvariant();
        if (a.Contains("left") || a.Contains("влево")) dir = -1;
        else if (a.Contains("right") || a.Contains("вправо")) dir = 1;

        GoalDriver.Set(dp, "build", kind);
        dp.BuildKind = kind;
        dp.BuildDir = dir;
        dp.BuildCount = 0;
        dp.BuildStage = 0;
        dp.BuildTries = 0;
        dp.BuildTargetX = -1;
        dp.BuildTargetY = -1;

        state.CurrentGoal = $"build:{kind}";
        state.GoalProgress = 0f;
        string name = dp.TSPlayer?.Name ?? "bot";
        BotMemory.AddDiary(name, "build", $"start {kind} dir={dir}");
        BotMemory.Save(name);

        switch (kind)
        {
            case "pillar": BotBridge.Reply(dp, "Выбираюсь наверх."); break;
            case "bridge": BotBridge.Reply(dp, "Строю мост."); break;
            case "wall": BotBridge.Reply(dp, "Строю стену."); break;
            case "torch": BotBridge.Reply(dp, "Ставлю факелы."); break;
        }
        Plugin.Log($"[build] {name} start kind={kind} dir={dir}");
        return $"goal-build:{kind}";
    }

    // ===== примитивы =====

    private static int GroundRow(Player plr, int cx)
    {
        int start = (int)((plr.position.Y + plr.height + 2f) / 16f);
        for (int y = start; y >= start - 3; y--)
        {
            if (!WorldGen.InWorld(cx, y, 1)) continue;
            var t = Main.tile[cx, y];
            if (t != null && t.active() && Main.tileSolid[t.type] && !Main.tileSolidTop[t.type]) return y;
        }
        return start;
    }

    private static bool FindBlock(Player plr, out int itemId, out int tileType, out int style)
    {
        itemId = 0; tileType = 0; style = 0;
        if (plr.inventory == null) return false;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            int ct = it.createTile;
            if (ct < 0 || ct >= TileID.Count) continue;
            if (!Main.tileSolid[ct] || Main.tileSolidTop[ct]) continue;
            itemId = it.type; tileType = ct; style = it.placeStyle;
            return true;
        }
        return false;
    }

    private static bool FindItemByTile(Player plr, int wantedTile, out int itemId, out int tileType, out int style)
    {
        itemId = 0; tileType = 0; style = 0;
        if (plr.inventory == null) return false;
        for (int i = 0; i < 58 && i < plr.inventory.Length; i++)
        {
            var it = plr.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            if (it.createTile != wantedTile) continue;
            itemId = it.type; tileType = it.createTile; style = it.placeStyle;
            return true;
        }
        return false;
    }

    internal static bool PlaceBlock(DummyPlayer dp, Player plr, int x, int y, int itemId, int tileType, int style, out string err)
    {
        err = "";
        if (!WorldGen.InWorld(x, y, 1)) { err = "out-of-world"; return false; }
        var t = Main.tile[x, y];
        if (t == null) { err = "no-tile"; return false; }
        if (t.active()) { err = "occupied"; return false; }
        if (IsLava(t)) { err = "lava"; return false; }
        // не строим вплотную к лаве
        (int dx, int dy)[] near = { (1, 0), (-1, 0), (0, 1), (0, -1) };
        foreach (var (ox, oy) in near)
        {
            int nx = x + ox, ny = y + oy;
            if (WorldGen.InWorld(nx, ny, 1) && IsLava(Main.tile[nx, ny])) { err = "lava-near"; return false; }
        }

        var target = new Vector2(x * 16 + 8, y * 16 + 8);
        float distTiles = Vector2.Distance(plr.Center, target) / 16f;
        if (distTiles > ReachTiles) { err = $"too-far:{distTiles:0.0}t"; return false; }

        if (ItemHandler.CountInInventory(plr, itemId) <= 0) { err = "no-item"; return false; }

        bool ok;
        try { ok = WorldGen.PlaceTile(x, y, tileType, false, true, -1, style); }
        catch (Exception ex) { Plugin.LogError($"[build] PlaceTile ({x},{y}) type={tileType} failed", ex); err = "exception"; return false; }

        if (!ok || Main.tile[x, y] == null || !Main.tile[x, y].active())
        {
            err = "place-failed";
            return false;
        }

        if (!InventoryUtil.Consume(dp, plr, itemId, 1)) { err = "consume-failed"; return false; }
        TSPlayer.All.SendTileSquareCentered(x, y, 2);
        string itemName = SafeItemName(itemId);
        Plugin.Log($"[build] {dp.TSPlayer?.Name} place tile=({x},{y}) type={tileType} item='{itemName}' left={ItemHandler.CountInInventory(plr, itemId)} dist={distTiles:0.0}t");
        return true;
    }

    private static string SafeItemName(int type)
    {
        try { return Lang.GetItemNameValue(type) ?? $"item#{type}"; }
        catch { return $"item#{type}"; }
    }

    private static bool SolidAt(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 1)) return false;
        var t = Main.tile[x, y];
        return t != null && t.active() && Main.tileSolid[t.type] && !Main.tileSolidTop[t.type];
    }

    /// <summary>Можно ли выйти из ямы вбок: рядом (по центру тела) свободно и есть пол.</summary>
    private static bool CanExitHorizontally(Player plr)
    {
        int cx = (int)(plr.Center.X / 16f);
        int cy = (int)(plr.Center.Y / 16f);
        foreach (int dir in new[] { -1, 1 })
        {
            int nx = cx + dir;
            bool bodyFree = !SolidAt(nx, cy);
            bool headFree = !SolidAt(nx, cy - 1);
            bool floor = SolidAt(nx, cy + 1);
            if (bodyFree && headFree && floor) return true;
        }
        return false;
    }

    // ===== Drive (вызывается каждый DoWork, пока GoalKind == "build") =====

    internal static void Drive(DummyPlayer dp, Player plr, ref Vector2 tarPos)
    {
        tarPos = plr.Center;
        switch (dp.BuildKind)
        {
            case "pillar": DrivePillar(dp, plr); break;
            case "bridge": DriveBridge(dp, plr, ref tarPos); break;
            case "wall": DriveWall(dp, plr); break;
            case "torch": DriveTorch(dp, plr); break;
            default: GoalDriver.Finish(dp, "Не знаю такой постройки.", "bad-kind"); break;
        }
    }

    private static void DrivePillar(DummyPlayer dp, Player plr)
    {
        int cx = (int)(plr.Center.X / 16f);
        dp.BuildTries++;

        if (dp.BuildStage == 0)
        {
            // Начало: проверяем, в яме ли мы, и прыгаем.
            if (dp.BuildCount == 0 && dp.BuildTries <= 2)
            {
                if (CanExitHorizontally(plr))
                {
                    GoalDriver.Finish(dp, "Я не в яме — выбираться некуда.", "not-in-pit");
                    return;
                }
                dp.BuildGroundY = GroundRow(plr, cx);
                dp.BuildTries = 2;
            }
            dp.JumpFrames = 8;
            dp.BuildStage = 1;
            dp.BuildTries = 0;
            return;
        }

        if (dp.BuildStage == 1)
        {
            // Ждём подъёма хотя бы на ~1.5 тайла и ставим блок под ноги.
            float bottom = plr.position.Y + plr.height;
            if (bottom + 24f >= dp.BuildGroundY * 16f)
            {
                if (dp.BuildTries > 25)
                {
                    GoalDriver.Finish(dp, "Не могу запрыгнуть для столба.", "pillar-no-jump");
                    return;
                }
                return;
            }
            int ty = (int)((bottom + 2f) / 16f);
            if (SolidAt(cx, ty))
            {
                // уже есть опора под ногами — приземлились
                dp.BuildStage = 2;
                return;
            }
            if (!FindBlock(plr, out int itemId, out int tileType, out int style))
            {
                GoalDriver.Finish(dp, "Кончились блоки для столба.", "no-blocks");
                return;
            }
            if (PlaceBlock(dp, plr, cx, ty, itemId, tileType, style, out string err))
            {
                dp.BuildCount++;
                dp.JumpFrames = 0;
                dp.BuildStage = 2;
                dp.BuildTries = 0;
            }
            else
            {
                Plugin.Log($"[build] pillar place failed at ({cx},{ty}) err={err}");
                dp.BuildStage = 2;
                dp.BuildTries = 0;
            }
            return;
        }

        // Stage 2: ждём приземления на поставленный блок.
        float b2 = plr.position.Y + plr.height;
        int groundRow = (int)((b2 + 4f) / 16f);
        if (plr.velocity.Y >= 0 && SolidAt(cx, groundRow))
        {
            if (groundRow < dp.BuildGroundY)
            {
                dp.BuildGroundY = groundRow;
            }
            dp.BuildTries++;
            if (dp.BuildCount >= MaxPillar)
            {
                GoalDriver.Finish(dp, $"Выбрался: поставил {dp.BuildCount} блоков.", "built");
                return;
            }
            if (CanExitHorizontally(plr))
            {
                GoalDriver.Finish(dp, $"Выбрался: поставил {dp.BuildCount} блоков.", "built");
                return;
            }
            dp.BuildStage = 0;
            dp.BuildTries = 0;
            return;
        }
        if (dp.BuildTries > 40)
        {
            GoalDriver.Finish(dp, $"Столб: поставил {dp.BuildCount} блоков (таймаут).", "timeout");
        }
    }

    private static void DriveBridge(DummyPlayer dp, Player plr, ref Vector2 tarPos)
    {
        int cx = (int)(plr.Center.X / 16f);
        int groundY = GroundRow(plr, cx);
        int dir = dp.BuildDir;
        dp.BuildTries++;

        if (dp.BuildStage == 0)
        {
            // Ищем пропасть в пределах досягаемости и ставим блоки.
            int firstGap = -1;
            for (int i = 1; i <= 5; i++)
            {
                int x = cx + dir * i;
                if (!WorldGen.InWorld(x, groundY, 1)) break;
                var t = Main.tile[x, groundY];
                if (t.active() && Main.tileSolid[t.type] && !Main.tileSolidTop[t.type]) continue;
                if (IsLava(t)) { GoalDriver.Finish(dp, "Там лава — мост не построить.", "lava"); return; }
                firstGap = x;
                break;
            }
            if (firstGap < 0)
            {
                if (dp.BuildCount > 0) GoalDriver.Finish(dp, $"Мост построен: {dp.BuildCount} блоков.", "built");
                else GoalDriver.Finish(dp, "Пропасти впереди не вижу.", "no-gap");
                return;
            }

            int placed = 0, lastX = firstGap;
            for (int x = firstGap; x <= cx + dir * 5; x += dir)
            {
                if (!WorldGen.InWorld(x, groundY, 1)) break;
                var t = Main.tile[x, groundY];
                if (t.active() && Main.tileSolid[t.type] && !Main.tileSolidTop[t.type]) break; // дальний край
                if (t.active() || IsLava(t)) break;
                if (!FindBlock(plr, out int itemId, out int tileType, out int style))
                {
                    GoalDriver.Finish(dp, "Кончились блоки для моста.", "no-blocks");
                    return;
                }
                if (!PlaceBlock(dp, plr, x, groundY, itemId, tileType, style, out string err))
                {
                    Plugin.Log($"[build] bridge place failed at ({x},{groundY}) err={err}");
                    break;
                }
                placed++;
                lastX = x;
                if (dp.BuildCount + placed >= 24) break;
            }
            if (placed == 0)
            {
                GoalDriver.Finish(dp, "Не смог положить блоки моста.", "bridge-failed");
                return;
            }
            dp.BuildCount += placed;
            dp.BuildTargetX = lastX;
            dp.BuildTargetY = groundY - 1;
            dp.BuildStage = 1;
            dp.BuildTries = 0;
            tarPos = plr.Center;
            return;
        }

        // Stage 1: идём по мосту к последнему блоку; дойдя — продолжаем (или завершаем).
        if (dp.BuildTargetX < 0) { GoalDriver.Finish(dp, "Мост: нет цели.", "no-target"); return; }
        var target = new Vector2(dp.BuildTargetX * 16 + 8, dp.BuildTargetY * 16 + 8);
        if (Vector2.Distance(plr.Center, target) <= 2.4f * 16f)
        {
            if (dp.BuildCount >= 24) { GoalDriver.Finish(dp, $"Мост построен: {dp.BuildCount} блоков.", "built"); return; }
            dp.BuildStage = 0;
            dp.BuildTries = 0;
            return;
        }
        if (dp.BuildTries > 120)
        {
            GoalDriver.Finish(dp, $"Мост: поставил {dp.BuildCount} блоков, но не смог перейти (таймаут).", "timeout");
            return;
        }
        tarPos = target;
    }

    private static void DriveWall(DummyPlayer dp, Player plr)
    {
        int cx = (int)(plr.Center.X / 16f);
        int groundY = GroundRow(plr, cx);
        int dir = dp.BuildDir;

        // Если рядом враг — ставим стену в его сторону.
        NPC? nearest = null; float best = 30f * 16f;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var n = Main.npc[i];
            if (n == null || !n.active || n.friendly || n.townNPC || n.damage <= 0 || n.life <= 0) continue;
            float d = Vector2.Distance(plr.Center, n.Center);
            if (d < best) { best = d; nearest = n; }
        }
        if (nearest != null)
        {
            dir = nearest.Center.X >= plr.Center.X ? 1 : -1;
            if ((int)(nearest.Center.X / 16f) == cx) dir = plr.direction >= 0 ? 1 : -1;
        }

        int wx = cx + dir;
        // Не ставим блоки вплотную к мобу (если он в 1 тайле — это работа FIGHT, не BUILD).
        if (nearest != null && best <= 1.8f * 16f)
        {
            GoalDriver.Finish(dp, "Моб слишком близко — не построить стену.", "mob-too-close");
            return;
        }

        int placed = 0, skipped = 0;
        for (int y = groundY - 1; y >= groundY - 3; y--)
        {
            if (!WorldGen.InWorld(wx, y, 1)) continue;
            if (SolidAt(wx, y)) { skipped++; continue; }
            if (!FindBlock(plr, out int itemId, out int tileType, out int style))
            {
                GoalDriver.Finish(dp, placed > 0 ? $"Стена: поставил {placed} блоков, блоки кончились." : "Кончились блоки для стены.",
                    placed > 0 ? "built-partial" : "no-blocks");
                return;
            }
            if (PlaceBlock(dp, plr, wx, y, itemId, tileType, style, out string err))
            {
                placed++;
                dp.BuildCount++;
            }
            else
            {
                Plugin.Log($"[build] wall place failed at ({wx},{y}) err={err}");
            }
        }
        if (placed == 0 && skipped == 0)
            GoalDriver.Finish(dp, "Не смог поставить стену.", "wall-failed");
        else
            GoalDriver.Finish(dp, $"Стена готова: {dp.BuildCount} блоков.", placed > 0 ? "built" : "already");
    }

    private static void DriveTorch(DummyPlayer dp, Player plr)
    {
        int cx = (int)(plr.Center.X / 16f);
        int groundY = GroundRow(plr, cx);
        int dir = dp.BuildDir;
        if (!FindItemByTile(plr, TileID.Torches, out int itemId, out int tileType, out int style))
        {
            GoalDriver.Finish(dp, "Нет факелов в сумке.", "no-torches");
            return;
        }

        int placed = 0;
        for (int i = 1; i <= 5 && placed < 3; i++)
        {
            int x = cx + dir * i;
            for (int y = groundY - 1; y >= groundY - 3; y--)
            {
                if (!WorldGen.InWorld(x, y, 1)) break;
                if (!SolidAt(x, y)) continue;
                // ставим факел на поверхность блока (тайл над ним пуст)
                int ty = y - 1;
                if (ty < 1 || ty >= Main.maxTilesY - 2) break;
                var t = Main.tile[x, ty];
                if (t == null || t.active()) break;
                if (PlaceBlock(dp, plr, x, ty, itemId, tileType, style, out string err))
                {
                    placed++;
                    dp.BuildCount++;
                    i += 2; // шаг ~3 тайла
                }
                else Plugin.Log($"[build] torch place failed at ({x},{ty}) err={err}");
                break;
            }
        }
        if (placed == 0) GoalDriver.Finish(dp, "Не нашёл места для факела.", "torch-failed");
        else GoalDriver.Finish(dp, $"Поставил факелов: {placed}.", "built");
    }
}
