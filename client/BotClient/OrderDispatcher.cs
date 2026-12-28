using Microsoft.Xna.Framework;

namespace TerrariaBot.Client;

internal static class OrderDispatcher
{
    internal const int ContractVersion = 1;

    internal static bool IsMine(string kind) => kind is "mine" or "gather";
    internal static bool IsFight(string kind) => kind is "attack" or "fight";

    internal static string TelemetryAction(string kind, string state, bool done)
    {
        if (done) return "idle";
        if (state == "moving") return "moving";
        if (state != "arrived") return "idle";
        if (IsMine(kind)) return "mining";
        if (IsFight(kind)) return "fighting";
        return kind == "build" ? "building" : "idle";
    }

    internal static string FormatTelemetry(string name, long seq, string state, string action, bool done, int x, int y)
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            contractVersion = ContractVersion,
            name,
            seq,
            state,
            action,
            done,
            posTile = new[] { x, y },
        });

    internal static List<Point>? FindActionPath(TileGrid grid, Point start, Vector2 bodyCenter, Point target)
    {
        const float interactionRange = 7f * 16f;
        var targetCenter = new Vector2(target.X * 16 + 8, target.Y * 16 + 8);
        if (Vector2.Distance(bodyCenter, targetCenter) <= interactionRange - 24f)
            return new List<Point>();

        var candidates = new[]
        {
            new Point(target.X - 1, target.Y),
            new Point(target.X + 1, target.Y),
            new Point(target.X, target.Y - 1),
            new Point(target.X, target.Y + 1),
            new Point(target.X - 2, target.Y),
            new Point(target.X + 2, target.Y),
            new Point(target.X, target.Y - 2),
            new Point(target.X, target.Y + 2),
        };
        List<Point>? best = null;
        foreach (var candidate in candidates)
        {
            var path = PathFinder.FindPath(grid, start, candidate);
            if (path != null && (best == null || path.Count < best.Count)) best = path;
        }
        return best;
    }

    internal static bool TickMine(TileGrid grid, PathExecutor executor, WorldActions actions, Point target,
        byte pickPower, int animationTicks, ref long startedAtMs, long nowMs)
    {
        if (executor.State is "moving" or "failed" or "idle") return false;
        if (!grid.TryGetTile(target.X, target.Y, out TileData tile)) return false;
        if (!TileGrid.IsActive(tile)) return true;
        if (startedAtMs == 0) startedAtMs = nowMs;
        if (nowMs - startedAtMs >= 20_000) return true;
        actions.Mine(target, pickPower, animationTicks);
        return false;
    }
}
