// TerrariaBot: клиентская часть («тело» бота). Лицензия GPLv3, см. LICENSE в корне репозитория.
using Terraria.ID;
using TrProtocol;
using TrProtocol.Models;

namespace TerrariaBot.Client;

/// Примечание.Тайл в клиентской сетке тела (без зависимостей от серверных типов Terraria).</summary>
internal struct TileData
{
    public bool HasTile;
    public ushort Type;
    public short FrameX;
    public short FrameY;
    public ushort WallType;
    public byte Liquid;
    public byte LiquidType;
    public bool HalfBrick;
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

/// Примечание.
/// Собственная сетка тайлов тела: хранит только загруженные секции мира чанками 64x64.
/// Свойства тайлов извлечены из ванильного OTAPI (Terraria 1.4.6.2) и вшиты в тело,
/// чтобы PathFinder и физика не зависели от серверных типов Terraria.
/// Примечание.
internal sealed class TileGrid
{
    private const int ChunkShift = 6;
    private const int ChunkSize = 1 << ChunkShift;
    private const int ChunkMask = ChunkSize - 1;

    // tileRope и TileID.Sets.ForAdvancedCollision.ClosedDoors).
    private static readonly bool[] Solid = BuildTable(0,1,2,6,7,8,9,10,19,22,23,25,30,37,38,39,40,41,43,44,45,46,47,48,53,54,56,57,58,59,60,63,64,65,66,67,68,70,75,76,107,108,109,111,112,116,117,118,119,120,121,122,123,127,130,137,138,140,145,146,147,148,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,166,167,168,169,170,175,176,177,179,180,181,182,183,188,189,190,191,192,193,194,195,196,197,198,199,200,202,203,204,206,208,211,221,222,223,224,225,226,229,230,232,234,235,239,248,249,250,251,252,253,255,256,257,258,259,260,261,262,263,264,265,266,267,268,272,273,274,284,311,312,313,315,321,322,325,326,327,328,329,345,346,347,348,350,357,367,368,369,370,371,379,380,381,383,384,385,387,388,396,397,398,399,400,401,402,403,404,407,408,409,415,416,417,418,421,422,426,427,430,431,432,433,434,435,436,437,438,439,446,447,448,458,459,460,472,473,474,476,477,478,479,481,482,483,484,492,495,496,498,500,501,502,503,507,508,512,513,514,515,516,517,534,535,536,537,539,540,541,546,557,562,563,566,618,625,626,627,628,633,635,641,659,661,662,664,666,667,668,669,670,671,672,673,674,675,676,677,678,679,680,681,682,683,684,685,686,687,688,689,690,691,692,708,711,712,713,714,715,716,717,718,719,722,726,727,728,729,730,731,732,734,735,736,737,738,739,740,741,742,743,744,745,746,747,748,749,750);
    private static readonly bool[] SolidTop = BuildTable(14,16,18,19,87,88,101,114,134,239,275,276,277,278,279,280,281,285,286,296,297,298,299,309,310,339,358,359,361,362,363,364,376,380,391,392,393,394,405,413,414,427,435,436,437,438,439,469,532,533,538,542,544,550,551,553,554,555,556,558,559,582,599,600,601,602,603,604,605,606,607,608,609,610,611,612,619,629,632,640,643,644,645,710);
    private static readonly bool[] Rope = BuildTable(213,214,353,365,366,449,450,451,504);
    private static readonly bool[] ClosedDoor = BuildTable(10,388);

    private sealed record RuntimeTileTables(bool[] Solid, bool[] SolidTop, bool[] Rope, bool[] ClosedDoors);
    private static RuntimeTileTables? _runtimeTables;

    internal static void ConfigureRuntimeTileTables(
        bool[] solid, bool[] solidTop, bool[] rope, bool[] closedDoors)
    {
        if (solid == null || solidTop == null || rope == null || closedDoors == null ||
            solid.Length == 0 || solid.Length != solidTop.Length ||
            solid.Length != rope.Length || solid.Length != closedDoors.Length)
            throw new ArgumentException("Runtime tile flag arrays must have the same non-zero length.");

        // Один атомарный snapshot: физика и A* никогда не увидят смешанные таблицы.
        Volatile.Write(ref _runtimeTables, new RuntimeTileTables(
            solid.ToArray(), solidTop.ToArray(), rope.ToArray(), closedDoors.ToArray()));
    }

