using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace FakePlayer;

/// Примечание.
/// Исполнитель пути: хранит CurrentPath/PathIndex в DummyPlayer,
/// двигает индекс при достижении точки, возвращает следующую цель.
/// Примечание.
internal static class PathExecutor
{
    // «дошли» до центра тайла. Должно быть БОЛЬШЕ дистанции остановки ApplyMove
    // (Config.StopDist * 16 = 32 px по умолчанию), иначе бот замирает в 32 px от waypoint,
    // PathIndex не растёт и цель никогда не достигается.
    internal const int AdvanceRangePx = 40;

    internal static void SetPath(DummyPlayer dp, List<Point>? path)
    {
        dp.CurrentPath = path;
        dp.PathIndex = 0;
        dp.PathStartedTick = Plugin.Tick;
    }

    internal static void ClearPath(DummyPlayer dp)
    {
        dp.CurrentPath = null;
        dp.PathIndex = 0;
    }

    internal static bool HasActivePath(DummyPlayer dp)
        => dp.CurrentPath != null && dp.PathIndex < dp.CurrentPath.Count;

    internal static bool IsComplete(DummyPlayer dp)
        => !HasActivePath(dp);

    internal static Vector2? CurrentTarget(DummyPlayer dp)
    {
        if (!HasActivePath(dp)) return null;
        var pt = dp.CurrentPath![dp.PathIndex];
        return new Vector2(pt.X * 16 + 8, pt.Y * 16 + 8);
    }

    internal static void Tick(DummyPlayer dp, Player plr)
    {
        if (!HasActivePath(dp)) return;
        // Пока бот копает тайл на пути — не двигаем индекс (иначе проскочим сквозь стену).
        if (TileDigger.Active(dp)) return;
        var pt = dp.CurrentPath![dp.PathIndex];
        var targetCenter = new Vector2(pt.X * 16 + 8, pt.Y * 16 + 8);
        if (Vector2.DistanceSquared(plr.Center, targetCenter) <= AdvanceRangePx * AdvanceRangePx)
            dp.PathIndex++;
    }

    /// <summary>Лог смены режима движения [move] (jump/fall/walk/door/dig) для диагностики.</summary>
    internal static void LogMode(DummyPlayer dp, string mode, Vector2 target)
    {
        if (dp.LastMoveMode == mode) return;
        dp.LastMoveMode = mode;
        int px = (int)(dp.TSPlayer?.TPlayer?.Center.X / 16f ?? 0);
        int py = (int)(dp.TSPlayer?.TPlayer?.Center.Y / 16f ?? 0);
        Plugin.Log($"[move] {dp.TSPlayer?.Name} mode={mode} from=({px},{py}) target=({target.X / 16f:0.0},{target.Y / 16f:0.0})");
    }
}