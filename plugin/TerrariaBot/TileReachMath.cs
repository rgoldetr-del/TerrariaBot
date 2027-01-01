using System;

namespace FakePlayer;

/// <summary>
/// Mirrors TileReachCheckSettings.Simple.GetTileRegion and Collision.InTileBounds
/// without depending on the live Player position. This lets route planning test
/// a prospective player pose using the same tile rectangle as Terraria itself.
/// </summary>
internal static class TileReachMath
{
    private const int SimpleTileReachLimit = 20;
    private const float TileSize = 16f;

    internal static bool IsInTileInteractionRange(
        float playerLeft,
        float playerTop,
        int playerWidth,
        int playerHeight,
        int targetTileX,
        int targetTileY,
        int tileRangeX,
        int tileRangeY,
        int itemTileBoost = 0)
    {
        GetTileRegion(
            playerLeft, playerTop, playerWidth, playerHeight,
            tileRangeX, tileRangeY, itemTileBoost,
            out int minX, out int minY, out int maxX, out int maxY);

        return targetTileX >= minX && targetTileX <= maxX &&
               targetTileY >= minY && targetTileY <= maxY;
    }

    internal static void GetTileRegion(
        float playerLeft,
        float playerTop,
        int playerWidth,
        int playerHeight,
        int tileRangeX,
        int tileRangeY,
        int itemTileBoost,
        out int minX,
        out int minY,
        out int maxX,
        out int maxY)
    {
        if (playerWidth <= 0 || playerHeight <= 0 ||
            !float.IsFinite(playerLeft) || !float.IsFinite(playerTop))
        {
            minX = 1;
            minY = 1;
            maxX = 0;
            maxY = 0;
            return;
        }

        // TileReachCheckSettings.Simple uses multiplier=1 and caps each base
        // range at 20 tiles. Terraria adds the selected item's tileBoost after
        // this cap, exactly as Player.IsInTileInteractionRange does.
        int reachX = Math.Min(Math.Max(0, tileRangeX), SimpleTileReachLimit) + itemTileBoost;
        int reachY = Math.Min(Math.Max(0, tileRangeY), SimpleTileReachLimit) + itemTileBoost;

        minX = (int)(playerLeft / TileSize) - reachX;
        maxX = (int)Math.Ceiling((playerLeft + playerWidth) / TileSize) - 1 + reachX;
        minY = (int)(playerTop / TileSize) - reachY;
        maxY = (int)Math.Ceiling((playerTop + playerHeight) / TileSize) - 1 + reachY;
    }

    internal static void GetCenterRangePixels(
        int playerWidth,
        int playerHeight,
        int tileRangeX,
        int tileRangeY,
        int itemTileBoost,
        out float rangeX,
        out float rangeY)
    {
        int reachX = Math.Min(Math.Max(0, tileRangeX), SimpleTileReachLimit) + itemTileBoost;
        int reachY = Math.Min(Math.Max(0, tileRangeY), SimpleTileReachLimit) + itemTileBoost;

        // The route graph stores player centers, while Terraria's tile range is
        // computed from the full player hitbox. One pixel of margin keeps a
        // waypoint safely inside the exact integer-tile interaction rectangle.
        rangeX = Math.Max(0f, reachX * TileSize + 8f + playerWidth * 0.5f - 1f);
        rangeY = Math.Max(0f, reachY * TileSize + 8f + playerHeight * 0.5f - 1f);
    }
}
