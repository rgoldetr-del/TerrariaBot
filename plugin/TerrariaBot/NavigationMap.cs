using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TerrariaBot.EngineOracle;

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
    internal readonly bool Known;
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
        bool known,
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
        Known = known;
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

    internal bool IsLava => Known && Liquid > 0 && LiquidType == 1;
    internal bool IsPlatform => Known && Active && !Actuated && SolidTop;
    internal bool IsSupportSurface => Known && Active && !Actuated && (Solid || SolidTop);
    internal bool IsClosedDoorBlocking => Known && Active && !Actuated && ClosedDoor;
    internal bool IsBlockingSolid => Known && Active && !Actuated && Solid && !SolidTop && !Rope;

    /// <summary>
    /// Tests positive-area intersection with this tile's exact vanilla shape.
    /// Coordinates are clipped to the tile's local 0..16 pixel rectangle.
    /// Slope inequalities mirror Terraria.Collision.IsWorldPointSolid.
    /// </summary>
    internal bool IntersectsLocalRect(float left, float top, float right, float bottom)
    {
        if (right <= left || bottom <= top)
            return false;

        return Shape switch
        {
            NavigationTileShape.FullBlock => true,
            NavigationTileShape.HalfBlock => bottom > 8f && top < 16f,
            NavigationTileShape.SlopeDownRight => bottom > left,
            NavigationTileShape.SlopeDownLeft => right + bottom > 16f,
            NavigationTileShape.SlopeUpRight => left + top < 16f,
            NavigationTileShape.SlopeUpLeft => top < right,
            _ => false
        };
    }

    internal static NavigationTile Capture(ITile? tile)
    {
        if (tile == null)
            return default;

        bool active = tile.active();
        bool actuated = tile.inActive();
        int type = tile.type;
        bool validType = type >= 0 &&
            type < Main.tileSolid.Length &&
            type < Main.tileSolidTop.Length &&
            type < Main.tileRope.Length &&
            type < TileID.Sets.ForAdvancedCollision.ClosedDoors.Length;
        if (active && !validType)
        {
            // An active modded/unknown tile must not silently become empty air
            // just because the collision metadata table cannot describe it.
            return new NavigationTile(
                false, (ushort)type, true, actuated,
                false, false, false, false,
                tile.halfBrick(), tile.slope(),
                tile.liquid, tile.liquidType(), NavigationTileShape.Empty);
        }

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
            true,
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

    internal ulong Fingerprint { get; private set; }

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

        ulong fingerprint = 14695981039346656037UL;
        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = NavigationTile.Capture(Main.tile[x, y]);
                _tiles[x - minX, y - minY] = tile;

                // FNV-1a over only navigation-relevant state; decorative wall,
                // paint, wires, frames and unrelated tile metadata do not churn routes.
                fingerprint = MixFingerprint(fingerprint, tile.Known ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.Type);
                fingerprint = MixFingerprint(fingerprint, tile.Active ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.Actuated ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.Solid ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.SolidTop ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.Rope ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.ClosedDoor ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.HalfBrick ? 1UL : 0UL);
                fingerprint = MixFingerprint(fingerprint, tile.Slope);
                fingerprint = MixFingerprint(fingerprint, tile.Liquid);
                fingerprint = MixFingerprint(fingerprint, tile.LiquidType);
            }
        }
        Fingerprint = fingerprint;
    }

    private static ulong MixFingerprint(ulong hash, ulong value)
    {
        unchecked
        {
            hash ^= value;
            return hash * 1099511628211UL;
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

    internal EngineOracleArenaDto ToEngineOracleArenaDto()
    {
        int width = MaxX - MinX + 1;
        int height = MaxY - MinY + 1;
        var tiles = new List<EngineOracleTileDto>(checked(width * height));

        for (int x = MinX; x <= MaxX; x++)
        {
            for (int y = MinY; y <= MaxY; y++)
            {
                NavigationTile tile = Get(x, y);
                tiles.Add(new EngineOracleTileDto
                {
                    X = x,
                    Y = y,
                    Known = tile.Known,
                    Type = tile.Type,
                    Active = tile.Active,
                    Actuated = tile.Actuated,
                    HalfBrick = tile.HalfBrick,
                    Slope = tile.Slope,
                    Liquid = tile.Liquid,
                    LiquidType = tile.LiquidType
                });
            }
        }

        return new EngineOracleArenaDto
        {
            WorldFingerprint = Fingerprint.ToString("x16"),
            MinX = MinX,
            MinY = MinY,
            Width = width,
            Height = height,
            Tiles = tiles.ToArray()
        };
    }


    /// <summary>
    /// Checks a player-sized rectangle against every solid tile shape it overlaps.
    /// Platforms/ropes are intentionally not body blockers; platform landing is
    /// handled separately by the support query.
    /// </summary>
    internal bool IntersectsSolid(Vector2 position, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return false;

        // The collision helper is conservative even when called independently:
        // leaving the captured snapshot is unknown, not a clear rectangle.
        if (IntersectsUnknown(position, width, height))
            return true;

        float right = position.X + width;
        float bottom = position.Y + height;
        int minX = Math.Max(MinX, (int)Math.Floor(position.X / 16f));
        int maxX = Math.Min(MaxX, (int)Math.Floor((right - 0.001f) / 16f));
        int minY = Math.Max(MinY, (int)Math.Floor(position.Y / 16f));
        int maxY = Math.Min(MaxY, (int)Math.Floor((bottom - 0.001f) / 16f));

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = Get(x, y);
                // Missing/unloaded tile data is not empty air. Treat it as an
                // unknown blocker; only an explicit known inactive tile is open.
                if (!tile.Known)
                    return true;
                if (!tile.IsBlockingSolid)
                    continue;

                float tileLeft = x * 16f;
                float tileTop = y * 16f;
                float localLeft = Math.Max(0f, position.X - tileLeft);
                float localTop = Math.Max(0f, position.Y - tileTop);
                float localRight = Math.Min(16f, right - tileLeft);
                float localBottom = Math.Min(16f, bottom - tileTop);

                if (tile.IntersectsLocalRect(localLeft, localTop, localRight, localBottom))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true when any part of the body intersects a missing or
    /// out-of-snapshot tile cell. Unknown data can block a route but can never
    /// be used as a landing surface.
    /// </summary>
    internal bool IntersectsUnknown(Vector2 position, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return true;

        float right = position.X + width;
        float bottom = position.Y + height;
        if (position.X < MinX * 16f || position.Y < MinY * 16f ||
            right > (MaxX + 1) * 16f || bottom > (MaxY + 1) * 16f)
            return true;

        int minX = Math.Max(MinX, (int)Math.Floor(position.X / 16f));
        int maxX = Math.Min(MaxX, (int)Math.Floor((right - 0.001f) / 16f));
        int minY = Math.Max(MinY, (int)Math.Floor(position.Y / 16f));
        int maxY = Math.Min(MaxY, (int)Math.Floor((bottom - 0.001f) / 16f));

        for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
                if (!Get(x, y).Known)
                    return true;

        return false;
    }

    /// <summary>
    /// Tests the actual liquid volume inside a pixel rectangle. Terraria liquid
    /// occupies the bottom of a tile, so a shallow puddle does not fill the
    /// complete 16x16 tile. Used for both body and foot-contact hazard probes.
    /// </summary>
    internal bool IntersectsLava(Vector2 position, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return false;

        float right = position.X + width;
        float bottom = position.Y + height;
        int minX = Math.Max(MinX, (int)Math.Floor(position.X / 16f));
        int maxX = Math.Min(MaxX, (int)Math.Floor((right - 0.001f) / 16f));
        int minY = Math.Max(MinY, (int)Math.Floor(position.Y / 16f));
        int maxY = Math.Min(MaxY, (int)Math.Floor((bottom - 0.001f) / 16f));

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = Get(x, y);
                if (!tile.IsLava)
                    continue;

                float liquidTop = y * 16f + 16f * (255 - tile.Liquid) / 255f;
                float tileLeft = x * 16f;
                float tileRight = tileLeft + 16f;
                if (right > tileLeft && position.X < tileRight &&
                    bottom > liquidTop && position.Y < y * 16f + 16f)
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks for a solid shape crossing a short foot probe, or a one-way
    /// solid-top surface whose top edge lies inside that probe.
    /// </summary>
    internal bool HasSupportBelow(Vector2 probePosition, int width, int height)
    {
        // Unknown cells must never be interpreted as support. A route may stop
        // and explore elsewhere, but it cannot stand on missing tile information.
        if (IntersectsUnknown(probePosition, width, height))
            return false;
        if (IntersectsSolid(probePosition, width, height))
            return true;

        if (width <= 0 || height <= 0)
            return false;

        float right = probePosition.X + width;
        float bottom = probePosition.Y + height;
        int minX = Math.Max(MinX, (int)Math.Floor(probePosition.X / 16f));
        int maxX = Math.Min(MaxX, (int)Math.Floor((right - 0.001f) / 16f));
        int minY = Math.Max(MinY, (int)Math.Floor(probePosition.Y / 16f));
        int maxY = Math.Min(MaxY, (int)Math.Floor((bottom - 0.001f) / 16f));

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                NavigationTile tile = Get(x, y);
                if (!tile.IsPlatform)
                    continue;

                float tileLeft = x * 16f;
                float tileTop = y * 16f;
                bool overlapsHorizontally = right > tileLeft && probePosition.X < tileLeft + 16f;
                bool crossesTopSurface = probePosition.Y <= tileTop && bottom > tileTop;
                if (overlapsHorizontally && crossesTopSurface)
                    return true;
            }
        }

        return false;
    }
}
