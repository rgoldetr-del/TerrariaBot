using System.Text;
using Terraria;

namespace FakePlayer;

/// <summary>
/// Writes the terrain around a failed route to the server log as text, so the
/// exact geometry can be rebuilt as a mobility fixture. One character per tile.
/// Legend: # solid, = platform, _ half block, \ / slopes, ^ ceiling slope,
/// | rope, D closed door, ~ water, L lava, h honey, S start, F target, . empty.
/// </summary>
internal static class TerrainDump
{
    private const int Margin = 10;
    private const int VerticalMargin = 30;
    private const int MaxWidth = 160;
    private const int MaxHeight = 110;

    private static string _lastKey = "";

    internal static void LogOnce(int startX, int startY, int targetX, int targetY)
    {
        // Retries of the same request would only repeat the same map.
        string key = $"{startX},{startY}>{targetX},{targetY}";
        if (key == _lastKey)
            return;
        _lastKey = key;

        int left = Math.Max(1, Math.Min(startX, targetX) - Margin);
        int top = Math.Max(1, Math.Min(startY, targetY) - VerticalMargin);
        int right = Math.Min(Main.maxTilesX - 2,
            Math.Min(Math.Max(startX, targetX) + Margin, left + MaxWidth - 1));
        int bottom = Math.Min(Main.maxTilesY - 2,
            Math.Min(Math.Max(startY, targetY) + VerticalMargin, top + MaxHeight - 1));

        Plugin.Log($"[terrain] begin left={left} top={top} right={right} bottom={bottom} " +
                   $"start=({startX},{startY}) target=({targetX},{targetY})");
        var row = new StringBuilder(MaxWidth);
        for (int y = top; y <= bottom; y++)
        {
            row.Clear();
            for (int x = left; x <= right; x++)
                row.Append(x == startX && y == startY ? 'S'
                    : x == targetX && y == targetY ? 'F'
                    : Describe(Main.tile[x, y]));
            Plugin.Log($"[terrain] {y} {row}");
        }
        Plugin.Log("[terrain] end");
    }

    private static char Describe(ITile? tile)
    {
        if (tile == null)
            return '.';
        if (tile.active() && !tile.inActive())
        {
            if (Terraria.ID.TileID.Sets.ForAdvancedCollision.ClosedDoors[tile.type])
                return 'D';
            if (Main.tileRope[tile.type])
                return '|';
            if (Main.tileSolid[tile.type])
            {
                if (Main.tileSolidTop[tile.type])
                    return '=';
                if (tile.halfBrick())
                    return '_';
                return tile.slope() switch { 0 => '#', 1 => '\\', 2 => '/', _ => '^' };
            }
            if (Main.tileSolidTop[tile.type])
                return '=';
        }
        if (tile.liquid > 0)
            return tile.liquidType() switch { 1 => 'L', 2 => 'h', _ => '~' };
        return '.';
    }
}
