using Terraria;
using Terraria.ID;

namespace FakePlayer;

/// <summary>
/// Shape of a tile's collision geometry. Slope values follow Terraria's
/// vanilla Tile.slope() encoding: 1=down-right, 2=down-left,
/// 3=up-right, 4=up-left.
/// </summary>
internal enum NavigationTileShape : byte
{
    Empty,
    FullBlock,
    HalfBlock,
    SlopeDownRight,
    SlopeDownLeft,
    SlopeUpRight,
    SlopeUpLeft
}

/// <summary>
/// Immutable navigation-relevant snapshot of one Terraria tile.
/// Raw slope/half-block data is retained even for platforms so later
/// movement primitives can reason about hammered platform shapes too.
/// </summary>
internal readonly struct NavigationTile
{
    internal readonly ushort Type;
    internal readonly bool Active;
    internal readonly bool Actuated;
    internal readonly bool Solid;
    internal readonly bool SolidTop;
    internal readonly bool Rope;
    internal readonly bool ClosedDoor;
    internal readonly bool HalfBrick;
    internal readonly byte Slope;
    internal readonly byte Liquid;
    internal readonly byte LiquidType;
    internal readonly NavigationTileShape Shape;

    private NavigationTile(
        ushort type,
        bool active,
        bool actuated,
        bool solid,
        bool solidTop,
        bool rope,
        bool closedDoor,
        bool halfBrick,
        byte slope,
        byte liquid,
        byte liquidType,
        NavigationTileShape shape)
    {
        Type = type;
        Active = active;
        Actuated = actuated;
        Solid = solid;
        SolidTop = solidTop;
        Rope = rope;
        ClosedDoor = closedDoor;
        HalfBrick = halfBrick;
        Slope = slope;
        Liquid = liquid;
        LiquidType = liquidType;
        Shape = shape;
    }

    internal bool IsLava => Liquid > 0 && LiquidType == 1;
    internal bool IsPlatform => Active && !Actuated && SolidTop;
    internal bool IsSupportSurface => Active && !Actuated && (Solid || SolidTop);
    internal bool IsClosedDoorBlocking => Active && !Actuated && ClosedDoor;
    internal bool IsBlockingSolid => Active && !Actuated && Solid && !SolidTop && !Rope;

    internal static NavigationTile Capture(ITile? tile)
    {
        if (tile == null)
            return default;

        bool active = tile.active();
        bool actuated = tile.inActive();
        int type = tile.type;
        bool validType = type >= 0 && type < Main.tileSolid.Length;
        bool solid = validType && Main.tileSolid[type];
        bool solidTop = type >= 0 && type < Main.tileSolidTop.Length && Main.tileSolidTop[type];
        bool rope = type >= 0 && type < Main.tileRope.Length && Main.tileRope[type];
        bool closedDoor = active &&
            type >= 0 &&
            type < TileID.Sets.ForAdvancedCollision.ClosedDoors.Length &&
            TileID.Sets.ForAdvancedCollision.ClosedDoors[type];

        bool halfBrick = tile.halfBrick();
        byte slope = tile.slope();
        NavigationTileShape shape = NavigationTileShape.Empty;

        if (active && !actuated && (solid || solidTop))
        {
            if (halfBrick)
            {
                shape = NavigationTileShape.HalfBlock;
            }
            else
            {
                shape = slope switch
                {
                    1 => NavigationTileShape.SlopeDownRight,
                    2 => NavigationTileShape.SlopeDownLeft,
                    3 => NavigationTileShape.SlopeUpRight,
                    4 => NavigationTileShape.SlopeUpLeft,
                    _ => NavigationTileShape.FullBlock
                };
            }
        }

        return new NavigationTile(
            (ushort)type,
            active,
            actuated,
            solid,
            solidTop,
            rope,
            closedDoor,
            halfBrick,
            slope,
            tile.liquid,
            tile.liquidType(),
            shape);
    }
}

/// <summary>
/// Bounded, immutable snapshot of the authoritative server tile grid.
/// Path searches read this snapshot instead of repeatedly querying Main.tile.
/// The map is intentionally local to one route-planning operation.
/// </summary>
internal sealed class NavigationMap
{
    private readonly NavigationTile[,] _tiles;

    internal int MinX { get; }
    internal int MinY { get; }
    internal int MaxX { get; }
    internal int MaxY { get; }

    private NavigationMap(int minX, int minY, int maxX, int maxY)
    {
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
        _tiles = new NavigationTile[maxX - minX + 1, maxY - minY + 1];

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
                _tiles[x - minX, y - minY] = NavigationTile.Capture(Main.tile[x, y]);
        }
    }

    internal static NavigationMap Capture(int minX, int minY, int maxX, int maxY)
    {
        int left = Math.Clamp(minX, 1, Main.maxTilesX - 2);
        int top = Math.Clamp(minY, 1, Main.maxTilesY - 2);
        int right = Math.Clamp(maxX, left, Main.maxTilesX - 2);
        int bottom = Math.Clamp(maxY, top, Main.maxTilesY - 2);
        return new NavigationMap(left, top, right, bottom);
    }

    internal NavigationTile Get(int x, int y)
    {
        if (x < MinX || x > MaxX || y < MinY || y > MaxY)
            return default;

        return _tiles[x - MinX, y - MinY];
    }
}
