using Microsoft.Xna.Framework;
using TerrariaBot.Contracts;

namespace TerrariaBot.Client;

internal static class OrderDispatcher
{
    internal const int ContractVersion = BrainContract.CurrentVersion;

    internal static BrainOrderEnvelope ParseOrder(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new InvalidDataException("order response must be a JSON object");

        int version = root.TryGetProperty("contractVersion", out var versionJson)
            ? versionJson.GetInt32() : 0;
        if (version != ContractVersion)
            throw new InvalidDataException($"unsupported brain contract version {version}; expected {ContractVersion}");

        if (!root.TryGetProperty("seq", out var seqJson) ||
            !seqJson.TryGetInt64(out long seq) || seq < 0)
            throw new InvalidDataException("order seq must be a non-negative integer");

        string kind = root.TryGetProperty("kind", out var kindJson)
            ? kindJson.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32)
            throw new InvalidDataException("order kind is missing or too long");

        if (!root.TryGetProperty("x", out var xJson) || !xJson.TryGetInt32(out int x) ||
            !root.TryGetProperty("y", out var yJson) || !yJson.TryGetInt32(out int y))
            throw new InvalidDataException("order target coordinates must be integers");

        string arg = root.TryGetProperty("arg", out var argJson)
            ? argJson.GetString() ?? "" : "";
        if (arg.Length > 512)
            throw new InvalidDataException("order arg is too long");

        if (!root.TryGetProperty("hasTtl", out var ttlFlagJson) ||
            ttlFlagJson.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) ||
            !root.TryGetProperty("ttlTicks", out var ttlTicksJson) ||
            !ttlTicksJson.TryGetInt32(out int ttlTicks) || ttlTicks < 0)
            throw new InvalidDataException("order TTL fields are invalid");

        bool hasTtl = ttlFlagJson.GetBoolean();
        return new BrainOrderEnvelope(ContractVersion, seq, kind, x, y, arg, hasTtl, ttlTicks);
    }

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
        => System.Text.Json.JsonSerializer.Serialize(new BrainTelemetryEnvelope(
            ContractVersion, name, seq, state, action, done, new[] { x, y }));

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

    internal static List<Point>? FindFightPath(TileGrid grid, Point start, Point target)
    {
        // Melee attacks need the body next to the NPC. FindActionPath intentionally stops
        // at an interaction radius (~88 px), which is too far for a short sword.
        var candidates = new[]
        {
            new Point(target.X - 1, target.Y),
            new Point(target.X + 1, target.Y),
            new Point(target.X, target.Y - 1),
            new Point(target.X, target.Y + 1),
            new Point(target.X - 1, target.Y - 1),
            new Point(target.X + 1, target.Y - 1),
            new Point(target.X - 1, target.Y + 1),
            new Point(target.X + 1, target.Y + 1),
        };

        List<Point>? best = null;
        foreach (var candidate in candidates)
        {
            var path = PathFinder.FindPath(grid, start, candidate);
            if (path != null && (best == null || path.Count < best.Count))
                best = path;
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
