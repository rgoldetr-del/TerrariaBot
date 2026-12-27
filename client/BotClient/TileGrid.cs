// TerrariaBot: клиентская часть («тело» бота). Лицензия GPLv3, см. LICENSE в корне репозитория.
using TrProtocol;
using TrProtocol.Models;

namespace TerrariaBot.Client;

/// <summary>Тайл в клиентской сетке тела (без зависимостей от серверных типов Terraria).</summary>
internal struct TileData
{
    public bool HasTile;
    public ushort Type;
    public short FrameX;
    public short FrameY;
    public ushort WallType;
    public byte Liquid;
    public byte LiquidType;
    public byte Slope;
    public bool Actuator;
    public bool Inactive;
    public bool Wire;
    public bool Wire2;
    public bool Wire3;
    public bool Wire4;
    public bool InvisibleBlock;
    public bool InvisibleWall;
    public bool FullbrightBlock;
    public bool FullbrightWall;
    public bool TilePrinted;
    public bool WallPrinted;
}

/// <summary>
/// Собственная сетка тайлов тела: хранит только загруженные секции мира чанками 64x64.
/// </summary>
internal sealed class TileGrid
{
    private const int ChunkShift = 6;
    private const int ChunkSize = 1 << ChunkShift;
    private const int ChunkMask = ChunkSize - 1;

    private readonly Dictionary<long, TileData[]> _chunks = new();
    private readonly HashSet<(int X, int Y)> _sections = new();

    public int LoadedSections => _sections.Count;

    public bool TryGetTile(int x, int y, out TileData tile)
    {
        int cx = x >> ChunkShift;
        int cy = y >> ChunkShift;
        if (_chunks.TryGetValue(ChunkKey(cx, cy), out var chunk))
        {
            tile = chunk[((y & ChunkMask) << ChunkShift) | (x & ChunkMask)];
            return true;
        }
        tile = default;
        return false;
    }

    public void SetTile(int x, int y, in TileData tile)
    {
        int cx = x >> ChunkShift;
        int cy = y >> ChunkShift;
        long key = ChunkKey(cx, cy);
        if (!_chunks.TryGetValue(key, out var chunk))
        {
            chunk = new TileData[ChunkSize * ChunkSize];
            _chunks[key] = chunk;
        }
        chunk[((y & ChunkMask) << ChunkShift) | (x & ChunkMask)] = tile;
    }

    /// <summary>Применить секцию мира, пришедшую от сервера (с учётом повторов одинаковых тайлов).</summary>
    public void ApplySection(in SectionData data)
    {
        int width = data.Width;
        int height = data.Height;
        if (width <= 0 || height <= 0) return;

        int total = width * height;
        var tiles = data.Tiles ?? Array.Empty<ComplexTileData>();
        int index = 0;

        foreach (var ct in tiles)
        {
            if (index >= total) break;
            int repeat = ct.RepeatCount + 1;
            if (repeat < 1) repeat = 1;
            if (repeat > total - index) repeat = total - index;

            TileData tile = FromComplexTile(ct);
            for (int r = 0; r < repeat; r++, index++)
            {
                int x = data.StartX + index % width;
                int y = data.StartY + index / width;
                SetTile(x, y, tile);
            }
        }

        _sections.Add((data.StartX, data.StartY));
    }

    private static TileData FromComplexTile(in ComplexTileData ct)
    {
        var f1 = ct.Flags1;
        var f2 = ct.Flags2;
        var f3 = ct.Flags3;
        var f4 = ct.Flags4;
        var tile = new TileData();

        if (f1.TileActive)
        {
            tile.HasTile = true;
            tile.Type = f1.TileTypeIs2Bytes ? ct.TileType : ct.TileTypeLowBits;
            if (tile.Type < Constants.tileFrameImportant.Length && Constants.tileFrameImportant[tile.Type])
            {
                tile.FrameX = ct.FrameX;
                tile.FrameY = ct.FrameY;
            }
            tile.TilePrinted = f3.TilePrinted;
        }

        if (f1.WallActive)
        {
            tile.WallType = f3.WallTypeIs2Bytes ? ct.WallType : ct.WallTypeLowBits;
            tile.WallPrinted = f3.WallPrinted;
        }

        if (f1.Liquid != LiquidMode.None)
        {
            tile.Liquid = ct.Liquid;
            tile.LiquidType = f1.Liquid switch
            {
                LiquidMode.WaterOrShimmer => f3.ShimmerOverrideWater ? (byte)3 : (byte)0,
                LiquidMode.Lava => 1,
                LiquidMode.Honey => 2,
                _ => 0,
            };
        }

        tile.Slope = (byte)((f2.InnerData >> 4) & 0x7);
        tile.Wire = f2.WireRed;
        tile.Wire2 = f2.WireBlue;
        tile.Wire3 = f2.WireYellow;
        tile.Wire4 = f3.HasWire4;
        tile.Actuator = f3.Actuator;
        tile.Inactive = f3.InActive;
        tile.InvisibleBlock = f4.InvisibleBlock;
        tile.InvisibleWall = f4.InvisibleWall;
        tile.FullbrightBlock = f4.FullbrightBlock;
        tile.FullbrightWall = f4.FullbrightWall;
        return tile;
    }

    private static long ChunkKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;
}