    internal static void ClearRuntimeTileTables()
        => Volatile.Write(ref _runtimeTables, null);

    private readonly object _sync = new();
    private readonly Dictionary<long, TileData[]> _chunks = new();
    // Чанк — только контейнер памяти; loaded state ведётся отдельно для каждой клетки.
    private readonly HashSet<long> _loadedTiles = new();
    private readonly HashSet<(int X, int Y)> _sections = new();
    private int _maxTilesX;
    private int _maxTilesY;

    public int MaxTilesX
    {
        get { lock (_sync) return _maxTilesX; }
    }

    public int MaxTilesY
    {
        get { lock (_sync) return _maxTilesY; }
    }

    public int LoadedSections
    {
        get { lock (_sync) return _sections.Count; }
    }

    public void SetWorldSize(int maxTilesX, int maxTilesY)
    {
        lock (_sync)
        {
            _maxTilesX = Math.Max(0, maxTilesX);
            _maxTilesY = Math.Max(0, maxTilesY);
        }
    }

    public bool InWorld(int x, int y, int padding = 0)
    {
        lock (_sync)
            return _maxTilesX > 0 && _maxTilesY > 0 &&
                   x >= padding && x < _maxTilesX - padding &&
                   y >= padding && y < _maxTilesY - padding;
    }

    /// <summary>Получены ли данные именно этой клетки, а не просто соседней клетки чанка.</summary>
    public bool IsLoadedAt(int x, int y)
    {
        lock (_sync)
            return _loadedTiles.Contains(CellKey(x, y));
    }

    /// <summary>
    /// Finds the first unknown cell in a small corridor around the direct segment.
    /// Used after A* fails so the client can request missing sections before declaring no-path.
    /// </summary>
    public bool TryFindUnloadedNearSegment(
        int startX, int startY, int targetX, int targetY,
        out int missingX, out int missingY)
    {
        lock (_sync)
        {
            if (_maxTilesX <= 2 || _maxTilesY <= 2 ||
                startX < 1 || startY < 1 ||
                targetX < 1 || targetY < 1 ||
                startX >= _maxTilesX - 1 || targetX >= _maxTilesX - 1 ||
                startY >= _maxTilesY - 1 || targetY >= _maxTilesY - 1)
            {
                missingX = 0;
                missingY = 0;
                return false;
            }

            int dx = Math.Abs(targetX - startX);
            int sx = startX < targetX ? 1 : -1;
            int dy = -Math.Abs(targetY - startY);
            int sy = startY < targetY ? 1 : -1;
            int error = dx + dy;
            int x = startX;
            int y = startY;

            int maxSteps = Math.Min(4096, Math.Max(dx, -dy) + 1);
            for (int step = 0; step < maxSteps; step++)
            {
                // 5x5 corridor tolerates small detours around obstacles without
                // requesting the entire 240x240 A* search rectangle.
                for (int oy = -2; oy <= 2; oy++)
                {
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        int tx = x + ox;
                        int ty = y + oy;
                        if (tx < 1 || ty < 1 || tx >= _maxTilesX - 1 || ty >= _maxTilesY - 1)
                            continue;
                        if (_loadedTiles.Contains(CellKey(tx, ty))) continue;
                        missingX = tx;
                        missingY = ty;
                        return true;
                    }
                }

                if (x == targetX && y == targetY) break;
                int twiceError = 2 * error;
                if (twiceError >= dy) { error += dy; x += sx; }
                if (twiceError <= dx) { error += dx; y += sy; }
            }
        }

        missingX = 0;
        missingY = 0;
        return false;
    }

    public bool TryGetTile(int x, int y, out TileData tile)
    {
        int cx = x >> ChunkShift;
        int cy = y >> ChunkShift;
        lock (_sync)
        {
            if (_loadedTiles.Contains(CellKey(x, y)) &&
                _chunks.TryGetValue(ChunkKey(cx, cy), out var chunk))
            {
                tile = chunk[((y & ChunkMask) << ChunkShift) | (x & ChunkMask)];
                return true;
            }
        }
        tile = default;
        return false;
    }

    public TileData GetTile(int x, int y)
    {
        TryGetTile(x, y, out TileData tile);
        return tile;
    }

    public void SetTile(int x, int y, in TileData tile)
    {
        int cx = x >> ChunkShift;
        int cy = y >> ChunkShift;
        lock (_sync)
        {
            long key = ChunkKey(cx, cy);
            if (!_chunks.TryGetValue(key, out var chunk))
            {
                chunk = new TileData[ChunkSize * ChunkSize];
                _chunks[key] = chunk;
            }
            chunk[((y & ChunkMask) << ChunkShift) | (x & ChunkMask)] = tile;
            _loadedTiles.Add(CellKey(x, y));
        }
    }

    public static bool IsActive(in TileData t) => t.HasTile && !t.Inactive;

    public static bool IsSolid(in TileData t)
    {
        if (!IsActive(t)) return false;
        var runtime = Volatile.Read(ref _runtimeTables);
        if (runtime != null)
            return t.Type >= runtime.Solid.Length || runtime.Solid[t.Type];

        // Неизвестные активные ID считаем solid консервативно: fallback безопаснее,
        // чем пропустить тело сквозь новый solid tile из модифицированной сборки.
        return t.Type >= Solid.Length || Solid[t.Type];
    }

    public static bool IsSolidTop(in TileData t)
    {
        if (!IsActive(t)) return false;
        var runtime = Volatile.Read(ref _runtimeTables);
        return runtime != null
            ? t.Type < runtime.SolidTop.Length && runtime.SolidTop[t.Type]
            : t.Type < SolidTop.Length && SolidTop[t.Type];
    }

    /// <summary>Платформа/стол/верстак: можно стоять, не блокирует тело (зеркало TileUtil.IsPlatformLike).</summary>
    public static bool IsPlatform(in TileData t) => IsSolidTop(t);

    /// <summary>Закрытая дверь (в т.ч. закрытые ворота): проходима с весом, но не твёрдая стена.</summary>
    public static bool IsDoor(in TileData t)
    {
        if (!IsActive(t)) return false;
        var runtime = Volatile.Read(ref _runtimeTables);
        return runtime != null
            ? t.Type < runtime.ClosedDoors.Length && runtime.ClosedDoors[t.Type]
            : t.Type < ClosedDoor.Length && ClosedDoor[t.Type];
    }

    public static bool IsRope(in TileData t)
    {
        if (!IsActive(t)) return false;
        var runtime = Volatile.Read(ref _runtimeTables);
        return runtime != null
            ? t.Type < runtime.Rope.Length && runtime.Rope[t.Type]
            : t.Type < Rope.Length && Rope[t.Type];
    }

    public static bool IsLava(in TileData t) => t.Liquid > 0 && t.LiquidType == 1;

    public static bool HasSlope(in TileData t) => t.Slope != 0;

    public bool IsActiveAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsActive(t);

    public bool IsSolidAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsSolid(t);

    public bool IsPlatformAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsPlatform(t);

    public bool IsDoorAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsDoor(t);

    public bool IsRopeAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsRope(t);

    public bool IsLavaAt(int x, int y)
        => TryGetTile(x, y, out TileData t) && IsLava(t);

    /// <summary>Применить секцию мира, пришедшую от сервера (с учётом повторов одинаковых тайлов).</summary>
    public void ApplySection(in SectionData data)
    {
        int width = data.Width;
        int height = data.Height;
        if (width <= 0 || height <= 0) return;

        long totalLong = (long)width * height;
        if (totalLong <= 0 || totalLong > int.MaxValue)
        {
            Program.LogError($"[world] invalid section dimensions {width}x{height}");
            return;
        }

        // Не позволяем частично записанной/обрезанной секции превращать неизвестные клетки в air.
        lock (_sync)
        {
            if (_maxTilesX <= 0 || _maxTilesY <= 0 ||
                data.StartX < 0 || data.StartY < 0 ||
                data.StartX + width > _maxTilesX ||
                data.StartY + height > _maxTilesY)
            {
                Program.LogError($"[world] section outside world: ({data.StartX},{data.StartY}) {width}x{height}");
                return;
            }
        }

        int total = (int)totalLong;
        var tiles = data.Tiles ?? Array.Empty<ComplexTileData>();
        var decoded = new List<TileData>(total);
        foreach (var ct in tiles)
        {
            int repeat = ct.RepeatCount + 1;
            if (repeat <= 0 || repeat > total - decoded.Count)
            {
                Program.LogError($"[world] invalid tile repeat in section ({data.StartX},{data.StartY})");
                return;
            }

            TileData tile = FromComplexTile(ct);
            for (int r = 0; r < repeat; r++)
                decoded.Add(tile);
        }

        if (decoded.Count != total)
        {
            Program.LogError($"[world] incomplete section ({data.StartX},{data.StartY}): {decoded.Count}/{total} tiles");
            return;
        }

        for (int index = 0; index < total; index++)
        {
            int x = data.StartX + index % width;
            int y = data.StartY + index / width;
            SetTile(x, y, decoded[index]);
        }

        lock (_sync)
            _sections.Add((data.StartX, data.StartY));
    }

    /// <summary>Применить квадрат тайлов (TileSquare): обновляет отдельные тайлы после открытия дверей и т.п.</summary>
    public void ApplySquare(in SquareData data)
    {
        var tiles = data.Tiles;
        int width = data.Width;
        int height = data.Height;
        int startX = data.TilePosX;
        int startY = data.TilePosY;
        if (tiles == null || width <= 0 || height <= 0) return;

        if (tiles.GetLength(0) != width || tiles.GetLength(1) != height)
        {
            Program.LogError($"[world] rejected incomplete TileSquare: declared={width}x{height}, payload={tiles.GetLength(0)}x{tiles.GetLength(1)}");
            return;
        }

        lock (_sync)
        {
            if (_maxTilesX <= 0 || _maxTilesY <= 0 ||
                startX < 0 || startY < 0 ||
                startX + width > _maxTilesX ||
                startY + height > _maxTilesY)
            {
                Program.LogError($"[world] rejected TileSquare outside world: ({startX},{startY}) {width}x{height}");
                return;
            }
        }

        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                SimpleTileData src = tiles[x, y];
                TileData tile = FromSimpleTile(src, data.ChangeType);
                SetTile(startX + x, startY + y, tile);
            }
        }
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

        // Нибель кодирует полублок (1) и склоны (2..5); значение 0 — обычный тайл.
        int slopeNibble = (f2.InnerData >> 4) & 0x7;
        if (slopeNibble == 1)
        {
            tile.HalfBrick = true;
        }
        else if (slopeNibble >= 2)
        {
            tile.Slope = (byte)(slopeNibble - 1);
        }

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

    private static TileData FromSimpleTile(in SimpleTileData src, TileChangeType changeType)
    {
        var tile = new TileData();
        bool active = src.Flags1[0];
        bool wall = src.Flags1[1];
        bool liquid = src.Flags1[2];

        if (active)
        {
            tile.HasTile = true;
            tile.Type = src.TileType;
            if (tile.Type < Constants.tileFrameImportant.Length && Constants.tileFrameImportant[tile.Type])
            {
                tile.FrameX = src.FrameX;
                tile.FrameY = src.FrameY;
            }
        }

        if (wall)
            tile.WallType = src.WallType;

        if (liquid)
        {
            tile.Liquid = src.Liquid;
            tile.LiquidType = src.LiquidType;
        }
        else if (changeType != TileChangeType.None)
        {
            tile.LiquidType = src.LiquidType;
        }

        tile.HalfBrick = src.HalfBrick;
        byte slope = src.Slope;
        tile.Slope = slope <= 4 ? slope : (byte)0;
        tile.Wire = src.Wire;
        tile.Wire2 = src.Wire2;
        tile.Wire3 = src.Wire3;
        tile.Wire4 = src.Wire4;
        tile.Actuator = src.Actuator;
        tile.Inactive = src.InActive;
        tile.FullbrightBlock = src.FullbrightBlock;
        tile.FullbrightWall = src.FullbrightWall;
        tile.InvisibleBlock = src.InvisibleBlock;
        tile.InvisibleWall = src.InvisibleWall;
        return tile;
    }

    private static bool[] BuildTable(params int[] ids)
    {
        int max = 0;
        foreach (int id in ids)
            if (id > max) max = id;
        var table = new bool[max + 1];
        foreach (int id in ids)
            if (id >= 0) table[id] = true;
        return table;
    }

    private static long CellKey(int x, int y) => ((long)x << 32) | (uint)y;
    private static long ChunkKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;
}
